using System;
using CatCore.Models.Credentials;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Interfaces;
using Serilog;

namespace CatCore.Services.Bilibili
{
	internal sealed class BilibiliCredentialsProvider : KittenCredentialsProvider<BilibiliCredentials>, IBilibiliCredentialsProvider
	{
		private readonly object _updateLock = new();

		protected override string ServiceType => "Bilibili";

		protected override bool ProtectOnDisk => true;

		public BilibiliCredentialsProvider(ILogger logger, IKittenPathProvider pathProvider) : base(logger, pathProvider)
		{
		}

		public BilibiliCredentials Current => Credentials;

		protected override BilibiliCredentials PrepareForStorage(BilibiliCredentials credentials) => credentials.ForStorage();

		public void Update(Func<BilibiliCredentials, BilibiliCredentials> mutation)
		{
			lock (_updateLock)
			{
				UpdateCredentials(mutation(Credentials));
			}
		}
	}
}
