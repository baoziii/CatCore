using CatCore.Models.Bilibili;
using CatCore.Services.Interfaces;
using JetBrains.Annotations;

namespace CatCore.Services.Bilibili.Interfaces
{
	public interface IBilibiliService : IPlatformService<IBilibiliService, BilibiliChannel, BilibiliMessage>
	{
		/// <summary>
		/// Gives access to the connection state and sending.
		/// </summary>
		[PublicAPI]
		IBilibiliChatService GetChatService();
	}
}
