using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CatCore.Helpers;
using CatCore.Models.Bilibili;
using CatCore.Models.Config;
using CatCore.Models.Credentials;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Bilibili.Protocol;
using CatCore.Services.Interfaces;
using Serilog;

namespace CatCore.Services.Bilibili
{
	/// <summary>
	/// Owns the open platform danmaku websocket connection, including session setup, heartbeats, reconnects and message dispatching.
	/// The open platform is receive-only, sent messages are echoed locally (configurable).
	/// </summary>
	/// <remarks>
	/// Partial: the <c>partial void</c> hooks below let additional connection types live in separate files.
	/// Hooks without an implementation are removed by the compiler.
	/// </remarks>
	internal sealed partial class BilibiliChatService : IBilibiliChatService, IDisposable
	{
		private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };
		private static readonly byte[] HeartbeatPacket = BilibiliPacketCodec.Encode(BilibiliOperation.Heartbeat, "[object Object]");

		private static readonly TimeSpan RestartDebounce = TimeSpan.FromMilliseconds(300);

		private const int MAX_FAILED_APP_HEARTBEATS = 3;

		// The websocket provider reconnects on its own after a drop. After this many drops without a successful auth we start over (new token, next host).
		private const int MAX_DISCONNECTS_WITHOUT_AUTH = 3;

		private static readonly Random Jitter = new();

		private readonly ILogger _logger;
		private readonly IKittenWebSocketProvider _webSocket;
		private readonly IKittenSettingsService _settingsService;
		private readonly IBilibiliCredentialsProvider _credentialsProvider;
		private readonly IBilibiliOpenPlatformApiService _openPlatformApi;
		private readonly BilibiliMessageParser _parser;
		private readonly BilibiliGiftAggregator _giftAggregator;

		private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

		private bool _running;
		private CancellationTokenSource? _serviceCts;
		private CancellationTokenSource? _sessionCts;
		private Session? _session;
		private WebSocketConnection? _connection;
		private Timer? _heartbeatTimer;
		private bool _brotliWarningLogged;
		private int _restartGeneration;
		private int _consecutiveFailures;
		private int _disconnectsWithoutAuth;
		private int _hostCursor;
		private long _lastFrameTicks;

		private string _connectionSettingsKey = string.Empty;
		private string _credentialsKey = string.Empty;

		public BilibiliChatService(ILogger logger, IKittenWebSocketProvider webSocket, IKittenSettingsService settingsService, IBilibiliCredentialsProvider credentialsProvider,
			IBilibiliOpenPlatformApiService openPlatformApi, BilibiliMessageParser parser)
		{
			_logger = logger;
			_webSocket = webSocket;
			_settingsService = settingsService;
			_credentialsProvider = credentialsProvider;
			_openPlatformApi = openPlatformApi;
			_parser = parser;
			_giftAggregator = new BilibiliGiftAggregator(Dispatch);

			_webSocket.ConnectHappened += OnWebSocketConnected;
			_webSocket.DisconnectHappened += OnWebSocketDisconnected;
			_webSocket.BinaryMessageReceived += OnWebSocketBinaryMessage;
		}

		public BilibiliConnectionStatus Status { get; private set; } = BilibiliConnectionStatus.Disabled;

		public string StatusDetail { get; private set; } = string.Empty;

		public BilibiliChannel? Channel => _session?.Channel;

		public string? LoggedInUserName
		{
			get
			{
				string? name = null;
				GetLoggedInUserName(ref name);
				return name;
			}
		}

		public event Action? OnStatusChanged;

		private event Action? OnChatConnected;
		private event Action<BilibiliChannel>? OnJoinChannel;
		private event Action<BilibiliChannel>? OnLeaveChannel;
		private event Action<BilibiliChannel>? OnRoomStateUpdated;
		private event Action<BilibiliMessage>? OnMessageReceived;
		private event Action<BilibiliChannel, string>? OnMessageDeleted;

		event Action? IBilibiliChatService.OnChatConnected
		{
			add => OnChatConnected += value;
			remove => OnChatConnected -= value;
		}

		event Action<BilibiliChannel>? IBilibiliChatService.OnJoinChannel
		{
			add => OnJoinChannel += value;
			remove => OnJoinChannel -= value;
		}

		event Action<BilibiliChannel>? IBilibiliChatService.OnLeaveChannel
		{
			add => OnLeaveChannel += value;
			remove => OnLeaveChannel -= value;
		}

		event Action<BilibiliChannel>? IBilibiliChatService.OnRoomStateUpdated
		{
			add => OnRoomStateUpdated += value;
			remove => OnRoomStateUpdated -= value;
		}

		event Action<BilibiliMessage>? IBilibiliChatService.OnMessageReceived
		{
			add => OnMessageReceived += value;
			remove => OnMessageReceived -= value;
		}

		event Action<BilibiliChannel, string>? IBilibiliChatService.OnMessageDeleted
		{
			add => OnMessageDeleted += value;
			remove => OnMessageDeleted -= value;
		}

		private BilibiliConfig Config => _settingsService.Config.BilibiliConfig;

		#region Lifecycle

		async Task IBilibiliChatService.Start()
		{
			using var lifecycleLock = await Synchronization.LockAsync(_lifecycleLock).ConfigureAwait(false);
			if (_running)
			{
				return;
			}

			_running = true;
			_serviceCts = new CancellationTokenSource();
			_connectionSettingsKey = BuildConnectionSettingsKey();
			_credentialsKey = BuildCredentialsKey(_credentialsProvider.Current);
			_settingsService.OnConfigChanged += OnConfigChanged;
			_credentialsProvider.OnCredentialsChanged += OnCredentialsChanged;

			OnServiceStarted(_serviceCts.Token);
			StartSessionUnlocked();
		}

		async Task IBilibiliChatService.Stop()
		{
			using var lifecycleLock = await Synchronization.LockAsync(_lifecycleLock).ConfigureAwait(false);
			if (!_running)
			{
				return;
			}

			_running = false;
			_settingsService.OnConfigChanged -= OnConfigChanged;
			_credentialsProvider.OnCredentialsChanged -= OnCredentialsChanged;

			await StopSessionUnlocked().ConfigureAwait(false);

			_serviceCts?.Cancel();
			_serviceCts?.Dispose();
			_serviceCts = null;
			OnServiceStopped();

			SetStatus(BilibiliConnectionStatus.Disabled, string.Empty);
		}

		private void StartSessionUnlocked(TimeSpan initialDelay = default)
		{
			if (!Config.Enabled)
			{
				SetStatus(BilibiliConnectionStatus.Disabled, string.Empty);
				return;
			}

			_sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_serviceCts!.Token);
			var token = _sessionCts.Token;
			_ = Task.Run(() => EstablishLoop(token, initialDelay), token);
		}

		private async Task StopSessionUnlocked()
		{
			_sessionCts?.Cancel();
			_sessionCts?.Dispose();
			_sessionCts = null;

			StopHeartbeat();
			_giftAggregator.FlushAll();

			var session = Interlocked.Exchange(ref _session, null);
			_connection = null;
			await _webSocket.Disconnect("Bilibili session stopped").ConfigureAwait(false);

			if (session != null)
			{
				if (session.OpenPlatformGameId != null)
				{
					using var endCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
					await _openPlatformApi.End(session.OpenPlatformGameId, endCts.Token).ConfigureAwait(false);
				}

				OnLeaveChannel?.Invoke(session.Channel);
			}
		}

		private async Task RestartSession(string reason, bool failure)
		{
			using var lifecycleLock = await Synchronization.LockAsync(_lifecycleLock).ConfigureAwait(false);
			if (!_running)
			{
				return;
			}

			// Failures back off (with jitter, so many clients don't reconnect in lockstep), deliberate restarts happen right away
			var delay = failure ? FailureDelay(Interlocked.Increment(ref _consecutiveFailures)) : TimeSpan.Zero;
			_logger.Information("Restarting Bilibili session in {Delay:0.#}s: {Reason}", delay.TotalSeconds, reason);
			await StopSessionUnlocked().ConfigureAwait(false);
			StartSessionUnlocked(delay);
		}

		private static TimeSpan FailureDelay(int failures)
		{
			var baseDelay = failures <= 1 ? TimeSpan.FromSeconds(1) : RetryDelays[Math.Min(failures - 2, RetryDelays.Length - 1)];
			double jitter;
			lock (Jitter)
			{
				jitter = Jitter.NextDouble() * 3;
			}

			return baseDelay + TimeSpan.FromSeconds(jitter);
		}

		private void ScheduleRestart(string reason, bool failure = false)
		{
			// Always restart off the calling thread: callers may be websocket/timer callbacks that the restart disposes.
			// Bursts (e.g. settings + credentials saved together) are coalesced into a single restart.
			var generation = Interlocked.Increment(ref _restartGeneration);
			_ = Task.Run(async () =>
			{
				await Task.Delay(RestartDebounce).ConfigureAwait(false);
				if (generation == Volatile.Read(ref _restartGeneration))
				{
					await RestartSession(reason, failure).ConfigureAwait(false);
				}
			});
		}

		private void OnConfigChanged(IKittenSettingsService _, ConfigRoot __)
		{
			var key = BuildConnectionSettingsKey();
			if (key == _connectionSettingsKey)
			{
				return;
			}

			_connectionSettingsKey = key;
			ScheduleRestart("connection settings changed");
		}

		private void OnCredentialsChanged()
		{
			var key = BuildCredentialsKey(_credentialsProvider.Current);
			if (key == _credentialsKey)
			{
				// e.g. only the last game id changed, which we did ourselves
				return;
			}

			_credentialsKey = key;
			ScheduleRestart("credentials changed");
		}

		private string BuildConnectionSettingsKey()
		{
			var config = Config;
			var key = string.Join("|", config.Enabled, config.UseSignService, config.SignServiceUrl);
			ExtendConnectionSettingsKey(config, ref key);
			return key;
		}

		private string BuildCredentialsKey(BilibiliCredentials credentials)
		{
			// Only used for change detection in memory, never persisted or logged
			var key = string.Join("\u0001", credentials.IdentityCode, credentials.OpenPlatformAppId, credentials.OpenPlatformAccessKeyId, credentials.OpenPlatformAccessKeySecret,
				credentials.SignServiceToken);
			ExtendCredentialsKey(ref key);
			return Hashing.Md5Hex(key);
		}

		private void SetStatus(BilibiliConnectionStatus status, string detail)
		{
			if (Status == status && StatusDetail == detail)
			{
				return;
			}

			Status = status;
			StatusDetail = detail;
			OnStatusChanged?.Invoke();
		}

		#endregion

		#region Session setup

		private sealed partial class Session
		{
			public BilibiliChannel Channel { get; }
			public long AnchorUid { get; }
			public string AnchorOpenId { get; }
			public IReadOnlyList<string> WebSocketUrls { get; }
			public byte[] AuthPacket { get; }
			public TimeSpan HeartbeatInterval { get; }
			public string? OpenPlatformGameId { get; }
			public CancellationToken Token { get; }

			/// <summary>
			/// Extra headers for the websocket handshake, null for none.
			/// </summary>
			public IReadOnlyDictionary<string, string>? WebSocketHeaders { get; set; }

			public bool Joined { get; set; }

			public Session(BilibiliChannel channel, long anchorUid, string anchorOpenId, IReadOnlyList<string> webSocketUrls, byte[] authPacket, TimeSpan heartbeatInterval,
				string? openPlatformGameId, CancellationToken token)
			{
				Channel = channel;
				AnchorUid = anchorUid;
				AnchorOpenId = anchorOpenId;
				WebSocketUrls = webSocketUrls;
				AuthPacket = authPacket;
				HeartbeatInterval = heartbeatInterval;
				OpenPlatformGameId = openPlatformGameId;
				Token = token;
			}
		}

		private sealed class ConfigurationException : Exception
		{
			public ConfigurationException(string message) : base(message)
			{
			}
		}

		private async Task EstablishLoop(CancellationToken token, TimeSpan initialDelay)
		{
			if (initialDelay > TimeSpan.Zero)
			{
				SetStatus(BilibiliConnectionStatus.Retrying, $"{initialDelay.TotalSeconds:0} 秒后重连");
				try
				{
					await Task.Delay(initialDelay, token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					return;
				}
			}

			var attempt = 0;
			while (!token.IsCancellationRequested)
			{
				SetStatus(BilibiliConnectionStatus.Connecting, attempt == 0 ? string.Empty : $"Attempt {attempt + 1}");
				try
				{
					var session = await Establish(token).ConfigureAwait(false);
					if (token.IsCancellationRequested)
					{
						if (session.OpenPlatformGameId != null)
						{
							await _openPlatformApi.End(session.OpenPlatformGameId, CancellationToken.None).ConfigureAwait(false);
						}

						return;
					}

					_session = session;
					OnSessionEstablished(session);
					if (session.OpenPlatformGameId != null)
					{
						_ = Task.Run(() => AppHeartbeatLoop(session), token);
					}

					// Rotate through the offered hosts, so one broken edge server can't keep us offline
					var url = session.WebSocketUrls[(Interlocked.Increment(ref _hostCursor) & int.MaxValue) % session.WebSocketUrls.Count];
					Interlocked.Exchange(ref _disconnectsWithoutAuth, 0);
					await _webSocket.Connect(url, session.WebSocketHeaders).ConfigureAwait(false);
					return;
				}
				catch (OperationCanceledException) when (token.IsCancellationRequested)
				{
					return;
				}
				catch (ConfigurationException e)
				{
					_logger.Warning("Bilibili configuration problem: {Reason}", e.Message);
					SetStatus(BilibiliConnectionStatus.ConfigurationError, e.Message);
					return;
				}
				catch (Exception e)
				{
					var delay = RetryDelays[Math.Min(attempt, RetryDelays.Length - 1)];
					_logger.Warning("Connecting to Bilibili failed ({Reason}), retrying in {Delay}s", e.Message, delay.TotalSeconds);
					SetStatus(BilibiliConnectionStatus.Retrying, e.Message);
					attempt++;
					try
					{
						await Task.Delay(delay, token).ConfigureAwait(false);
					}
					catch (OperationCanceledException)
					{
						return;
					}
				}
			}
		}

		private Task<Session> Establish(CancellationToken token)
		{
			Task<Session>? establish = null;
			EstablishExtension(token, ref establish);
			return establish ?? EstablishOpenPlatform(token);
		}

		private async Task<Session> EstablishOpenPlatform(CancellationToken token)
		{
			if (!_openPlatformApi.IsConfigured(out var reason))
			{
				throw new ConfigurationException(reason);
			}

			var result = await _openPlatformApi.Start(token).ConfigureAwait(false);
			if (!result.Success)
			{
				// Invalid identity code / app credentials won't fix themselves
				if (BilibiliOpenPlatformApiService.IsFatalStartError(result.Code, out var hint))
				{
					throw new ConfigurationException($"开放平台拒绝连接（{result.Code}）：{hint}");
				}

				throw new Exception(result.Code == 7002
					? "直播间已有互动玩法在运行（其他工具，或上次没有正常退出），等它超时后会自动重试"
					: $"开放平台连接失败（{result.Code}：{result.Message}）");
			}

			var session = result.Value!;
			var channel = new BilibiliChannel(this, session.RoomId.ToString(CultureInfo.InvariantCulture), session.AnchorName, session.AnchorUid);
			return new Session(channel, session.AnchorUid, session.AnchorOpenId, session.WebSocketUrls, BilibiliPacketCodec.Encode(BilibiliOperation.Auth, session.AuthBody),
				TimeSpan.FromSeconds(20), session.GameId, token);
		}

		private async Task AppHeartbeatLoop(Session session)
		{
			var failures = 0;
			while (!session.Token.IsCancellationRequested)
			{
				try
				{
					await Task.Delay(TimeSpan.FromSeconds(20), session.Token).ConfigureAwait(false);
					var code = await _openPlatformApi.Heartbeat(session.OpenPlatformGameId!, session.Token).ConfigureAwait(false);
					if (code == 0)
					{
						failures = 0;
						continue;
					}

					failures++;
					_logger.Warning("Open platform heartbeat failed with code {Code} ({Failures}/{Max})", code, failures, MAX_FAILED_APP_HEARTBEATS);

					// -1 = network problem, everything else means the game is gone (expired, ended elsewhere, ...)
					if (code != -1 || failures >= MAX_FAILED_APP_HEARTBEATS)
					{
						ScheduleRestart($"open platform heartbeat failed (code {code})", true);
						return;
					}
				}
				catch (OperationCanceledException)
				{
					return;
				}
			}
		}

		#endregion

		#region WebSocket

		private async Task OnWebSocketConnected(WebSocketConnection connection)
		{
			var session = _session;
			if (session == null)
			{
				return;
			}

			_connection = connection;
			Interlocked.Exchange(ref _lastFrameTicks, DateTime.UtcNow.Ticks);
			_logger.Debug("Bilibili websocket connected, authenticating");
			await connection.SendBinary(session.AuthPacket).ConfigureAwait(false);
		}

		private Task OnWebSocketDisconnected()
		{
			StopHeartbeat();
			_connection = null;

			var session = _session;
			if (session != null && !session.Token.IsCancellationRequested)
			{
				// The provider reconnects to the same host by itself. Repeated drops before a successful auth mean that doesn't work:
				// start over with a fresh token on the next host instead.
				if (Interlocked.Increment(ref _disconnectsWithoutAuth) >= MAX_DISCONNECTS_WITHOUT_AUTH)
				{
					ScheduleRestart("connection keeps dropping", true);
				}
			}

			return Task.CompletedTask;
		}

		private Task OnWebSocketBinaryMessage(WebSocketConnection connection, byte[] data)
		{
			var session = _session;
			if (session == null || session.Token.IsCancellationRequested)
			{
				return Task.CompletedTask;
			}

			Interlocked.Exchange(ref _lastFrameTicks, DateTime.UtcNow.Ticks);
			var frames = BilibiliPacketCodec.Decode(data, out var unsupportedCompression);
			if (unsupportedCompression && !_brotliWarningLogged)
			{
				_brotliWarningLogged = true;
				_logger.Warning("Received brotli compressed Bilibili messages, which are not supported. Some messages will be missing");
			}

			_logger.Verbose("Bilibili websocket payload: {Length} bytes, {FrameCount} frames ({Operations})", data.Length, frames.Count,
				string.Join(",", frames.Select(f => f.Operation)));

			foreach (var frame in frames)
			{
				switch (frame.Operation)
				{
					case BilibiliOperation.AuthReply:
						HandleAuthReply(session, frame.BodyText);
						break;
					case BilibiliOperation.Message:
						HandleMessage(session, frame.BodyText);
						break;
				}
			}

			return Task.CompletedTask;
		}

		private void HandleAuthReply(Session session, string body)
		{
			long code;
			try
			{
				using var doc = JsonDocument.Parse(body);
				JsonElement? root = doc.RootElement;
				code = root.Prop("code").Long(-1);
			}
			catch (JsonException)
			{
				code = -1;
			}

			if (code != 0)
			{
				_logger.Warning("Bilibili danmaku server rejected the authentication (code {Code})", code);
				ScheduleRestart("authentication rejected", true);
				return;
			}

			_logger.Information("Connected to Bilibili room {RoomId}", session.Channel.Id);
			Interlocked.Exchange(ref _consecutiveFailures, 0);
			Interlocked.Exchange(ref _disconnectsWithoutAuth, 0);
			StartHeartbeat(session);
			var detail = string.Empty;
			GetConnectedStatusDetail(session, ref detail);
			SetStatus(BilibiliConnectionStatus.Connected, detail);

			if (!session.Joined)
			{
				session.Joined = true;
				OnChatConnected?.Invoke();
				OnJoinChannel?.Invoke(session.Channel);
			}
		}

		private void HandleMessage(Session session, string json)
		{
			var config = Config;
			var context = new BilibiliParseContext(session.Channel, session.AnchorUid, session.AnchorOpenId, config, _settingsService.Config.GlobalConfig.HandleEmojis,
				session.OpenPlatformGameId);
			ExtendParseContext(session, context);
			var result = _parser.Parse(json, context);

			foreach (var deletedId in result.DeletedMessageIds)
			{
				OnMessageDeleted?.Invoke(session.Channel, deletedId);
			}

			if (result.RoomStateChanged)
			{
				OnRoomStateUpdated?.Invoke(session.Channel);
			}

			foreach (var message in result.Messages)
			{
				if (!BilibiliMessageFilter.ShouldForward(message, config))
				{
					continue;
				}

				if (message.Type == BilibiliMessageType.Gift && config.CombineGifts)
				{
					_giftAggregator.Add(message, TimeSpan.FromMilliseconds(Math.Max(500, config.GiftCombineWindowMs)));
				}
				else
				{
					Dispatch(message);
				}
			}

			if (result.OpenPlatformSessionEnded)
			{
				ScheduleRestart("open platform session ended by server", true);
			}
		}

		private void Dispatch(BilibiliMessage message)
		{
			try
			{
				OnMessageReceived?.Invoke(message);
			}
			catch (Exception e)
			{
				_logger.Error(e, "A Bilibili message handler threw an exception");
			}
		}

		private void StartHeartbeat(Session session)
		{
			StopHeartbeat();
			_heartbeatTimer = new Timer(_ =>
			{
				var connection = _connection;
				if (connection == null || session.Token.IsCancellationRequested)
				{
					return;
				}

				// Every heartbeat gets a reply, so a silent socket is a dead one (half-open TCP connections never report a disconnect)
				var silence = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastFrameTicks));
				if (silence > session.HeartbeatInterval + session.HeartbeatInterval + TimeSpan.FromSeconds(10))
				{
					ScheduleRestart($"no data from the server for {silence.TotalSeconds:0}s", true);
					return;
				}

				_ = connection.SendBinary(HeartbeatPacket);
			}, null, TimeSpan.Zero, session.HeartbeatInterval);
		}

		private void StopHeartbeat()
		{
			Interlocked.Exchange(ref _heartbeatTimer, null)?.Dispose();
		}

		#endregion

		#region Sending

		public void SendMessage(BilibiliChannel channel, string message)
		{
			if (string.IsNullOrWhiteSpace(message))
			{
				return;
			}

			var queued = false;
			QueueMessageExtension(channel, message, ref queued);
			if (!queued)
			{
				EchoLocally(channel, message, Config);
			}
		}

		private void EchoLocally(BilibiliChannel channel, string text, BilibiliConfig config)
		{
			if (!config.EchoUnsentMessages)
			{
				return;
			}

			var name = LoggedInUserName ?? "CatCore";
			var sender = new BilibiliUser("0", name, name, "#FB7299", false, false, BilibiliGuardLevel.None, null, string.Empty, false);
			Dispatch(BilibiliMessageParser.CreateLocalMessage(text, sender, channel));
		}

		#endregion

		#region Extension hooks

		partial void OnServiceStarted(CancellationToken token);
		partial void OnServiceStopped();
		partial void DisposeExtensions();
		partial void ExtendConnectionSettingsKey(BilibiliConfig config, ref string key);
		partial void ExtendCredentialsKey(ref string key);

		/// <summary>
		/// Lets an extension establish the session instead of the open platform.
		/// </summary>
		partial void EstablishExtension(CancellationToken token, ref Task<Session>? establish);

		partial void OnSessionEstablished(Session session);
		partial void GetConnectedStatusDetail(Session session, ref string detail);
		partial void ExtendParseContext(Session session, BilibiliParseContext context);
		partial void GetLoggedInUserName(ref string? name);

		/// <summary>
		/// Lets an extension take over sending. Messages nobody queued are echoed locally.
		/// </summary>
		partial void QueueMessageExtension(BilibiliChannel channel, string message, ref bool queued);

		#endregion

		public void Dispose()
		{
			_webSocket.ConnectHappened -= OnWebSocketConnected;
			_webSocket.DisconnectHappened -= OnWebSocketDisconnected;
			_webSocket.BinaryMessageReceived -= OnWebSocketBinaryMessage;
			StopHeartbeat();
			_giftAggregator.Dispose();
			_serviceCts?.Cancel();
			_serviceCts?.Dispose();
			_sessionCts?.Dispose();
			_lifecycleLock.Dispose();
			DisposeExtensions();
		}
	}
}
