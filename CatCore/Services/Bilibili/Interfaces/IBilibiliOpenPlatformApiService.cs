using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CatCore.Services.Bilibili.Interfaces
{
	internal sealed record BilibiliOpenPlatformSession(string GameId, IReadOnlyList<string> WebSocketUrls, string AuthBody, long RoomId, string AnchorName, long AnchorUid, string AnchorOpenId);

	internal sealed record BilibiliOpenPlatformResult<T>(long Code, string Message, T? Value) where T : class
	{
		public bool Success => Code == 0 && Value != null;
	}

	internal interface IBilibiliOpenPlatformApiService
	{
		/// <summary>
		/// Whether the open platform can be used with the current credentials/configuration.
		/// </summary>
		bool IsConfigured(out string reason);

		Task<BilibiliOpenPlatformResult<BilibiliOpenPlatformSession>> Start(CancellationToken cancellationToken);

		Task<long> Heartbeat(string gameId, CancellationToken cancellationToken);

		Task End(string gameId, CancellationToken cancellationToken);
	}
}
