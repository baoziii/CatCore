using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace CatCore.Services.Bilibili.Protocol
{
	/// <summary>
	/// Operation codes of the Bilibili live danmaku websocket protocol.
	/// The open platform endpoint uses the same framing as Bilibili's other danmaku websockets.
	/// </summary>
	internal enum BilibiliOperation
	{
		Heartbeat = 2,
		HeartbeatReply = 3,
		Message = 5,
		Auth = 7,
		AuthReply = 8
	}

	internal readonly struct BilibiliFrame
	{
		public BilibiliOperation Operation { get; }
		public byte[] Body { get; }

		public BilibiliFrame(BilibiliOperation operation, byte[] body)
		{
			Operation = operation;
			Body = body;
		}

		public string BodyText => Encoding.UTF8.GetString(Body);

		/// <summary>
		/// Heartbeat replies carry the room "popularity" as a big-endian int32 body.
		/// </summary>
		public int ReadInt32Body() => Body.Length >= 4 ? BilibiliPacketCodec.ReadInt32(Body, 0) : 0;
	}

	/// <summary>
	/// Encoder/decoder for the 16 byte header framing:
	/// <c>[packetLength:int32][headerLength:int16][protocolVersion:int16][operation:int32][sequence:int32][body]</c>, all big-endian.
	/// </summary>
	/// <remarks>Has no dependencies on the rest of CatCore on purpose, so it can be reused or tested standalone.</remarks>
	internal static class BilibiliPacketCodec
	{
		public const int HEADER_LENGTH = 16;

		// Protocol versions: 0 = raw json, 1 = raw int32 (heartbeat reply / auth), 2 = zlib compressed batch, 3 = brotli compressed batch
		private const short PROTOCOL_RAW_JSON = 0;
		private const short PROTOCOL_RAW_INT = 1;
		private const short PROTOCOL_ZLIB = 2;
		private const short PROTOCOL_BROTLI = 3;

		// Guard against malformed or hostile packets
		private const int MAX_PACKET_LENGTH = 16 * 1024 * 1024;
		private const int MAX_NESTING_DEPTH = 2;

		public static byte[] Encode(BilibiliOperation operation, string body) => Encode(operation, Encoding.UTF8.GetBytes(body));

		public static byte[] Encode(BilibiliOperation operation, byte[] body)
		{
			var packet = new byte[HEADER_LENGTH + body.Length];
			WriteInt32(packet, 0, packet.Length);
			WriteInt16(packet, 4, HEADER_LENGTH);
			WriteInt16(packet, 6, PROTOCOL_RAW_INT);
			WriteInt32(packet, 8, (int) operation);
			WriteInt32(packet, 12, 1);
			Buffer.BlockCopy(body, 0, packet, HEADER_LENGTH, body.Length);
			return packet;
		}

		/// <summary>
		/// Decodes a websocket binary message into its (possibly batched and compressed) frames.
		/// </summary>
		/// <param name="data">The raw websocket payload</param>
		/// <param name="unsupportedCompressionEncountered">Set when a brotli batch was skipped, which happens when the server ignored the requested protocol version.</param>
		public static List<BilibiliFrame> Decode(byte[] data, out bool unsupportedCompressionEncountered)
		{
			var frames = new List<BilibiliFrame>();
			unsupportedCompressionEncountered = false;
			DecodeInto(data, 0, data.Length, frames, 0, ref unsupportedCompressionEncountered);
			return frames;
		}

		private static void DecodeInto(byte[] data, int offset, int count, List<BilibiliFrame> frames, int depth, ref bool unsupportedCompression)
		{
			var end = offset + count;
			while (end - offset >= HEADER_LENGTH)
			{
				var packetLength = ReadInt32(data, offset);
				var headerLength = ReadInt16(data, offset + 4);
				var protocolVersion = ReadInt16(data, offset + 6);
				var operation = (BilibiliOperation) ReadInt32(data, offset + 8);

				if (packetLength < HEADER_LENGTH || packetLength > MAX_PACKET_LENGTH || packetLength > end - offset || headerLength < HEADER_LENGTH || headerLength > packetLength)
				{
					// Malformed packet, stop parsing this buffer instead of risking reading garbage
					return;
				}

				var bodyOffset = offset + headerLength;
				var bodyLength = packetLength - headerLength;

				switch (protocolVersion)
				{
					case PROTOCOL_ZLIB when operation == BilibiliOperation.Message && depth < MAX_NESTING_DEPTH:
						var inflated = InflateZlib(data, bodyOffset, bodyLength);
						if (inflated != null)
						{
							DecodeInto(inflated, 0, inflated.Length, frames, depth + 1, ref unsupportedCompression);
						}

						break;
					case PROTOCOL_BROTLI when operation == BilibiliOperation.Message:
						// netstandard2.0 has no brotli decoder. We always request protocol version 2, so this should not happen.
						unsupportedCompression = true;
						break;
					default:
						var body = new byte[bodyLength];
						Buffer.BlockCopy(data, bodyOffset, body, 0, bodyLength);
						frames.Add(new BilibiliFrame(operation, body));
						break;
				}

				offset += packetLength;
			}
		}

		private static byte[]? InflateZlib(byte[] data, int offset, int count)
		{
			// zlib stream = 2 byte header + raw deflate data + 4 byte adler32 checksum. DeflateStream only understands the raw deflate part.
			if (count <= 2)
			{
				return null;
			}

			try
			{
				using var input = new MemoryStream(data, offset + 2, count - 2, false);
				using var deflate = new DeflateStream(input, CompressionMode.Decompress);
				using var output = new MemoryStream(count * 4);
				var buffer = new byte[8192];
				int read;
				while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
				{
					if (output.Length + read > MAX_PACKET_LENGTH)
					{
						return null;
					}

					output.Write(buffer, 0, read);
				}

				return output.ToArray();
			}
			catch (InvalidDataException)
			{
				return null;
			}
		}

		internal static int ReadInt32(byte[] buffer, int offset) => (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];

		private static short ReadInt16(byte[] buffer, int offset) => (short) ((buffer[offset] << 8) | buffer[offset + 1]);

		private static void WriteInt32(byte[] buffer, int offset, int value)
		{
			buffer[offset] = (byte) (value >> 24);
			buffer[offset + 1] = (byte) (value >> 16);
			buffer[offset + 2] = (byte) (value >> 8);
			buffer[offset + 3] = (byte) value;
		}

		private static void WriteInt16(byte[] buffer, int offset, int value)
		{
			buffer[offset] = (byte) (value >> 8);
			buffer[offset + 1] = (byte) value;
		}
	}
}
