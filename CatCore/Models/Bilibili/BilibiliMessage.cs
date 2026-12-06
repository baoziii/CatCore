using System.Collections.ObjectModel;
using CatCore.Models.Shared;
using JetBrains.Annotations;

namespace CatCore.Models.Bilibili
{
	public enum BilibiliMessageType
	{
		/// <summary>Regular danmaku.</summary>
		Danmaku,

		/// <summary>Danmaku that consists of a single sticker/emoticon.</summary>
		Sticker,

		Gift,
		SuperChat,

		/// <summary>Someone bought a guard (大航海) membership.</summary>
		GuardPurchase,

		Enter,
		GuardEnter,
		Follow,
		Share,
		Like,

		LiveStart,
		LiveEnd,
		RoomChanged,

		/// <summary>Super admin warning or cut-off.</summary>
		Warning,

		/// <summary>A user got muted by a room admin.</summary>
		UserBlocked,

		/// <summary>Locally generated message, e.g. echo of a message that could not be sent.</summary>
		Local
	}

	public sealed class BilibiliGiftInfo
	{
		[PublicAPI]
		public long GiftId { get; }

		[PublicAPI]
		public string GiftName { get; }

		[PublicAPI]
		public int Count { get; }

		/// <summary>
		/// Total value in CNY (0 for free gifts).
		/// </summary>
		[PublicAPI]
		public decimal TotalPrice { get; }

		[PublicAPI]
		public bool IsPaid { get; }

		[PublicAPI]
		public string IconUrl { get; }

		/// <summary>
		/// "投喂" etc.
		/// </summary>
		[PublicAPI]
		public string Action { get; }

		public BilibiliGiftInfo(long giftId, string giftName, int count, decimal totalPrice, bool isPaid, string iconUrl, string action)
		{
			GiftId = giftId;
			GiftName = giftName;
			Count = count;
			TotalPrice = totalPrice;
			IsPaid = isPaid;
			IconUrl = iconUrl;
			Action = action;
		}

		internal BilibiliGiftInfo WithCount(int count, decimal totalPrice) => new(GiftId, GiftName, count, totalPrice, IsPaid, IconUrl, Action);
	}

	public sealed class BilibiliSuperChatInfo
	{
		[PublicAPI]
		public string SuperChatId { get; }

		/// <summary>
		/// Price in CNY.
		/// </summary>
		[PublicAPI]
		public decimal Price { get; }

		/// <summary>
		/// How long the super chat stays pinned, in seconds.
		/// </summary>
		[PublicAPI]
		public int DurationSeconds { get; }

		[PublicAPI]
		public string BackgroundColor { get; }

		public BilibiliSuperChatInfo(string superChatId, decimal price, int durationSeconds, string backgroundColor)
		{
			SuperChatId = superChatId;
			Price = price;
			DurationSeconds = durationSeconds;
			BackgroundColor = backgroundColor;
		}
	}

	public sealed class BilibiliGuardInfo
	{
		[PublicAPI]
		public BilibiliGuardLevel Level { get; }

		/// <summary>
		/// Amount of units (usually months) bought.
		/// </summary>
		[PublicAPI]
		public int Count { get; }

		[PublicAPI]
		public string Unit { get; }

		/// <summary>
		/// Total price in CNY.
		/// </summary>
		[PublicAPI]
		public decimal TotalPrice { get; }

		public BilibiliGuardInfo(BilibiliGuardLevel level, int count, string unit, decimal totalPrice)
		{
			Level = level;
			Count = count;
			Unit = unit;
			TotalPrice = totalPrice;
		}
	}

	/// <summary>
	/// A danmaku or a room event (gift, super chat, enter, ...). Non-danmaku events have <see cref="IsSystemMessage"/> set
	/// and a human readable <see cref="Message"/>, so consumers that only understand the generic chat interfaces can still display them.
	/// Structured details are available through the typed properties and, for platform-agnostic consumers, through <see cref="Metadata"/>.
	/// </summary>
	public sealed class BilibiliMessage : IChatMessage<BilibiliMessage, BilibiliChannel>
	{
		/// <summary>
		/// Metadata key set to "1" on danmaku mirrored from another room (e.g. during a linked/PK stream).
		/// </summary>
		[PublicAPI]
		public const string MIRROR_METADATA_KEY = "bilibili.mirror";

		[PublicAPI]
		public string Id { get; }

		[PublicAPI]
		public bool IsSystemMessage { get; }

		[PublicAPI]
		public bool IsActionMessage => false;

		[PublicAPI]
		public bool IsMentioned { get; }

		[PublicAPI]
		public string Message { get; }

		[PublicAPI]
		public IChatUser Sender { get; }

		[PublicAPI]
		public BilibiliChannel Channel { get; }

		[PublicAPI]
		public ReadOnlyCollection<IChatEmote> Emotes { get; }

		/// <summary>
		/// Flat key/value view of the structured data. Always contains "bilibili.type".
		/// </summary>
		[PublicAPI]
		public ReadOnlyDictionary<string, string>? Metadata { get; }

		[PublicAPI]
		public BilibiliMessageType Type { get; }

		/// <summary>
		/// The raw Bilibili command, e.g. "DANMU_MSG" or "LIVE_OPEN_PLATFORM_SEND_GIFT".
		/// </summary>
		[PublicAPI]
		public string Command { get; }

		/// <summary>
		/// Text color of the danmaku as "#RRGGBB", empty when default.
		/// </summary>
		[PublicAPI]
		public string Color { get; }

		[PublicAPI]
		public BilibiliGiftInfo? Gift { get; }

		[PublicAPI]
		public BilibiliSuperChatInfo? SuperChat { get; }

		[PublicAPI]
		public BilibiliGuardInfo? Guard { get; }

		/// <summary>
		/// Unix timestamp (seconds) as reported by Bilibili, 0 when unknown.
		/// </summary>
		[PublicAPI]
		public long Timestamp { get; }

		internal BilibiliMessage(string id, bool isSystemMessage, bool isMentioned, string message, BilibiliUser sender, BilibiliChannel channel, ReadOnlyCollection<IChatEmote> emotes,
			ReadOnlyDictionary<string, string>? metadata, BilibiliMessageType type, string command, string color, BilibiliGiftInfo? gift, BilibiliSuperChatInfo? superChat,
			BilibiliGuardInfo? guard, long timestamp)
		{
			Id = id;
			IsSystemMessage = isSystemMessage;
			IsMentioned = isMentioned;
			Message = message;
			Sender = sender;
			Channel = channel;
			Emotes = emotes;
			Metadata = metadata;
			Type = type;
			Command = command;
			Color = color;
			Gift = gift;
			SuperChat = superChat;
			Guard = guard;
			Timestamp = timestamp;
		}

		/// <summary>
		/// Typed access to the sender.
		/// </summary>
		[PublicAPI]
		public BilibiliUser BilibiliSender => (BilibiliUser) Sender;
	}
}
