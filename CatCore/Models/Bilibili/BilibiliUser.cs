using CatCore.Models.Shared;
using JetBrains.Annotations;

namespace CatCore.Models.Bilibili
{
	/// <summary>
	/// Guard ("大航海") level. Lower value = higher tier, matching Bilibili's own numbering.
	/// </summary>
	public enum BilibiliGuardLevel
	{
		None = 0,
		Governor = 1, // 总督
		Admiral = 2, // 提督
		Captain = 3 // 舰长
	}

	/// <summary>
	/// Fan medal ("粉丝牌") a user is wearing.
	/// </summary>
	public sealed class BilibiliMedal
	{
		[PublicAPI]
		public string Name { get; }

		[PublicAPI]
		public int Level { get; }

		/// <summary>
		/// Medal color as "#RRGGBB", empty when unknown.
		/// </summary>
		[PublicAPI]
		public string Color { get; }

		/// <summary>
		/// Whether the medal belongs to the streamer of the current room.
		/// </summary>
		[PublicAPI]
		public bool IsFromCurrentRoom { get; }

		/// <summary>
		/// Whether the medal is "lit" (the user has interacted recently).
		/// </summary>
		[PublicAPI]
		public bool IsLit { get; }

		public BilibiliMedal(string name, int level, string color, bool isFromCurrentRoom, bool isLit)
		{
			Name = name;
			Level = level;
			Color = color;
			IsFromCurrentRoom = isFromCurrentRoom;
			IsLit = isLit;
		}
	}

	public sealed class BilibiliUser : IChatUser
	{
		/// <summary>
		/// The uid, or the open id when connected through the open platform (which hides uids).
		/// </summary>
		[PublicAPI]
		public string Id { get; }

		[PublicAPI]
		public string UserName { get; }

		/// <summary>
		/// The user name, optionally decorated with guard/medal/admin prefixes depending on the configuration.
		/// </summary>
		[PublicAPI]
		public string DisplayName { get; }

		[PublicAPI]
		public string Color { get; }

		[PublicAPI]
		public bool IsBroadcaster { get; }

		/// <summary>
		/// Room admin ("房管").
		/// </summary>
		[PublicAPI]
		public bool IsModerator { get; }

		[PublicAPI]
		public BilibiliGuardLevel GuardLevel { get; }

		[PublicAPI]
		public BilibiliMedal? Medal { get; }

		/// <summary>
		/// Avatar url, empty when unknown.
		/// </summary>
		[PublicAPI]
		public string AvatarUrl { get; }

		/// <summary>
		/// True when Bilibili masked the user name (partial names). The open platform always sends full names.
		/// </summary>
		[PublicAPI]
		public bool IsNameMasked { get; }

		public BilibiliUser(string id, string userName, string displayName, string color, bool isBroadcaster, bool isModerator, BilibiliGuardLevel guardLevel, BilibiliMedal? medal,
			string avatarUrl, bool isNameMasked)
		{
			Id = id;
			UserName = userName;
			DisplayName = displayName;
			Color = color;
			IsBroadcaster = isBroadcaster;
			IsModerator = isModerator;
			GuardLevel = guardLevel;
			Medal = medal;
			AvatarUrl = avatarUrl;
			IsNameMasked = isNameMasked;
		}
	}
}
