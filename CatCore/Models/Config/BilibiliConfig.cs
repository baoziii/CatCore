using System.Collections.Generic;

namespace CatCore.Models.Config
{
	/// <summary>
	/// Bilibili settings. Connects through the live open platform (互动玩法), which is receive-only.
	/// </summary>
	internal sealed partial class BilibiliConfig
	{
		public bool Enabled { get; set; }

		// Message types
		public bool ShowDanmaku { get; set; } = true;

		/// <summary>
		/// Danmaku mirrored from the other room while linked with another streamer.
		/// </summary>
		public bool ShowMirrorDanmaku { get; set; } = true;
		public bool ShowSuperChat { get; set; } = true;
		public bool ShowPaidGifts { get; set; } = true;
		public bool ShowFreeGifts { get; set; } = true;
		public bool CombineGifts { get; set; } = true;
		public int GiftCombineWindowMs { get; set; } = 3000;
		public bool ShowGuardPurchase { get; set; } = true;
		public bool ShowEnter { get; set; }
		public bool ShowLike { get; set; } = true;
		public bool ShowRoomEvents { get; set; }

		// Not sent by the open platform, only by other connection types
		public bool ShowGuardEnter { get; set; } = true;
		public bool ShowFollow { get; set; } = true;
		public bool ShowShare { get; set; }
		public bool ShowWarnings { get; set; } = true;
		public bool ShowUserBlocked { get; set; }

		// Display name decorations
		public bool NameShowGuard { get; set; } = true;
		public bool NameShowMedal { get; set; } = true;
		public bool NameShowAdmin { get; set; } = true;

		// Block lists
		public List<string> BlockedUserIds { get; set; } = new();

		/// <summary>
		/// Exact user names. Entries starting with '#' match users whose name contains the given digits
		/// after normalizing Chinese/full-width/circled numerals (e.g. "#123" matches "壹二③").
		/// </summary>
		public List<string> BlockedUserNames { get; set; } = new();

		public List<string> BlockedKeywords { get; set; } = new();

		// Sending
		/// <summary>
		/// Show messages locally that could not be sent (the open platform is receive-only), so in-game bots stay usable.
		/// </summary>
		public bool EchoUnsentMessages { get; set; } = true;

		// Optional remote signing service for the open platform. Disabled unless a url is set and UseSignService is enabled.
		public bool UseSignService { get; set; }
		public string SignServiceUrl { get; set; } = string.Empty;
	}
}
