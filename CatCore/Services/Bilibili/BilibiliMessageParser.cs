using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CatCore.Models.Bilibili;
using CatCore.Models.Config;
using CatCore.Models.Shared;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Bilibili.Protocol;
using Serilog;

namespace CatCore.Services.Bilibili
{
	internal sealed partial class BilibiliParseContext
	{
		public BilibiliChannel Channel { get; }
		public long AnchorUid { get; }
		public string AnchorOpenId { get; }
		public BilibiliConfig Config { get; }
		public bool HandleEmojis { get; }

		/// <summary>
		/// Game id of the running open platform session, null for other connection types.
		/// </summary>
		public string? OpenPlatformGameId { get; }

		public BilibiliParseContext(BilibiliChannel channel, long anchorUid, string anchorOpenId, BilibiliConfig config, bool handleEmojis, string? openPlatformGameId = null)
		{
			OpenPlatformGameId = openPlatformGameId;
			Channel = channel;
			AnchorUid = anchorUid;
			AnchorOpenId = anchorOpenId;
			Config = config;
			HandleEmojis = handleEmojis;
		}
	}

	internal sealed class BilibiliParseResult
	{
		public static readonly BilibiliParseResult Empty = new();

		public List<BilibiliMessage> Messages { get; } = new();

		/// <summary>
		/// Ids of messages (super chats) that were retracted.
		/// </summary>
		public List<string> DeletedMessageIds { get; } = new();

		/// <summary>
		/// The open platform session has been ended server-side and needs to be restarted.
		/// </summary>
		public bool OpenPlatformSessionEnded { get; set; }

		public bool RoomStateChanged { get; set; }
	}

	/// <summary>
	/// Translates Bilibili open platform command payloads into <see cref="BilibiliMessage"/> instances.
	/// Stateless and thread-safe; all room/config dependent data is passed in through <see cref="BilibiliParseContext"/>.
	/// </summary>
	/// <remarks>Partial: other payload formats can be added in separate files through <see cref="ParseExtension"/>.</remarks>
	internal sealed partial class BilibiliMessageParser
	{
		private static readonly string[] DefaultNameColors =
		{
			"#FF0000", "#0000FF", "#008000", "#B22222", "#FF7F50", "#9ACD32", "#FF4500", "#2E8B57",
			"#DAA520", "#D2691E", "#5F9EA0", "#1E90FF", "#FF69B4", "#8A2BE2", "#00FF7F"
		};

		// Danmaku that red packets / rhythm storms send in the name of the user. The open platform doesn't flag these.
		private static readonly HashSet<string> GiftDanmakuTexts = new(StringComparer.Ordinal)
		{
			"老板大气！点点红包抽礼物", "老板大气！点点红包抽礼物！", "点点红包，关注主播抽礼物～", "喜欢主播加关注，点点红包抽礼物", "红包抽礼物，开启今日好运！", "中奖喷雾！中奖喷雾！",
			"前方高能预警，注意这不是演习", "我从未见过如此厚颜无耻之人", "那万一赢了呢", "你们城里人真会玩", "左舷弹幕太薄了", "要优雅，不要污", "我选择狗带", "可爱即正义~~",
			"糟了，是心动的感觉！", "这个直播间已经被我们承包了！", "妈妈问我为什么跪着看直播 w(ﾟДﾟ)w", "你们对力量一无所知~(￣▽￣)~"
		};

		private readonly ILogger _logger;

		public BilibiliMessageParser(ILogger logger)
		{
			_logger = logger;
		}

		public BilibiliParseResult Parse(string json, BilibiliParseContext context)
		{
			try
			{
				using var doc = JsonDocument.Parse(json);
				JsonElement? root = doc.RootElement;
				var command = root.Prop("cmd").Str(string.Empty);

				// Some commands carry suffixes after a colon, only the base command matters
				var separatorIndex = command.IndexOf(':');
				var baseCommand = separatorIndex >= 0 ? command.Substring(0, separatorIndex) : command;

				var result = new BilibiliParseResult();
				var data = root.Prop("data");

				BilibiliMessage? message = null;
				var handled = false;
				ParseExtension(baseCommand, root, data, context, result, ref message, ref handled);
				if (!handled)
				{
					message = baseCommand switch
					{
						"LIVE_OPEN_PLATFORM_DM" or "LIVE_OPEN_PLATFORM_DM_MIRROR" => ParseOpenDanmaku(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_SEND_GIFT" => ParseOpenGift(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_SUPER_CHAT" => ParseOpenSuperChat(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_GUARD" => ParseOpenGuard(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_LIKE" => ParseOpenLike(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_LIVE_ROOM_ENTER" => ParseOpenEnter(data, baseCommand, context),
						"LIVE_OPEN_PLATFORM_LIVE_START" => System(BilibiliMessageType.LiveStart, baseCommand, "直播开始了", context),
						"LIVE_OPEN_PLATFORM_LIVE_END" => System(BilibiliMessageType.LiveEnd, baseCommand, "直播结束了", context),
						_ => null
					};

					switch (baseCommand)
					{
						case "LIVE_OPEN_PLATFORM_SUPER_CHAT_DEL" when data.Prop("message_ids") is { ValueKind: JsonValueKind.Array } openIds:
							foreach (var id in openIds.EnumerateArray())
							{
								result.DeletedMessageIds.Add(SuperChatMessageId(((JsonElement?) id).Str(string.Empty)));
							}

							break;
						// Only our own game counts, an old session ending late must not kill the current one
						case "LIVE_OPEN_PLATFORM_INTERACTION_END" when context.OpenPlatformGameId == null || data.Prop("game_id").Str() is not { } endedGameId ||
						                                              endedGameId == context.OpenPlatformGameId:
							result.OpenPlatformSessionEnded = true;
							break;
					}
				}

				if (message != null)
				{
					result.Messages.Add(message);
				}
				else if (result.Messages.Count == 0)
				{
					_logger.Verbose("Bilibili command {Command} produced no message", command);
				}

				return result;
			}
			catch (Exception e)
			{
				// Payload formats change without notice, never let a single message take down the connection
				_logger.Warning(e, "Failed to parse a Bilibili message");
				return BilibiliParseResult.Empty;
			}
		}

		#region Open platform

		private BilibiliMessage? ParseOpenDanmaku(JsonElement? data, string command, BilibiliParseContext context)
		{
			var text = data.Prop("msg").Str(string.Empty);
			if (text.Length == 0 || GiftDanmakuTexts.Contains(text))
			{
				return null;
			}

			var sender = CreateOpenUser(data, context);
			var emotes = new List<IChatEmote>();
			var type = BilibiliMessageType.Danmaku;

			var emojiUrl = data.Prop("emoji_img_url").Str(string.Empty);
			if (data.Prop("dm_type").Int() == 1 && emojiUrl.Length > 0 && text.Length > 0)
			{
				type = BilibiliMessageType.Sticker;
				emotes.Add(new BilibiliEmote(text, text, 0, text.Length - 1, emojiUrl, emojiUrl.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)));
			}
			else if (context.HandleEmojis)
			{
				AddUnicodeEmojis(emotes, text);
			}

			var metadata = BaseMetadata(type, command, sender);
			var replyName = data.Prop("reply_uname").Str(string.Empty);
			if (replyName.Length > 0)
			{
				metadata["bilibili.reply.name"] = replyName;
			}

			if (command.EndsWith("_MIRROR", StringComparison.Ordinal) || data.Prop("is_mirror").Bool())
			{
				metadata[BilibiliMessage.MIRROR_METADATA_KEY] = "1";
			}

			// union_id stays the same across apps of one developer, open_id doesn't
			foreach (var (field, key) in new[] { ("open_id", "bilibili.user.open_id"), ("union_id", "bilibili.user.union_id"), ("reply_open_id", "bilibili.reply.open_id") })
			{
				var value = data.Prop(field).Str(string.Empty);
				if (value.Length > 0)
				{
					metadata[key] = value;
				}
			}

			var gloryLevel = data.Prop("glory_level").Int();
			if (gloryLevel > 0)
			{
				metadata["bilibili.user.glory_level"] = gloryLevel.ToString(CultureInfo.InvariantCulture);
			}

			return new BilibiliMessage(data.Prop("msg_id").Str() ?? Guid.NewGuid().ToString(), false, false, text, sender, context.Channel, SortEmotes(emotes),
				new ReadOnlyDictionary<string, string>(metadata), type, command, string.Empty, null, null, null, data.Prop("timestamp").Long());
		}

		private BilibiliMessage ParseOpenGift(JsonElement? data, string command, BilibiliParseContext context)
		{
			var sender = CreateOpenUser(data, context);
			var giftId = data.Prop("gift_id").Long();
			var count = Math.Max(1, data.Prop("gift_num").Int(1));
			var isPaid = data.Prop("paid").Bool();
			// Unit price in "gold seeds", 1000 = 1 CNY. r_price is what was actually paid (price can be the pre-discount or revealed blind box value).
			var totalPrice = isPaid ? (data.Prop("r_price") ?? data.Prop("price")).Long() * count / 1000m : 0m;
			var icon = data.Prop("gift_icon").Str();
			if (icon == null)
			{
				ResolveGiftIcon(giftId, context, ref icon);
			}

			var gift = new BilibiliGiftInfo(giftId, data.Prop("gift_name").Str(string.Empty), count, totalPrice, isPaid, icon ?? string.Empty, "投喂");
			return CreateGiftMessage(gift, sender, command, data.Prop("msg_id").Str() ?? Guid.NewGuid().ToString(), data.Prop("timestamp").Long(), context);
		}

		private BilibiliMessage ParseOpenSuperChat(JsonElement? data, string command, BilibiliParseContext context)
		{
			var sender = CreateOpenUser(data, context);
			var startTime = data.Prop("start_time").Long();
			var endTime = data.Prop("end_time").Long();
			var superChat = new BilibiliSuperChatInfo(data.Prop("message_id").Str(string.Empty), data.Prop("rmb").Long(), (int) Math.Max(0, endTime - startTime), string.Empty);
			return CreateSuperChatMessage(superChat, data.Prop("message").Str(string.Empty), sender, command, data.Prop("timestamp").Long(), context);
		}

		private BilibiliMessage ParseOpenGuard(JsonElement? data, string command, BilibiliParseContext context)
		{
			var userInfo = data.Prop("user_info");
			var level = (BilibiliGuardLevel) Clamp(data.Prop("guard_level").Int(), 0, 3);
			var uid = userInfo.Prop("uid").Long();
			var id = uid != 0 ? uid.ToString(CultureInfo.InvariantCulture) : userInfo.Prop("open_id").Str(string.Empty);
			var sender = CreateUser(id, userInfo.Prop("uname").Str(string.Empty), string.Empty, false, false, level, ParseOpenMedal(data), userInfo.Prop("uface").Str(string.Empty),
				false, context);

			// price is per unit (1000 = 1 CNY), same as the web GUARD_BUY payload
			var count = Math.Max(1, data.Prop("guard_num").Int(1));
			var guard = new BilibiliGuardInfo(level, count, data.Prop("guard_unit").Str("月"), data.Prop("price").Long() * count / 1000m);
			return CreateGuardMessage(guard, GuardName(level), sender, command, data.Prop("timestamp").Long(), context);
		}

		private BilibiliMessage ParseOpenLike(JsonElement? data, string command, BilibiliParseContext context)
		{
			var sender = CreateOpenUser(data, context);
			var likeCount = data.Prop("like_count").Int();
			var text = data.Prop("like_text").Str("点赞了");
			return CreateEventMessage(BilibiliMessageType.Like, command, likeCount > 1 ? $"{text} ×{likeCount}" : text, sender, null, null, null, data.Prop("timestamp").Long(),
				context);
		}

		private BilibiliMessage ParseOpenEnter(JsonElement? data, string command, BilibiliParseContext context)
		{
			var sender = CreateOpenUser(data, context);
			return CreateEventMessage(BilibiliMessageType.Enter, command, "进入了直播间", sender, null, null, null, data.Prop("timestamp").Long(), context);
		}

		private BilibiliUser CreateOpenUser(JsonElement? data, BilibiliParseContext context)
		{
			var uid = data.Prop("uid").Long();
			var openId = data.Prop("open_id").Str(string.Empty);
			var id = uid != 0 ? uid.ToString(CultureInfo.InvariantCulture) : openId;
			var isBroadcaster = (uid != 0 && uid == context.AnchorUid) || (openId.Length > 0 && openId == context.AnchorOpenId);
			return CreateUser(id, data.Prop("uname").Str(string.Empty), string.Empty, data.Prop("is_admin").Int() == 1, isBroadcaster,
				(BilibiliGuardLevel) Clamp(data.Prop("guard_level").Int(), 0, 3), ParseOpenMedal(data), data.Prop("uface").Str(string.Empty), false, context);
		}

		private static BilibiliMedal? ParseOpenMedal(JsonElement? data)
		{
			var name = data.Prop("fans_medal_name").Str(string.Empty);
			var level = data.Prop("fans_medal_level").Int();
			return name.Length > 0 && level > 0
				? new BilibiliMedal(name, level, string.Empty, data.Prop("fans_medal_wearing_status").Bool(), true)
				: null;
		}

		#endregion

		#region Message factories

		private BilibiliMessage CreateGiftMessage(BilibiliGiftInfo gift, BilibiliUser sender, string command, string id, long timestamp, BilibiliParseContext context)
		{
			return CreateEventMessage(BilibiliMessageType.Gift, command, FormatGift(gift), sender, gift, null, null, timestamp, context, id);
		}

		internal static string FormatGift(BilibiliGiftInfo gift)
		{
			var text = $"{gift.Action} {gift.GiftName} ×{gift.Count}";
			return gift.IsPaid && gift.TotalPrice > 0 ? $"{text}（¥{gift.TotalPrice:0.##}）" : text;
		}

		private BilibiliMessage CreateSuperChatMessage(BilibiliSuperChatInfo superChat, string content, BilibiliUser sender, string command, long timestamp,
			BilibiliParseContext context)
		{
			var emotes = new List<IChatEmote>();
			var prefix = $"【SC ¥{superChat.Price:0.##}】";
			if (context.HandleEmojis)
			{
				AddUnicodeEmojis(emotes, prefix + content);
			}

			var metadata = BaseMetadata(BilibiliMessageType.SuperChat, command, sender);
			metadata["bilibili.sc.price"] = superChat.Price.ToString(CultureInfo.InvariantCulture);
			metadata["bilibili.sc.duration"] = superChat.DurationSeconds.ToString(CultureInfo.InvariantCulture);
			metadata["bilibili.sc.content"] = content;

			// Super chats are user content, so they are not flagged as system messages
			return new BilibiliMessage(SuperChatMessageId(superChat.SuperChatId), false, false, prefix + content, sender, context.Channel, SortEmotes(emotes),
				new ReadOnlyDictionary<string, string>(metadata), BilibiliMessageType.SuperChat, command, string.Empty, null, superChat, null, timestamp);
		}

		private BilibiliMessage CreateGuardMessage(BilibiliGuardInfo guard, string guardName, BilibiliUser sender, string command, long timestamp, BilibiliParseContext context)
		{
			return CreateEventMessage(BilibiliMessageType.GuardPurchase, command, $"开通了 {guardName} ×{guard.Count}{guard.Unit}", sender, null, null, guard, timestamp, context);
		}

		private BilibiliMessage System(BilibiliMessageType type, string command, string text, BilibiliParseContext context)
		{
			var sender = CreateUser(context.AnchorUid.ToString(CultureInfo.InvariantCulture), context.Channel.Name, string.Empty, true, true, BilibiliGuardLevel.None, null,
				string.Empty, false, context);
			return CreateEventMessage(type, command, text, sender, null, null, null, 0, context);
		}

		private static BilibiliMessage CreateEventMessage(BilibiliMessageType type, string command, string text, BilibiliUser sender, BilibiliGiftInfo? gift,
			BilibiliSuperChatInfo? superChat, BilibiliGuardInfo? guard, long timestamp, BilibiliParseContext context, string? id = null)
		{
			var metadata = BaseMetadata(type, command, sender);
			if (gift != null)
			{
				metadata["bilibili.gift.id"] = gift.GiftId.ToString(CultureInfo.InvariantCulture);
				metadata["bilibili.gift.name"] = gift.GiftName;
				metadata["bilibili.gift.count"] = gift.Count.ToString(CultureInfo.InvariantCulture);
				metadata["bilibili.gift.price"] = gift.TotalPrice.ToString(CultureInfo.InvariantCulture);
				metadata["bilibili.gift.paid"] = gift.IsPaid ? "1" : "0";
				metadata["bilibili.gift.icon"] = gift.IconUrl;
			}

			if (guard != null)
			{
				metadata["bilibili.guard.level"] = ((int) guard.Level).ToString(CultureInfo.InvariantCulture);
				metadata["bilibili.guard.count"] = guard.Count.ToString(CultureInfo.InvariantCulture);
				metadata["bilibili.guard.price"] = guard.TotalPrice.ToString(CultureInfo.InvariantCulture);
			}

			return new BilibiliMessage(id ?? Guid.NewGuid().ToString(), true, false, text, sender, context.Channel, new ReadOnlyCollection<IChatEmote>(Array.Empty<IChatEmote>()),
				new ReadOnlyDictionary<string, string>(metadata), type, command, string.Empty, gift, superChat, guard, timestamp);
		}

		/// <summary>
		/// Creates a local-only message, e.g. for echoing messages that could not be sent.
		/// </summary>
		internal static BilibiliMessage CreateLocalMessage(string text, BilibiliUser sender, BilibiliChannel channel)
		{
			var metadata = new Dictionary<string, string> { ["bilibili.type"] = nameof(BilibiliMessageType.Local), ["bilibili.command"] = "LOCAL" };
			return new BilibiliMessage(Guid.NewGuid().ToString(), false, false, text, sender, channel, new ReadOnlyCollection<IChatEmote>(Array.Empty<IChatEmote>()),
				new ReadOnlyDictionary<string, string>(metadata), BilibiliMessageType.Local, "LOCAL", string.Empty, null, null, null, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		}

		private static BilibiliMessage WithMetadata(BilibiliMessage message, string key, string value)
		{
			var metadata = message.Metadata != null ? new Dictionary<string, string>(message.Metadata) : new Dictionary<string, string>();
			metadata[key] = value;
			return new BilibiliMessage(message.Id, message.IsSystemMessage, message.IsMentioned, message.Message, message.BilibiliSender, message.Channel, message.Emotes,
				new ReadOnlyDictionary<string, string>(metadata), message.Type, message.Command, message.Color, message.Gift, message.SuperChat, message.Guard, message.Timestamp);
		}

		internal static BilibiliMessage WithGift(BilibiliMessage message, BilibiliGiftInfo gift)
		{
			var metadata = message.Metadata != null ? new Dictionary<string, string>(message.Metadata) : new Dictionary<string, string>();
			metadata["bilibili.gift.count"] = gift.Count.ToString(CultureInfo.InvariantCulture);
			metadata["bilibili.gift.price"] = gift.TotalPrice.ToString(CultureInfo.InvariantCulture);
			return new BilibiliMessage(message.Id, message.IsSystemMessage, message.IsMentioned, FormatGift(gift), message.BilibiliSender, message.Channel, message.Emotes,
				new ReadOnlyDictionary<string, string>(metadata), message.Type, message.Command, message.Color, gift, message.SuperChat, message.Guard, message.Timestamp);
		}

		private static Dictionary<string, string> BaseMetadata(BilibiliMessageType type, string command, BilibiliUser sender)
		{
			var metadata = new Dictionary<string, string>
			{
				["bilibili.type"] = type.ToString(),
				["bilibili.command"] = command,
				["bilibili.user.guard"] = ((int) sender.GuardLevel).ToString(CultureInfo.InvariantCulture)
			};

			if (sender.AvatarUrl.Length > 0)
			{
				metadata["bilibili.user.avatar"] = sender.AvatarUrl;
			}

			if (sender.Medal != null)
			{
				metadata["bilibili.medal.name"] = sender.Medal.Name;
				metadata["bilibili.medal.level"] = sender.Medal.Level.ToString(CultureInfo.InvariantCulture);
			}

			return metadata;
		}

		internal static string SuperChatMessageId(string superChatId) => "sc_" + superChatId;

		#endregion

		#region Extension hooks

		/// <summary>
		/// Lets an extension parse commands of other connection types. Set <paramref name="handled"/> to skip the open platform commands.
		/// </summary>
		partial void ParseExtension(string baseCommand, JsonElement? root, JsonElement? data, BilibiliParseContext context, BilibiliParseResult result,
			ref BilibiliMessage? message, ref bool handled);

		/// <summary>
		/// Fallback for gift payloads without an icon.
		/// </summary>
		partial void ResolveGiftIcon(long giftId, BilibiliParseContext context, ref string? icon);

		#endregion

		#region Helpers

		internal static BilibiliUser CreateUser(string id, string userName, string nameColor, bool isModerator, bool isBroadcaster, BilibiliGuardLevel guardLevel,
			BilibiliMedal? medal, string avatar, bool isNameMasked, BilibiliParseContext context)
		{
			// Anonymous/masked users all have uid 0. Keep them apart (gift combining, blocking by id) by their (masked) name.
			if (id == "0" && userName.Length > 0)
			{
				id = "0:" + userName;
			}

			var config = context.Config;
			var displayName = new StringBuilder();
			if (isModerator && !isBroadcaster && config.NameShowAdmin)
			{
				displayName.Append("[房管]");
			}

			if (guardLevel != BilibiliGuardLevel.None && config.NameShowGuard)
			{
				displayName.Append('[').Append(GuardName(guardLevel)).Append(']');
			}

			if (medal != null && config.NameShowMedal)
			{
				displayName.Append('[').Append(medal.Name).Append(' ').Append(medal.Level).Append(']');
			}

			if (displayName.Length > 0)
			{
				displayName.Append(' ');
			}

			displayName.Append(userName);

			var color = !string.IsNullOrEmpty(nameColor) ? nameColor : guardLevel switch
			{
				BilibiliGuardLevel.Governor => "#FF5C5C",
				BilibiliGuardLevel.Admiral => "#E17AFF",
				BilibiliGuardLevel.Captain => "#00D1F1",
				_ => DefaultNameColors[(int) ((uint) StableHash(id) % DefaultNameColors.Length)]
			};

			return new BilibiliUser(id, userName, displayName.ToString(), color, isBroadcaster, isModerator || isBroadcaster, guardLevel, medal, avatar, isNameMasked);
		}

		private static string GuardName(BilibiliGuardLevel level) => level switch
		{
			BilibiliGuardLevel.Governor => "总督",
			BilibiliGuardLevel.Admiral => "提督",
			BilibiliGuardLevel.Captain => "舰长",
			_ => string.Empty
		};

		private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

		// string.GetHashCode is randomized per process on some runtimes, colors should stay stable between sessions
		private static int StableHash(string value)
		{
			unchecked
			{
				var hash = 23;
				foreach (var c in value)
				{
					hash = hash * 31 + c;
				}

				return hash;
			}
		}

		private static void AddUnicodeEmojis(List<IChatEmote> emotes, string text)
		{
			for (var i = 0; i < text.Length; i++)
			{
				var leaf = Emoji.Twemoji.Emojis.EmojiReferenceData.LookupLeaf(text, i);
				if (leaf == null)
				{
					continue;
				}

				var start = i;
				i += leaf.Depth;
				if (!Overlaps(emotes, start, i))
				{
					emotes.Add(new Models.Shared.Emoji(leaf.Key, leaf.Key, start, i, leaf.Url));
				}
			}
		}

		private static bool Overlaps(List<IChatEmote> emotes, int start, int end)
		{
			foreach (var emote in emotes)
			{
				if (start <= emote.EndIndex && end >= emote.StartIndex)
				{
					return true;
				}
			}

			return false;
		}

		private static ReadOnlyCollection<IChatEmote> SortEmotes(List<IChatEmote> emotes)
		{
			emotes.Sort((a, b) => a.StartIndex.CompareTo(b.StartIndex));
			return new ReadOnlyCollection<IChatEmote>(emotes);
		}

		#endregion
	}


}
