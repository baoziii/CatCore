using System;
using System.Text.Json.Serialization;

namespace CatCore.Models.Credentials
{
	/// <summary>
	/// Secrets for the Bilibili open platform. Stored separately from the settings and never returned by the internal API.
	/// </summary>
	internal sealed class BilibiliCredentials : ICredentials, IEquatable<BilibiliCredentials>
	{
		// Open platform app credentials. The app is not publicly released, so every user has to provide their own.
		public string? OpenPlatformAppId { get; }
		public string? OpenPlatformAccessKeyId { get; }
		public string? OpenPlatformAccessKeySecret { get; }

		/// <summary>
		/// The streamer's identity code ("身份码") for the open platform.
		/// </summary>
		public string? IdentityCode { get; }

		/// <summary>
		/// Bearer token for the optional remote signing service.
		/// </summary>
		public string? SignServiceToken { get; }

		/// <summary>
		/// Last open platform game id, used to end a dangling session (e.g. after a crash) before starting a new one.
		/// </summary>
		public string? LastGameId { get; }

		/// <summary>
		/// When set, the identity code is kept in memory only and never written to disk ("记住身份码" unchecked).
		/// </summary>
		public bool ForgetIdentityCode { get; }

		public BilibiliCredentials()
		{
		}

		[JsonConstructor]
		public BilibiliCredentials(string? openPlatformAppId, string? openPlatformAccessKeyId, string? openPlatformAccessKeySecret, string? identityCode,
			string? signServiceToken, string? lastGameId, bool forgetIdentityCode = false)
		{
			OpenPlatformAppId = openPlatformAppId;
			OpenPlatformAccessKeyId = openPlatformAccessKeyId;
			OpenPlatformAccessKeySecret = openPlatformAccessKeySecret;
			IdentityCode = identityCode;
			SignServiceToken = signServiceToken;
			LastGameId = lastGameId;
			ForgetIdentityCode = forgetIdentityCode;
		}

		[JsonIgnore]
		public bool HasOpenPlatformAppCredentials =>
			!string.IsNullOrWhiteSpace(OpenPlatformAppId) && !string.IsNullOrWhiteSpace(OpenPlatformAccessKeyId) && !string.IsNullOrWhiteSpace(OpenPlatformAccessKeySecret);

		public BilibiliCredentials With(string? openPlatformAppId = null, string? openPlatformAccessKeyId = null, string? openPlatformAccessKeySecret = null,
			string? identityCode = null, string? signServiceToken = null, string? lastGameId = null, bool? forgetIdentityCode = null)
		{
			return new BilibiliCredentials(
				openPlatformAppId ?? OpenPlatformAppId,
				openPlatformAccessKeyId ?? OpenPlatformAccessKeyId,
				openPlatformAccessKeySecret ?? OpenPlatformAccessKeySecret,
				identityCode ?? IdentityCode,
				signServiceToken ?? SignServiceToken,
				lastGameId ?? LastGameId,
				forgetIdentityCode ?? ForgetIdentityCode);
		}

		public BilibiliCredentials WithoutLastGameId() =>
			new(OpenPlatformAppId, OpenPlatformAccessKeyId, OpenPlatformAccessKeySecret, IdentityCode, SignServiceToken, null, ForgetIdentityCode);

		/// <summary>
		/// The version that is written to disk.
		/// </summary>
		public BilibiliCredentials ForStorage() =>
			ForgetIdentityCode
				? new(OpenPlatformAppId, OpenPlatformAccessKeyId, OpenPlatformAccessKeySecret, null, SignServiceToken, LastGameId, true)
				: this;

		public bool Equals(BilibiliCredentials? other)
		{
			if (ReferenceEquals(null, other))
			{
				return false;
			}

			if (ReferenceEquals(this, other))
			{
				return true;
			}

			return OpenPlatformAppId == other.OpenPlatformAppId && OpenPlatformAccessKeyId == other.OpenPlatformAccessKeyId &&
			       OpenPlatformAccessKeySecret == other.OpenPlatformAccessKeySecret && IdentityCode == other.IdentityCode && SignServiceToken == other.SignServiceToken &&
			       LastGameId == other.LastGameId && ForgetIdentityCode == other.ForgetIdentityCode;
		}

		public override bool Equals(object? obj) => ReferenceEquals(this, obj) || obj is BilibiliCredentials other && Equals(other);

		public override int GetHashCode()
		{
			unchecked
			{
				var hashCode = OpenPlatformAppId?.GetHashCode() ?? 0;
				hashCode = (hashCode * 397) ^ (IdentityCode?.GetHashCode() ?? 0);
				hashCode = (hashCode * 397) ^ (LastGameId?.GetHashCode() ?? 0);
				return hashCode;
			}
		}
	}
}
