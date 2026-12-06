using System;
using System.Threading.Tasks;
using CatCore.Models.Bilibili;

namespace CatCore.Services.Bilibili.Interfaces
{
	public enum BilibiliConnectionStatus
	{
		Disabled,
		Connecting,
		Connected,

		/// <summary>
		/// Failed with a problem that needs user action (missing room id, credentials, ...). No automatic retries.
		/// </summary>
		ConfigurationError,

		/// <summary>
		/// Failed with a (probably) transient problem, retrying automatically.
		/// </summary>
		Retrying
	}

	public interface IBilibiliChatService
	{
		BilibiliConnectionStatus Status { get; }

		/// <summary>
		/// Human readable details for the current status, e.g. the reason of an error.
		/// </summary>
		string StatusDetail { get; }

		/// <summary>
		/// The connected room, null when not connected.
		/// </summary>
		BilibiliChannel? Channel { get; }

		/// <summary>
		/// The name of the account used for sending danmaku, null when sending isn't available (the open platform is receive-only).
		/// </summary>
		string? LoggedInUserName { get; }

		event Action? OnStatusChanged;

		internal Task Start();
		internal Task Stop();

		/// <summary>
		/// Sends a danmaku when the connection supports it, otherwise echoes it locally as a system message (configurable).
		/// The open platform is receive-only.
		/// </summary>
		void SendMessage(BilibiliChannel channel, string message);

		internal event Action? OnChatConnected;
		internal event Action<BilibiliChannel>? OnJoinChannel;
		internal event Action<BilibiliChannel>? OnLeaveChannel;
		internal event Action<BilibiliChannel>? OnRoomStateUpdated;
		internal event Action<BilibiliMessage>? OnMessageReceived;
		internal event Action<BilibiliChannel, string>? OnMessageDeleted;
	}
}
