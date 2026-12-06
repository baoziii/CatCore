using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CatCore.Models.Credentials;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Bilibili.Protocol;
using CatCore.Services.Interfaces;
using Serilog;

namespace CatCore.Services.Bilibili
{
	/// <summary>
	/// Client for the live open platform (互动玩法). Requests are either signed locally with the user's own app credentials,
	/// or - when enabled - forwarded to a remote signing service that holds the credentials.
	/// </summary>
	internal sealed class BilibiliOpenPlatformApiService : IBilibiliOpenPlatformApiService, IDisposable
	{
		private const string OPEN_PLATFORM_BASE_URL = "https://live-open.biliapi.com";

		// Error code when the room still has a running game, e.g. after a crash
		private const long CODE_DUPLICATE_GAME = 7002;

		private readonly ILogger _logger;
		private readonly IKittenSettingsService _settingsService;
		private readonly IBilibiliCredentialsProvider _credentialsProvider;
		private readonly HttpClient _httpClient;

		public BilibiliOpenPlatformApiService(ILogger logger, IKittenSettingsService settingsService, IBilibiliCredentialsProvider credentialsProvider)
		{
			_logger = logger;
			_settingsService = settingsService;
			_credentialsProvider = credentialsProvider;
			_httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
		}

		private bool UseSignService
		{
			get
			{
				var config = _settingsService.Config.BilibiliConfig;
				return config.UseSignService && !string.IsNullOrWhiteSpace(config.SignServiceUrl);
			}
		}

		public bool IsConfigured(out string reason)
		{
			var credentials = _credentialsProvider.Current;
			if (string.IsNullOrWhiteSpace(credentials.IdentityCode))
			{
				reason = "No identity code (身份码) configured";
				return false;
			}

			if (UseSignService)
			{
				if (string.IsNullOrWhiteSpace(credentials.SignServiceToken))
				{
					reason = "Sign service is enabled, but no token is configured";
					return false;
				}
			}
			else if (!credentials.HasOpenPlatformAppCredentials)
			{
				reason = "Open platform app credentials (app id / access key id / access key secret) are missing";
				return false;
			}

			reason = string.Empty;
			return true;
		}

		private const long CODE_COOLDOWN = 7001;
		private static readonly TimeSpan CooldownDelay = TimeSpan.FromSeconds(10);

		/// <summary>
		/// Start errors that retrying won't fix, with a hint for the user (codes from the open platform documentation).
		/// </summary>
		private static readonly Dictionary<long, string> FatalStartErrors = new()
		{
			[4000] = "参数错误，请检查 App ID 和身份码",
			[4001] = "应用无效，请检查 Access Key ID",
			[4002] = "签名错误，请检查 Access Key Secret",
			[4005] = "签名方法错误",
			[4006] = "签名版本错误",
			[4007] = "IP 不在应用的白名单内",
			[4008] = "应用没有接口权限",
			[4010] = "接口不存在",
			[4011] = "Content-Type 错误",
			[4012] = "MD5 校验失败",
			[4013] = "Accept 错误",
			[4016] = "应用或身份码无效",
			[5004] = "未上架的应用只能连接开发者自己的直播间",
			[5005] = "直播间在黑名单中",
			[5011] = "应用权限限制：未上架的应用只允许开发者自己连接",
			[7007] = "身份码错误",
			[7010] = "该应用在这个直播间同时打开的连接已达上限（5 个）",
			[8002] = "项目无权限访问，请检查 App ID"
		};

		internal static bool IsFatalStartError(long code, out string hint) => FatalStartErrors.TryGetValue(code, out hint!);

		public async Task<BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>> Start(CancellationToken cancellationToken)
		{
			var credentials = _credentialsProvider.Current;
			var result = await StartInternal(credentials, cancellationToken).ConfigureAwait(false);

			if (result.Code == CODE_DUPLICATE_GAME && !string.IsNullOrEmpty(credentials.LastGameId))
			{
				_logger.Information("A previous open platform session is still running, ending it before retrying");
				await End(credentials.LastGameId!, cancellationToken).ConfigureAwait(false);
				result = await StartInternal(credentials, cancellationToken).ConfigureAwait(false);
			}

			// 7001: the previous game (e.g. the one just ended) is still being settled, Bilibili asks to retry after about 10 seconds
			for (var attempt = 0; attempt < 3 && result.Code == CODE_COOLDOWN; attempt++)
			{
				_logger.Information("Previous open platform session is still settling, retrying in {Delay}s", CooldownDelay.TotalSeconds);
				await Task.Delay(CooldownDelay, cancellationToken).ConfigureAwait(false);
				result = await StartInternal(credentials, cancellationToken).ConfigureAwait(false);
			}

			if (result.Success)
			{
				_credentialsProvider.Update(c => c.With(lastGameId: result.Value!.GameId));
			}

			return result;
		}

		private async Task<BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>> StartInternal(BilibiliCredentials credentials, CancellationToken cancellationToken)
		{
			// app_id has to be a json number. When the sign service is used it injects its own app id.
			var appId = long.TryParse(credentials.OpenPlatformAppId, out var parsedAppId) ? parsedAppId : 0;
			var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["code"] = credentials.IdentityCode?.Trim() ?? string.Empty, ["app_id"] = appId });

			using var doc = await Post("/v2/app/start", body, credentials, cancellationToken).ConfigureAwait(false);
			if (doc == null)
			{
				return new BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>(-1, "Request failed", null);
			}

			JsonElement? root = doc.RootElement;
			var code = root.Prop("code").Long(-1);
			var message = root.Prop("message").Str(string.Empty);
			if (code != 0)
			{
				_logger.Warning("Starting the open platform session failed (code {Code}: {Message})", code, message);
				return new BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>(code, message, null);
			}

			var data = root.Prop("data");
			var websocketInfo = data.Prop("websocket_info");
			var anchorInfo = data.Prop("anchor_info");

			var urls = new List<string>();
			if (websocketInfo.Prop("wss_link") is { ValueKind: JsonValueKind.Array } links)
			{
				foreach (var link in links.EnumerateArray())
				{
					if (link.ValueKind == JsonValueKind.String && link.GetString() is { Length: > 0 } url)
					{
						urls.Add(url);
					}
				}
			}

			var gameId = data.Prop("game_info").Prop("game_id").Str(string.Empty);
			var authBody = websocketInfo.Prop("auth_body").Str(string.Empty);
			if (urls.Count == 0 || authBody.Length == 0)
			{
				return new BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>(-1, "Incomplete start response", null);
			}

			var session = new BilibiliOpenPlatformSession(gameId, urls, authBody, anchorInfo.Prop("room_id").Long(), anchorInfo.Prop("uname").Str(string.Empty),
				anchorInfo.Prop("uid").Long(), anchorInfo.Prop("open_id").Str(string.Empty));
			return new BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>(0, message, session);
		}

		public async Task<long> Heartbeat(string gameId, CancellationToken cancellationToken)
		{
			var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["game_id"] = gameId });
			using var doc = await Post("/v2/app/heartbeat", body, _credentialsProvider.Current, cancellationToken).ConfigureAwait(false);
			if (doc == null)
			{
				return -1;
			}

			JsonElement? root = doc.RootElement;
			return root.Prop("code").Long(-1);
		}

		public async Task End(string gameId, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(gameId))
			{
				return;
			}

			var credentials = _credentialsProvider.Current;
			var appId = long.TryParse(credentials.OpenPlatformAppId, out var parsedAppId) ? parsedAppId : 0;
			var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["app_id"] = appId, ["game_id"] = gameId });
			using var doc = await Post("/v2/app/end", body, credentials, cancellationToken).ConfigureAwait(false);

			JsonElement? root = doc?.RootElement;
			var code = root.Prop("code").Long(-1);
			if (code == 0 || credentials.LastGameId == gameId)
			{
				_credentialsProvider.Update(c => c.LastGameId == gameId ? c.WithoutLastGameId() : c);
			}

			// 7000 = not in a game, 7003 = game id unknown/expired: both mean it's already over
			if (code != 0 && code != 7000 && code != 7003)
			{
				_logger.Warning("Ending the open platform session returned code {Code}", code);
			}
		}

		private async Task<JsonDocument?> Post(string path, string jsonBody, BilibiliCredentials credentials, CancellationToken cancellationToken)
		{
			try
			{
				using var request = CreateRequest(path, jsonBody, credentials);
				using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
				if (!response.IsSuccessStatusCode)
				{
					_logger.Warning("Open platform request {Path} failed with HTTP {StatusCode}", path, (int) response.StatusCode);
					return null;
				}

				using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
				return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				_logger.Warning("Open platform request {Path} failed ({ExceptionType}: {ExceptionMessage})", path, e.GetType().Name, e.Message);
				return null;
			}
		}

		private HttpRequestMessage CreateRequest(string path, string jsonBody, BilibiliCredentials credentials)
		{
			if (UseSignService)
			{
				// The sign service mirrors the open platform paths and adds app id + signature server-side
				var baseUrl = _settingsService.Config.BilibiliConfig.SignServiceUrl.TrimEnd('/');
				var proxied = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = CreateJsonContent(jsonBody) };
				proxied.Headers.TryAddWithoutValidation("Authorization", "Bearer " + credentials.SignServiceToken);
				return proxied;
			}

			var request = new HttpRequestMessage(HttpMethod.Post, OPEN_PLATFORM_BASE_URL + path) { Content = CreateJsonContent(jsonBody) };
			var headers = BilibiliOpenPlatformSigner.CreateHeaders(jsonBody, credentials.OpenPlatformAccessKeyId!.Trim(), credentials.OpenPlatformAccessKeySecret!.Trim(),
				DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Guid.NewGuid().ToString());
			foreach (var header in headers)
			{
				request.Headers.TryAddWithoutValidation(header.Key, header.Value);
			}

			request.Headers.TryAddWithoutValidation("Accept", "application/json");
			return request;
		}

		private static HttpContent CreateJsonContent(string jsonBody)
		{
			// The signature covers the exact body bytes, so send them verbatim with a plain content type
			var content = new ByteArrayContent(Encoding.UTF8.GetBytes(jsonBody));
			content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
			return content;
		}

		public void Dispose()
		{
			_httpClient.Dispose();
		}
	}
}
