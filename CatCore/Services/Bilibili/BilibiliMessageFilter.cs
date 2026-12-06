using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CatCore.Models.Bilibili;
using CatCore.Models.Config;

namespace CatCore.Services.Bilibili
{
	/// <summary>
	/// Decides which messages are forwarded to consumers, based on the message type toggles and block lists.
	/// </summary>
	internal static class BilibiliMessageFilter
	{
		private static readonly Dictionary<char, char> NumeralMap = BuildNumeralMap();

		public static bool ShouldForward(BilibiliMessage message, BilibiliConfig config)
		{
			return IsTypeEnabled(message, config) && !IsBlocked(message, config);
		}

		private static bool IsTypeEnabled(BilibiliMessage message, BilibiliConfig config)
		{
			return message.Type switch
			{
				BilibiliMessageType.Danmaku or BilibiliMessageType.Sticker => config.ShowDanmaku &&
				                                                               (config.ShowMirrorDanmaku || message.Metadata?.ContainsKey(BilibiliMessage.MIRROR_METADATA_KEY) != true),
				BilibiliMessageType.SuperChat => config.ShowSuperChat,
				BilibiliMessageType.Gift => message.Gift is { IsPaid: true } ? config.ShowPaidGifts : config.ShowFreeGifts,
				BilibiliMessageType.GuardPurchase => config.ShowGuardPurchase,
				BilibiliMessageType.Enter => config.ShowEnter,
				BilibiliMessageType.GuardEnter => config.ShowGuardEnter,
				BilibiliMessageType.Follow => config.ShowFollow,
				BilibiliMessageType.Share => config.ShowShare,
				BilibiliMessageType.Like => config.ShowLike,
				BilibiliMessageType.LiveStart or BilibiliMessageType.LiveEnd or BilibiliMessageType.RoomChanged => config.ShowRoomEvents,
				BilibiliMessageType.Warning => config.ShowWarnings,
				BilibiliMessageType.UserBlocked => config.ShowUserBlocked,
				_ => true
			};
		}

		internal static bool IsBlocked(BilibiliMessage message, BilibiliConfig config)
		{
			var sender = message.BilibiliSender;
			if (sender.IsBroadcaster || message.Type == BilibiliMessageType.Local)
			{
				return false;
			}

			if (config.BlockedUserIds.Count > 0 && config.BlockedUserIds.Any(id => string.Equals(id?.Trim(), sender.Id, StringComparison.Ordinal)))
			{
				return true;
			}

			if (config.BlockedUserNames.Count > 0 && IsUserNameBlocked(sender.UserName, config.BlockedUserNames))
			{
				return true;
			}

			if (config.BlockedKeywords.Count > 0 && message.Type is BilibiliMessageType.Danmaku or BilibiliMessageType.SuperChat)
			{
				var content = message.Message;
				foreach (var keyword in config.BlockedKeywords)
				{
					if (!string.IsNullOrWhiteSpace(keyword) && content.IndexOf(keyword.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
					{
						return true;
					}
				}
			}

			return false;
		}

		internal static bool IsUserNameBlocked(string userName, IEnumerable<string> rules)
		{
			string? digits = null;
			foreach (var rawRule in rules)
			{
				var rule = rawRule?.Trim();
				if (string.IsNullOrEmpty(rule))
				{
					continue;
				}

				if (rule![0] == '#')
				{
					// Every '#' rule is checked (the old implementation returned after the first one)
					var expected = rule.Substring(1);
					digits ??= ExtractDigits(userName);
					if (expected.Length > 0 && digits.IndexOf(expected, StringComparison.Ordinal) >= 0)
					{
						return true;
					}
				}
				else if (string.Equals(rule, userName, StringComparison.Ordinal))
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		/// Extracts all digits after normalizing Chinese, financial, circled and full-width numerals, e.g. "加壹二③qq４" → "1234".
		/// </summary>
		internal static string ExtractDigits(string value)
		{
			var builder = new StringBuilder();
			foreach (var c in value)
			{
				if (c >= '0' && c <= '9')
				{
					builder.Append(c);
				}
				else if (NumeralMap.TryGetValue(c, out var digit))
				{
					builder.Append(digit);
				}
			}

			return builder.ToString();
		}

		private static Dictionary<char, char> BuildNumeralMap()
		{
			var map = new Dictionary<char, char>();
			void Add(string characters, char digit)
			{
				foreach (var c in characters)
				{
					map[c] = digit;
				}
			}

			Add("零〇○⓪０", '0');
			Add("一壹①⑴１", '1');
			Add("二贰两②⑵２", '2');
			Add("三叁③⑶３", '3');
			Add("四肆④⑷４", '4');
			Add("五伍⑤⑸５", '5');
			Add("六陆⑥⑹６", '6');
			Add("七柒⑦⑺７", '7');
			Add("八捌⑧⑻８", '8');
			Add("九玖⑨⑼９", '9');
			return map;
		}
	}
}
