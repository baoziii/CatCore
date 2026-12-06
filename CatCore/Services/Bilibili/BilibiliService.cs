using System;
using System.Threading.Tasks;
using CatCore.Models.Bilibili;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Interfaces;
using Serilog;

namespace CatCore.Services.Bilibili
{
	public sealed class BilibiliService : IBilibiliService
	{
		private readonly ILogger _logger;
		private readonly IBilibiliChatService _chatService;

		internal BilibiliService(ILogger logger, IBilibiliChatService chatService)
		{
			_logger = logger;
			_chatService = chatService;
		}

		public IBilibiliChatService GetChatService() => _chatService;

		public bool LoggedIn => _chatService.Status == BilibiliConnectionStatus.Connected;

		public BilibiliChannel? DefaultChannel => _chatService.Channel;

		async Task IPlatformService<IBilibiliService, BilibiliChannel, BilibiliMessage>.Start()
		{
			_logger.Information("Initializing {Type}", nameof(BilibiliService));

			_chatService.OnStatusChanged += ChatServiceOnStatusChanged;
			_chatService.OnChatConnected += ChatServiceOnChatConnected;
			_chatService.OnJoinChannel += ChatServiceOnJoinChannel;
			_chatService.OnLeaveChannel += ChatServiceOnLeaveChannel;
			_chatService.OnRoomStateUpdated += ChatServiceOnRoomStateUpdated;
			_chatService.OnMessageReceived += ChatServiceOnMessageReceived;
			_chatService.OnMessageDeleted += ChatServiceOnMessageDeleted;

			await _chatService.Start().ConfigureAwait(false);
		}

		async Task IPlatformService<IBilibiliService, BilibiliChannel, BilibiliMessage>.Stop()
		{
			_logger.Information("Stopping {Type}", nameof(BilibiliService));

			await _chatService.Stop().ConfigureAwait(false);

			_chatService.OnStatusChanged -= ChatServiceOnStatusChanged;
			_chatService.OnChatConnected -= ChatServiceOnChatConnected;
			_chatService.OnJoinChannel -= ChatServiceOnJoinChannel;
			_chatService.OnLeaveChannel -= ChatServiceOnLeaveChannel;
			_chatService.OnRoomStateUpdated -= ChatServiceOnRoomStateUpdated;
			_chatService.OnMessageReceived -= ChatServiceOnMessageReceived;
			_chatService.OnMessageDeleted -= ChatServiceOnMessageDeleted;
		}

		public event Action<IBilibiliService>? OnAuthenticatedStateChanged;
		public event Action<IBilibiliService>? OnChatConnected;
		public event Action<IBilibiliService, BilibiliChannel>? OnJoinChannel;
		public event Action<IBilibiliService, BilibiliChannel>? OnRoomStateUpdated;
		public event Action<IBilibiliService, BilibiliChannel>? OnLeaveChannel;
		public event Action<IBilibiliService, BilibiliMessage>? OnTextMessageReceived;
		public event Action<IBilibiliService, BilibiliChannel, string>? OnMessageDeleted;

		/// <summary>
		/// Bilibili has no "clear chat" concept, this event is never raised.
		/// </summary>
		public event Action<IBilibiliService, BilibiliChannel, string?>? OnChatCleared
		{
			add { }
			remove { }
		}

		private void ChatServiceOnStatusChanged() => OnAuthenticatedStateChanged?.Invoke(this);
		private void ChatServiceOnChatConnected() => OnChatConnected?.Invoke(this);
		private void ChatServiceOnJoinChannel(BilibiliChannel channel) => OnJoinChannel?.Invoke(this, channel);
		private void ChatServiceOnLeaveChannel(BilibiliChannel channel) => OnLeaveChannel?.Invoke(this, channel);
		private void ChatServiceOnRoomStateUpdated(BilibiliChannel channel) => OnRoomStateUpdated?.Invoke(this, channel);
		private void ChatServiceOnMessageReceived(BilibiliMessage message) => OnTextMessageReceived?.Invoke(this, message);
		private void ChatServiceOnMessageDeleted(BilibiliChannel channel, string messageId) => OnMessageDeleted?.Invoke(this, channel, messageId);
	}
}
