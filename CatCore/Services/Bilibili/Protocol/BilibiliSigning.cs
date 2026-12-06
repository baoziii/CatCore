using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CatCore.Services.Bilibili.Protocol
{
	/// <summary>
	/// Request signing for the Bilibili live open platform (live-open.biliapi.com).
	/// </summary>
	internal static class BilibiliOpenPlatformSigner
	{
		/// <summary>
		/// Creates the headers required for a signed open platform request, including <c>Authorization</c>.
		/// </summary>
		public static List<KeyValuePair<string, string>> CreateHeaders(string jsonBody, string accessKeyId, string accessKeySecret, long unixTimestamp, string nonce)
		{
			var headers = new List<KeyValuePair<string, string>>
			{
				new("x-bili-accesskeyid", accessKeyId),
				new("x-bili-content-md5", Hashing.Md5Hex(jsonBody)),
				new("x-bili-signature-method", "HMAC-SHA256"),
				new("x-bili-signature-nonce", nonce),
				new("x-bili-signature-version", "1.0"),
				new("x-bili-timestamp", unixTimestamp.ToString())
			};

			// Header names are already in ordinal order, which is what the signature expects
			var signatureBase = string.Join("\n", headers.Select(kvp => kvp.Key + ":" + kvp.Value));
			headers.Add(new KeyValuePair<string, string>("Authorization", Hashing.HmacSha256Hex(signatureBase, accessKeySecret)));
			return headers;
		}
	}

	internal static class Hashing
	{
		public static string Md5Hex(string input)
		{
			using var md5 = MD5.Create();
			return ToHex(md5.ComputeHash(Encoding.UTF8.GetBytes(input)));
		}

		public static string HmacSha256Hex(string input, string secret)
		{
			using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
			return ToHex(hmac.ComputeHash(Encoding.UTF8.GetBytes(input)));
		}

		private static string ToHex(byte[] bytes)
		{
			var builder = new StringBuilder(bytes.Length * 2);
			foreach (var b in bytes)
			{
				builder.Append(b.ToString("x2"));
			}

			return builder.ToString();
		}
	}
}
