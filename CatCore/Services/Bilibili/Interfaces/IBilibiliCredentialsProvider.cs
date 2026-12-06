using System;
using CatCore.Models.Credentials;

namespace CatCore.Services.Bilibili.Interfaces
{
	internal interface IBilibiliCredentialsProvider
	{
		BilibiliCredentials Current { get; }

		/// <summary>
		/// Atomically replaces the credentials. Persisted to disk only when they actually changed.
		/// </summary>
		void Update(Func<BilibiliCredentials, BilibiliCredentials> mutation);

		event Action? OnCredentialsChanged;
	}
}
