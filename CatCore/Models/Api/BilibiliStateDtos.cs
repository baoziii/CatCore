using CatCore.Models.Config;

namespace CatCore.Models.Api
{
	/// <summary>
	/// State returned to the web portal. Never contains secrets, only whether they are set.
	/// </summary>
	internal sealed partial class BilibiliStateResponseDto
	{
		public BilibiliConfig Config { get; set; } = new();

		public string Status { get; set; } = string.Empty;
		public string StatusDetail { get; set; } = string.Empty;
		public string? ConnectedRoomId { get; set; }
		public string? AnchorName { get; set; }

		public bool HasIdentityCode { get; set; }
		public bool RememberIdentityCode { get; set; }
		public string OpenPlatformAppId { get; set; } = string.Empty;
		public bool HasOpenPlatformAccessKey { get; set; }
		public bool HasSignServiceToken { get; set; }
	}

	/// <summary>
	/// Update from the web portal. Secret fields: null keeps the current value, an empty string clears it.
	/// </summary>
	internal sealed partial class BilibiliStateRequestDto
	{
		public BilibiliConfig? Config { get; set; }

		public string? IdentityCode { get; set; }
		public string? OpenPlatformAppId { get; set; }
		public string? OpenPlatformAccessKeyId { get; set; }
		public string? OpenPlatformAccessKeySecret { get; set; }
		public string? SignServiceToken { get; set; }

		/// <summary>
		/// False keeps the identity code in memory only. Null leaves the setting unchanged.
		/// </summary>
		public bool? RememberIdentityCode { get; set; }
	}
}
