using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CatCore.Models.Bilibili;
using CatCore.Models.Config;
using CatCore.Services.Bilibili;
using CatCore.Services.Bilibili.Interfaces;
using Serilog;
using Serilog.Core;
using Serilog.Events;

#nullable enable

namespace CatCoreTester
{
	/// <summary>
	/// Feeds recorded command payloads (one JSON object per line) through the real parser and filter:
	/// <c>CatCoreTester bilibili-replay recording.jsonl [--anchor-uid 123] [--room 456] [--show 5]</c>.
	/// Lets parser changes be checked against real traffic without connecting anywhere.
	/// </summary>
	internal static class BilibiliReplay
	{
		public static void Run(string[] args)
		{
			Console.OutputEncoding = Encoding.UTF8;
			if (args.Length == 0 || !File.Exists(args[0]))
			{
				Console.WriteLine("Usage: CatCoreTester bilibili-replay <recording.jsonl> [--anchor-uid N] [--room N] [--show N]");
				return;
			}

			var anchorUid = long.TryParse(ReadOption(args, "--anchor-uid"), out var a) ? a : 0;
			var roomId = ReadOption(args, "--room") ?? "0";
			var show = int.TryParse(ReadOption(args, "--show"), out var s) ? s : 3;

			var warnings = new WarningSink();
			var logger = new LoggerConfiguration().MinimumLevel.Warning().WriteTo.Sink(warnings).CreateLogger();
			var parser = new BilibiliMessageParser(logger);
			var config = new BilibiliConfig { ShowEnter = true, ShowShare = true, ShowRoomEvents = true, ShowUserBlocked = true, CombineGifts = false };
			var context = new BilibiliParseContext(new BilibiliChannel(null!, roomId, "Anchor", anchorUid), anchorUid, string.Empty, config, false);

			var perCommand = new SortedDictionary<string, (int Lines, int Messages)>(StringComparer.Ordinal);
			var shown = new Dictionary<BilibiliMessageType, int>();
			var lines = 0;
			foreach (var line in File.ReadLines(args[0]))
			{
				if (string.IsNullOrWhiteSpace(line))
				{
					continue;
				}

				lines++;
				string command;
				try
				{
					using var doc = JsonDocument.Parse(line);
					command = doc.RootElement.TryGetProperty("cmd", out var cmd) ? cmd.GetString()?.Split(':')[0] ?? "?" : "?";
				}
				catch (JsonException)
				{
					command = "<invalid json>";
				}

				var result = parser.Parse(line, context);
				perCommand.TryGetValue(command, out var counts);
				perCommand[command] = (counts.Lines + 1, counts.Messages + result.Messages.Count);

				foreach (var message in result.Messages)
				{
					shown.TryGetValue(message.Type, out var count);
					if (count >= show)
					{
						continue;
					}

					shown[message.Type] = count + 1;
					var forwarded = BilibiliMessageFilter.ShouldForward(message, config) ? string.Empty : " (filtered)";
					var metadata = message.Metadata == null
						? string.Empty
						: string.Join(" ", message.Metadata.Where(x => x.Key is "bilibili.gift.receiver" or "bilibili.mirror" or "bilibili.reply.name").Select(x => $"{x.Key}={x.Value}"));
					Console.WriteLine($"[{message.Type}{forwarded}] {message.BilibiliSender.DisplayName} (id {message.BilibiliSender.Id}, color {message.BilibiliSender.Color}" +
					                  $"{(message.BilibiliSender.AvatarUrl.Length > 0 ? ", avatar" : string.Empty)}): {message.Message}" +
					                  (message.Gift != null ? $" | ¥{message.Gift.TotalPrice} paid={message.Gift.IsPaid} icon={message.Gift.IconUrl.Length > 0}" : string.Empty) +
					                  (metadata.Length > 0 ? " | " + metadata : string.Empty));
				}
			}

			Console.WriteLine();
			Console.WriteLine($"{lines} lines, {warnings.Count} parser warnings");
			foreach (var entry in perCommand)
			{
				Console.WriteLine($"  {entry.Key,-36} {entry.Value.Lines,6} lines -> {entry.Value.Messages,6} messages");
			}
		}

		private static string? ReadOption(string[] args, string name)
		{
			var index = Array.IndexOf(args, name);
			return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
		}

		private sealed class WarningSink : ILogEventSink
		{
			public int Count { get; private set; }

			public void Emit(LogEvent logEvent)
			{
				Count++;
				Console.WriteLine($"WARNING: {logEvent.RenderMessage()} {logEvent.Exception?.GetType().Name}: {logEvent.Exception?.Message}");
			}
		}
	}
}
