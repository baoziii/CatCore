using CatCore.Models.Shared;
using CatCore.Services.Bilibili.Interfaces;
using JetBrains.Annotations;

namespace CatCore.Models.Bilibili
{
	/// <summary>
	/// A Bilibili live room.
	/// </summary>
	public sealed class BilibiliChannel : IChatChannel<BilibiliChannel, BilibiliMessage>
	{
		private readonly IBilibiliChatService _service;

		/// <summary>
		/// The real (long) room id.
		/// </summary>
		[PublicAPI]
		public string Id { get; }

		/// <summary>
		/// The name of the streamer owning this room.
		/// </summary>
		[PublicAPI]
		public string Name { get; }

		/// <summary>
		/// The uid of the streamer owning this room. 0 when unknown (e.g. open platform mode, which only exposes open ids).
		/// </summary>
		[PublicAPI]
		public long AnchorUid { get; }

		internal BilibiliChannel(IBilibiliChatService service, string id, string name, long anchorUid)
		{
			_service = service;
			Id = id;
			Name = name;
			AnchorUid = anchorUid;
		}

		public object Clone() => new BilibiliChannel(_service, Id, Name, AnchorUid);

		/// <summary>
		/// Sends a danmaku to this room when the connection supports sending. The open platform is receive-only:
		/// messages that cannot be sent are echoed locally as system messages instead (configurable).
		/// </summary>
		public void SendMessage(string message) => _service.SendMessage(this, message);
	}
}
