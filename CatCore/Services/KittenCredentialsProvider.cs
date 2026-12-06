using System;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using CatCore.Helpers;
using CatCore.Models.Credentials;
using CatCore.Services.Interfaces;
using Serilog;

namespace CatCore.Services
{
	internal abstract class KittenCredentialsProvider<T> where T : class, ICredentials, IEquatable<T>, new()
	{
		private readonly SemaphoreSlim _locker = new(1, 1);

		private readonly ILogger _logger;
		private readonly IKittenPathProvider _pathProvider;

		private readonly JsonSerializerOptions _jsonSerializerOptions;

		private readonly string _credentialsFilePath;

		private string? _credentialsFileName;
		private string CredentialsFilename => _credentialsFileName ??= $"{nameof(CatCore)}Credentials - {ServiceType}.json";

		protected abstract string ServiceType { get; }

		protected T Credentials { get; private set; } = null!;

		public event Action? OnCredentialsChanged;

		protected KittenCredentialsProvider(ILogger logger, IKittenPathProvider pathProvider)
		{
			_logger = logger;
			_pathProvider = pathProvider;

			_jsonSerializerOptions = new JsonSerializerOptions { WriteIndented = true };

			_credentialsFilePath = Path.Combine(pathProvider.DataPath, CredentialsFilename);

			// Initializing internally
			Load();
		}

		private void Store()
		{
			try
			{
				_locker.Wait();

				_logger.Information("Storing credentials for service {ServiceType}", ServiceType);

				if (!Directory.Exists(_pathProvider.DataPath))
				{
					Directory.CreateDirectory(_pathProvider.DataPath);
				}

				WriteToDiskNoSafeGuards(PrepareForStorage(Credentials));

				OnCredentialsChanged?.Invoke();
			}
			catch (Exception e)
			{
				_logger.Error(e, "An error occurred while trying to store the config for service {ServiceType}", ServiceType);
			}
			finally
			{
				_locker.Release();
			}
		}

		/// <summary>
		/// Lets a provider leave values out of the file while keeping them in memory.
		/// </summary>
		protected virtual T PrepareForStorage(T credentials) => credentials;

		/// <summary>
		/// Encrypts the file for the current Windows user (DPAPI), so a copied file is useless elsewhere. Plain files are converted on load.
		/// </summary>
		protected virtual bool ProtectOnDisk => false;

		// If credentials objects are deemed equal, then the credentials object is only updated in-memory, but not persisted to disk
		protected void UpdateCredentials(T credentials)
		{
			var shouldStore = !credentials.Equals(Credentials);
			Credentials = credentials;

			if (shouldStore)
			{
				Store();
			}
		}

		private void Load()
		{
			try
			{
				_locker.Wait();

				_logger.Information("Loading credentials for service {ServiceType}", ServiceType);

				if (!Directory.Exists(_pathProvider.DataPath))
				{
					Directory.CreateDirectory(_pathProvider.DataPath);
				}

				if (!File.Exists(_credentialsFilePath))
				{
					WriteToDiskNoSafeGuards(Credentials = new T());
					return;
				}

				var content = File.ReadAllBytes(_credentialsFilePath);
				var isProtected = CredentialProtection.IsProtected(content);
				if (isProtected)
				{
					content = CredentialProtection.Unprotect(content);
				}

				Credentials = JsonSerializer.Deserialize<T>(content, _jsonSerializerOptions) ?? new T();
				if (ProtectOnDisk && !isProtected)
				{
					_logger.Information("Encrypting the stored credentials for service {ServiceType}", ServiceType);
					WriteToDiskNoSafeGuards(PrepareForStorage(Credentials));
				}
			}
			catch (CryptographicException)
			{
				// Copied from another machine/account or damaged. Never log details, the content is secret.
				_logger.Warning("The stored credentials for service {ServiceType} can't be decrypted on this machine and were reset", ServiceType);
				WriteToDiskNoSafeGuards(Credentials = new T());
			}
			catch (Exception e)
			{
				_logger.Error(e, "An error occurred while trying to load the config for service {ServiceType}", ServiceType);
				WriteToDiskNoSafeGuards(Credentials = new T());
			}
			finally
			{
				_locker.Release();
			}
		}

		private void WriteToDiskNoSafeGuards(T credentials)
		{
			var content = JsonSerializer.SerializeToUtf8Bytes(credentials, _jsonSerializerOptions);
			if (ProtectOnDisk)
			{
				content = CredentialProtection.Protect(content);
			}

			using var fileStream = File.Open(_credentialsFilePath, FileMode.Create, FileAccess.Write);
			fileStream.Write(content, 0, content.Length);
			fileStream.Flush(true);
		}
	}
}