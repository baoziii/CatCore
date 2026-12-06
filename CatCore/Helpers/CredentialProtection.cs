using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace CatCore.Helpers
{
	/// <summary>
	/// Protects credential files at rest, so copying the file to another machine or account doesn't give away the secrets.
	/// Uses Windows DPAPI (current user) when available, otherwise falls back to AES with a key derived from the machine and user name,
	/// which is only obfuscation.
	/// </summary>
	internal static class CredentialProtection
	{
		private const string HEADER_PREFIX = "CatCoreProtected/1 ";
		private const string SCHEME_DPAPI = "dpapi";
		private const string SCHEME_LOCAL = "local";

		// Ties the protected blob to CatCore, so other DPAPI users of the same account can't unprotect it by accident
		private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CatCore credentials v1");

		public static bool IsProtected(byte[] content)
		{
			var prefix = Encoding.ASCII.GetBytes(HEADER_PREFIX);
			if (content.Length < prefix.Length)
			{
				return false;
			}

			for (var i = 0; i < prefix.Length; i++)
			{
				if (content[i] != prefix[i])
				{
					return false;
				}
			}

			return true;
		}

		public static byte[] Protect(byte[] plain)
		{
			string scheme;
			byte[] cipher;
			try
			{
				cipher = Dpapi.Protect(plain, Entropy);
				scheme = SCHEME_DPAPI;
			}
			catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
			{
				cipher = Local.Protect(plain);
				scheme = SCHEME_LOCAL;
			}

			return Encoding.ASCII.GetBytes(HEADER_PREFIX + scheme + "\n" + Convert.ToBase64String(cipher) + "\n");
		}

		/// <exception cref="CryptographicException">The file was protected for another machine or account, or is damaged.</exception>
		public static byte[] Unprotect(byte[] content)
		{
			var text = Encoding.ASCII.GetString(content);
			var newline = text.IndexOf('\n');
			if (!IsProtected(content) || newline < 0)
			{
				throw new CryptographicException("Not a protected credentials file");
			}

			var scheme = text.Substring(HEADER_PREFIX.Length, newline - HEADER_PREFIX.Length).Trim();
			byte[] cipher;
			try
			{
				cipher = Convert.FromBase64String(text.Substring(newline + 1).Trim());
			}
			catch (FormatException e)
			{
				throw new CryptographicException("Damaged credentials file", e);
			}

			try
			{
				return scheme switch
				{
					SCHEME_DPAPI => Dpapi.Unprotect(cipher, Entropy),
					SCHEME_LOCAL => Local.Unprotect(cipher),
					_ => throw new CryptographicException($"Unknown protection scheme {scheme}")
				};
			}
			catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
			{
				throw new CryptographicException("The credentials file can't be read on this machine", e);
			}
		}

		private static class Dpapi
		{
			private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

			[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
			private struct DataBlob
			{
				public int cbData;
				public IntPtr pbData;
			}

			[DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
			private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, ref DataBlob pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct,
				int dwFlags, out DataBlob pDataOut);

			[DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
			private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct,
				int dwFlags, out DataBlob pDataOut);

			[DllImport("kernel32.dll")]
			private static extern IntPtr LocalFree(IntPtr hMem);

			public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, true);

			public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, false);

			private static byte[] Run(byte[] data, byte[] entropy, bool protect)
			{
				if (Environment.OSVersion.Platform != PlatformID.Win32NT)
				{
					throw new DllNotFoundException("DPAPI is only available on Windows");
				}

				var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
				var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
				var output = default(DataBlob);
				try
				{
					var input = new DataBlob { cbData = data.Length, pbData = dataHandle.AddrOfPinnedObject() };
					var entropyBlob = new DataBlob { cbData = entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };
					var ok = protect
						? CryptProtectData(ref input, "CatCore", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
						: CryptUnprotectData(ref input, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
					if (!ok)
					{
						var error = Marshal.GetLastWin32Error();
						if (protect)
						{
							throw new Win32Exception(error);
						}

						// Wrong account/machine or damaged data
						throw new CryptographicException($"DPAPI could not unprotect the data (error {error})");
					}

					var result = new byte[output.cbData];
					Marshal.Copy(output.pbData, result, 0, output.cbData);
					return result;
				}
				finally
				{
					if (output.pbData != IntPtr.Zero)
					{
						LocalFree(output.pbData);
					}

					dataHandle.Free();
					entropyHandle.Free();
				}
			}
		}

		private static class Local
		{
			private static byte[] Key()
			{
				using var sha = SHA256.Create();
				return sha.ComputeHash(Encoding.UTF8.GetBytes($"CatCore|{Environment.MachineName}|{Environment.UserName}|{Encoding.UTF8.GetString(Entropy)}"));
			}

			public static byte[] Protect(byte[] plain)
			{
				using var aes = Aes.Create();
				aes.Key = Key();
				aes.GenerateIV();
				using var output = new MemoryStream();
				output.Write(aes.IV, 0, aes.IV.Length);
				using (var encryptor = aes.CreateEncryptor())
				using (var crypto = new CryptoStream(output, encryptor, CryptoStreamMode.Write))
				{
					crypto.Write(plain, 0, plain.Length);
				}

				return output.ToArray();
			}

			public static byte[] Unprotect(byte[] cipher)
			{
				using var aes = Aes.Create();
				aes.Key = Key();
				var iv = new byte[aes.BlockSize / 8];
				if (cipher.Length < iv.Length)
				{
					throw new CryptographicException("Damaged credentials file");
				}

				Array.Copy(cipher, iv, iv.Length);
				aes.IV = iv;
				using var decryptor = aes.CreateDecryptor();
				return decryptor.TransformFinalBlock(cipher, iv.Length, cipher.Length - iv.Length);
			}
		}
	}
}
