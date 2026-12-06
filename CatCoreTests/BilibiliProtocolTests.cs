using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using CatCore.Models.Bilibili;
using CatCore.Models.Config;
using CatCore.Services.Bilibili;
using CatCore.Services.Bilibili.Interfaces;
using CatCore.Services.Bilibili.Protocol;
using FluentAssertions;
using Xunit;

namespace CatCoreTests
{
	public class BilibiliProtocolTests
	{
		[Fact]
		public void CredentialsKeepIdentityCodeInMemoryWhenNotRemembered()
		{
			var credentials = new CatCore.Models.Credentials.BilibiliCredentials().With(openPlatformAppId: "1", identityCode: "CODE123", forgetIdentityCode: true);

			credentials.IdentityCode.Should().Be("CODE123");
			credentials.ForStorage().IdentityCode.Should().BeNull();
			credentials.ForStorage().OpenPlatformAppId.Should().Be("1");
			credentials.ForStorage().ForgetIdentityCode.Should().BeTrue();
			credentials.With(forgetIdentityCode: false).ForStorage().IdentityCode.Should().Be("CODE123");
			credentials.WithoutLastGameId().ForgetIdentityCode.Should().BeTrue();
		}

		[Fact]
		public void CredentialProtection_RoundTripsAndHidesContent()
		{
			var plain = System.Text.Encoding.UTF8.GetBytes("{\"IdentityCode\":\"SECRET123\"}");

			var stored = CatCore.Helpers.CredentialProtection.Protect(plain);

			CatCore.Helpers.CredentialProtection.IsProtected(stored).Should().BeTrue();
			CatCore.Helpers.CredentialProtection.IsProtected(plain).Should().BeFalse();
			System.Text.Encoding.UTF8.GetString(stored).Should().NotContain("SECRET123");
			CatCore.Helpers.CredentialProtection.Unprotect(stored).Should().Equal(plain);
		}

		[Fact]
		public void CredentialProtection_RejectsTamperedFiles()
		{
			var stored = System.Text.Encoding.ASCII.GetString(CatCore.Helpers.CredentialProtection.Protect(new byte[] { 1, 2, 3 }));
			var tampered = System.Text.Encoding.ASCII.GetBytes(stored.Substring(0, stored.IndexOf('\n') + 1) + "AAAA" + stored.Substring(stored.IndexOf('\n') + 5));

			FluentActions.Invoking(() => CatCore.Helpers.CredentialProtection.Unprotect(tampered)).Should().Throw<System.Security.Cryptography.CryptographicException>();
		}

		[Fact]
		public void CredentialsProvider_EncryptsPlainFileOnLoad()
		{
			var directory = Path.Combine(Path.GetTempPath(), "catcore-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			try
			{
				var file = Path.Combine(directory, "CatCoreCredentials - Bilibili.json");
				File.WriteAllText(file, "{\"OpenPlatformAppId\":\"42\",\"IdentityCode\":\"SECRET123\"}");

				var provider = new BilibiliCredentialsProvider(Serilog.Core.Logger.None, new TestPathProvider(directory));

				provider.Current.IdentityCode.Should().Be("SECRET123");
				File.ReadAllText(file).Should().NotContain("SECRET123").And.StartWith("CatCoreProtected/1 ");
				new BilibiliCredentialsProvider(Serilog.Core.Logger.None, new TestPathProvider(directory)).Current.OpenPlatformAppId.Should().Be("42");
			}
			finally
			{
				Directory.Delete(directory, true);
			}
		}

		private sealed class TestPathProvider : CatCore.Services.Interfaces.IKittenPathProvider
		{
			public TestPathProvider(string dataPath) => DataPath = dataPath;

			public string DataPath { get; }
		}

		#region Open platform signing

		[Fact]
		public void OpenPlatform_HeadersContainAllSignedFields()
		{
			const string body = "{\"code\":\"ABC\",\"app_id\":1}";
			var headers = BilibiliOpenPlatformSigner.CreateHeaders(body, "key-id", "secret", 1700000000, "nonce").ToDictionary(x => x.Key, x => x.Value);

			headers["x-bili-accesskeyid"].Should().Be("key-id");
			headers["x-bili-content-md5"].Should().Be(Hashing.Md5Hex(body));
			headers["x-bili-signature-method"].Should().Be("HMAC-SHA256");
			headers["x-bili-signature-nonce"].Should().Be("nonce");
			headers["x-bili-signature-version"].Should().Be("1.0");
			headers["x-bili-timestamp"].Should().Be("1700000000");

			var canonical = string.Join("\n", headers.Where(x => x.Key.StartsWith("x-bili-", StringComparison.Ordinal)).OrderBy(x => x.Key, StringComparer.Ordinal)
				.Select(x => x.Key + ":" + x.Value));
			headers["Authorization"].Should().Be(Hashing.HmacSha256Hex(canonical, "secret"));
		}

		#endregion

		#region Packet codec

		[Fact]
		public void Codec_EncodeWritesBigEndianHeader()
		{
			var packet = BilibiliPacketCodec.Encode(BilibiliOperation.Heartbeat, "[object Object]");

			packet.Length.Should().Be(16 + 15);
			packet.Take(16).Should().Equal(0, 0, 0, 31, 0, 16, 0, 1, 0, 0, 0, 2, 0, 0, 0, 1);
		}

		[Fact]
		public void Codec_DecodesHeartbeatReply()
		{
			var packet = BuildPacket(0, BilibiliOperation.HeartbeatReply, new byte[] { 0, 0, 0x30, 0x39 });

			var frames = BilibiliPacketCodec.Decode(packet, out var unsupported);

			unsupported.Should().BeFalse();
			frames.Should().ContainSingle();
			frames[0].Operation.Should().Be(BilibiliOperation.HeartbeatReply);
			frames[0].ReadInt32Body().Should().Be(12345);
		}

		[Fact]
		public void Codec_DecodesZlibBatch()
		{
			var inner = BuildPacket(0, BilibiliOperation.Message, Encoding.UTF8.GetBytes("{\"cmd\":\"A\"}"))
				.Concat(BuildPacket(0, BilibiliOperation.Message, Encoding.UTF8.GetBytes("{\"cmd\":\"B\"}")))
				.ToArray();
			var outer = BuildPacket(2, BilibiliOperation.Message, Zlib(inner));

			var frames = BilibiliPacketCodec.Decode(outer, out _);

			frames.Select(x => x.BodyText).Should().Equal("{\"cmd\":\"A\"}", "{\"cmd\":\"B\"}");
		}

		[Fact]
		public void Codec_FlagsBrotliAsUnsupported()
		{
			var frames = BilibiliPacketCodec.Decode(BuildPacket(3, BilibiliOperation.Message, new byte[] { 1, 2, 3 }), out var unsupported);

			frames.Should().BeEmpty();
			unsupported.Should().BeTrue();
		}

		[Fact]
		public void Codec_IgnoresMalformedPackets()
		{
			var packet = BuildPacket(0, BilibiliOperation.Message, new byte[] { 1, 2, 3 });
			packet[3] = 200; // Length larger than the buffer

			BilibiliPacketCodec.Decode(packet, out _).Should().BeEmpty();
			BilibiliPacketCodec.Decode(new byte[5], out _).Should().BeEmpty();
		}

		private static byte[] BuildPacket(short protocolVersion, BilibiliOperation operation, byte[] body)
		{
			var packet = new byte[16 + body.Length];
			WriteBigEndian(packet, 0, packet.Length, 4);
			WriteBigEndian(packet, 4, 16, 2);
			WriteBigEndian(packet, 6, protocolVersion, 2);
			WriteBigEndian(packet, 8, (int) operation, 4);
			WriteBigEndian(packet, 12, 1, 4);
			Buffer.BlockCopy(body, 0, packet, 16, body.Length);
			return packet;
		}

		private static void WriteBigEndian(byte[] buffer, int offset, int value, int size)
		{
			for (var i = 0; i < size; i++)
			{
				buffer[offset + i] = (byte) (value >> (8 * (size - 1 - i)));
			}
		}

		private static byte[] Zlib(byte[] data)
		{
			using var output = new MemoryStream();
			output.WriteByte(0x78);
			output.WriteByte(0x9C);
			using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
			{
				deflate.Write(data, 0, data.Length);
			}

			// Adler32 checksum is ignored by the decoder
			output.Write(new byte[4], 0, 4);
			return output.ToArray();
		}

		#endregion

		#region Filter

		[Theory]
		[InlineData("加壹二③qq４", "1234")]
		[InlineData("abc", "")]
		[InlineData("１２", "12")]
		public void Filter_ExtractsNormalizedDigits(string input, string expected)
		{
			BilibiliMessageFilter.ExtractDigits(input).Should().Be(expected);
		}

		[Fact]
		public void Filter_ChecksEveryDigitRule()
		{
			var rules = new[] { "#999", "#1234", "someone" };

			BilibiliMessageFilter.IsUserNameBlocked("加壹二③qq４", rules).Should().BeTrue();
			BilibiliMessageFilter.IsUserNameBlocked("someone", rules).Should().BeTrue();
			BilibiliMessageFilter.IsUserNameBlocked("nobody", rules).Should().BeFalse();
		}

		#endregion

		#region Parser

		internal static BilibiliParseContext CreateContext(BilibiliConfig? config = null, string? gameId = null) => new(new BilibiliChannel(null!, "1000", "Anchor", 777), 777,
			string.Empty, config ?? new BilibiliConfig(), false, gameId);

		private static readonly BilibiliMessageParser Parser = new(Serilog.Core.Logger.None);

		[Fact]
		public void Parser_OpenDanmaku()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_DM\",\"data\":{\"uid\":0,\"open_id\":\"o1\",\"union_id\":\"u1\",\"uname\":\"观众\",\"uface\":\"https://face\"," +
			                    "\"msg\":\"你好\",\"msg_id\":\"m1\",\"guard_level\":3,\"is_admin\":1,\"fans_medal_name\":\"牌子\",\"fans_medal_level\":21," +
			                    "\"fans_medal_wearing_status\":true,\"timestamp\":1700000000}}";

			var message = Parser.Parse(json, CreateContext()).Messages.Single();

			message.Type.Should().Be(BilibiliMessageType.Danmaku);
			message.Id.Should().Be("m1");
			message.Message.Should().Be("你好");
			message.BilibiliSender.Id.Should().Be("o1");
			message.BilibiliSender.IsModerator.Should().BeTrue();
			message.BilibiliSender.GuardLevel.Should().Be(BilibiliGuardLevel.Captain);
			message.BilibiliSender.Medal!.Level.Should().Be(21);
			message.BilibiliSender.AvatarUrl.Should().Be("https://face");
			message.Metadata!["bilibili.user.union_id"].Should().Be("u1");
		}

		[Fact]
		public void Parser_OpenMirrorDanmakuIsFlaggedAndFilterable()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_DM_MIRROR\",\"data\":{\"open_id\":\"o1\",\"uname\":\"a\",\"msg\":\"对面的弹幕\"}}";

			var message = Parser.Parse(json, CreateContext()).Messages.Single();

			message.Metadata![BilibiliMessage.MIRROR_METADATA_KEY].Should().Be("1");
			BilibiliMessageFilter.ShouldForward(message, new BilibiliConfig()).Should().BeTrue();
			BilibiliMessageFilter.ShouldForward(message, new BilibiliConfig { ShowMirrorDanmaku = false }).Should().BeFalse();
		}

		[Fact]
		public void Parser_OpenSuperChatDeleteProducesDeletedIds()
		{
			var result = Parser.Parse("{\"cmd\":\"LIVE_OPEN_PLATFORM_SUPER_CHAT_DEL\",\"data\":{\"message_ids\":[11,12]}}", CreateContext());

			result.DeletedMessageIds.Should().Equal("sc_11", "sc_12");
		}

		[Fact]
		public void Parser_OpenPlatformInteractionEnd()
		{
			Parser.Parse("{\"cmd\":\"LIVE_OPEN_PLATFORM_INTERACTION_END\",\"data\":{}}", CreateContext()).OpenPlatformSessionEnded.Should().BeTrue();
		}

		[Fact]
		public void Parser_GarbageDoesNotThrow()
		{
			Parser.Parse("not json", CreateContext()).Messages.Should().BeEmpty();
			Parser.Parse("{\"cmd\":\"LIVE_OPEN_PLATFORM_DM\",\"data\":5}", CreateContext()).Messages.Should().BeEmpty();
		}

		[Fact]
		public void Parser_OpenGiftUsesPaidPrice()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_SEND_GIFT\",\"data\":{\"open_id\":\"o1\",\"uname\":\"a\",\"gift_id\":1,\"gift_name\":\"盲盒\",\"gift_num\":2," +
			                    "\"price\":5000,\"r_price\":1000,\"paid\":true,\"msg_id\":\"m1\"}}";

			Parser.Parse(json, CreateContext()).Messages.Single().Gift!.TotalPrice.Should().Be(2m);
		}

		[Fact]
		public void Parser_OpenGuardPriceIsPerUnit()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_GUARD\",\"data\":{\"user_info\":{\"open_id\":\"o1\",\"uname\":\"a\"},\"guard_level\":3,\"guard_num\":3," +
			                    "\"guard_unit\":\"月\",\"price\":138000}}";

			Parser.Parse(json, CreateContext()).Messages.Single().Guard!.TotalPrice.Should().Be(414m);
		}

		[Fact]
		public void Parser_OpenDanmakuDropsGiftTexts()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_DM\",\"data\":{\"open_id\":\"o1\",\"uname\":\"a\",\"msg\":\"老板大气！点点红包抽礼物\"}}";

			Parser.Parse(json, CreateContext()).Messages.Should().BeEmpty();
		}

		[Fact]
		public void Parser_InteractionEndOnlyForOwnGame()
		{
			const string json = "{\"cmd\":\"LIVE_OPEN_PLATFORM_INTERACTION_END\",\"data\":{\"game_id\":\"old\"}}";

			Parser.Parse(json, CreateContext(gameId: "current")).OpenPlatformSessionEnded.Should().BeFalse();
			Parser.Parse(json, CreateContext(gameId: "old")).OpenPlatformSessionEnded.Should().BeTrue();
		}

		#endregion
	}
}
