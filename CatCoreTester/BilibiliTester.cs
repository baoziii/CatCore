using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CatCore;
using CatCore.Models.Bilibili;
using CatCore.Services.Bilibili.Interfaces;
using DryIoc;

#nullable enable

namespace CatCoreTester
{
	/// <summary>
	/// Console harness for the Bilibili service: <c>CatCoreTester bilibili [--set Key=Value]... [--seconds 60] [--portal]</c>.
	/// <c>--set</c> changes a Bilibili config value (e.g. <c>--set Enabled=true</c>) through CatCore's own web API, so that path is exercised too.
	/// Prints every message and sends typed lines as danmaku.
	/// </summary>
	internal static class BilibiliTester
	{
		private const string API_BASE = "http://localhost:8338/api/bilibili/";

		private static readonly ConcurrentDictionary<BilibiliMessageType, int> Counts = new();

		public static async Task Run(string[] args)
		{
			Console.OutputEncoding = Encoding.UTF8;
			Console.InputEncoding = Encoding.UTF8;

			var settings = ReadOptions(args, "--set");
			var seconds = int.TryParse(ReadOption(args, "--seconds"), out var s) ? s : 0;
			var openPortal = args.Contains("--portal");

			EnsureBrowserDoesNotPopUp();

			var instance = CatCoreInstance.Create((level, context, message) => Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss}|{level}|{context}|{message}"));
			if (openPortal)
			{
				instance.LaunchWebPortal();
			}

#if DEBUG
			// Resolving here surfaces construction errors that the background startup task would swallow
			try
			{
				_ = instance.Resolver!.Resolve<CatCore.Services.Interfaces.IKittenApiService>();
			}
			catch (Exception e)
			{
				Log("Internal API failed to start: " + e);
				return;
			}
#endif

			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
			await Configure(http, settings).ConfigureAwait(false);

			var service = instance.RunBilibiliServices();
			var chat = service.GetChatService();
			chat.OnStatusChanged += () => Log($"STATUS {chat.Status} {chat.StatusDetail} room={chat.Channel?.Id} anchor={chat.Channel?.Name} user={chat.LoggedInUserName ?? "-"}");
			service.OnJoinChannel += (_, channel) => Log($"JOIN {channel.Id} ({channel.Name})");
			service.OnLeaveChannel += (_, channel) => Log($"LEAVE {channel.Id}");
			service.OnRoomStateUpdated += (_, channel) => Log($"ROOMSTATE {channel.Id} ({channel.Name})");
			service.OnMessageDeleted += (_, _, id) => Log($"DELETED {id}");
			service.OnTextMessageReceived += (_, message) =>
			{
				Counts.AddOrUpdate(message.Type, 1, (_, c) => c + 1);
				Log(Describe(message));
			};

			Log("Type a line to send it as danmaku, /status for the state, /quit to exit." + (seconds > 0 ? $" Exiting after {seconds}s." : string.Empty));

			using var quit = new CancellationTokenSource();
			if (seconds > 0)
			{
				quit.CancelAfter(TimeSpan.FromSeconds(seconds));
			}

			_ = Task.Run(() => ReadInput(service, chat, quit));

			try
			{
				await Task.Delay(-1, quit.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				// Done
			}

			Log("Summary: " + (Counts.IsEmpty ? "no messages" : string.Join(", ", Counts.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"))));
			Log($"Final status: {chat.Status} {chat.StatusDetail}");
			instance.StopBilibiliServices();
			await Task.Delay(1000).ConfigureAwait(false);
		}

		private static void ReadInput(IBilibiliService service, IBilibiliChatService chat, CancellationTokenSource quit)
		{
			string? line;
			while (!quit.IsCancellationRequested && (line = Console.ReadLine()) != null)
			{
				line = line.Trim();
				switch (line)
				{
					case "":
						continue;
					case "/quit":
						quit.Cancel();
						return;
					case "/status":
						Log($"STATUS {chat.Status} {chat.StatusDetail} room={chat.Channel?.Id} user={chat.LoggedInUserName ?? "-"}");
						continue;
					default:
						if (service.DefaultChannel is { } channel)
						{
							channel.SendMessage(line);
							Log($"SEND queued: {line}");
						}
						else
						{
							Log("SEND skipped: not connected");
						}

						continue;
				}
			}
		}

		private static string Describe(BilibiliMessage message)
		{
			var sender = message.BilibiliSender;
			var builder = new StringBuilder();
			builder.Append('[').Append(message.Type).Append("] ");
			builder.Append(sender.DisplayName).Append(" (uid ").Append(sender.Id);
			if (sender.IsNameMasked)
			{
				builder.Append(", masked");
			}

			if (sender.GuardLevel != BilibiliGuardLevel.None)
			{
				builder.Append(", ").Append(sender.GuardLevel);
			}

			if (sender.Medal != null)
			{
				builder.Append(", medal ").Append(sender.Medal.Name).Append(' ').Append(sender.Medal.Level);
			}

			builder.Append("): ").Append(message.Message);

			if (message.Gift != null)
			{
				builder.Append($" | gift {message.Gift.GiftName} x{message.Gift.Count} ¥{message.Gift.TotalPrice} paid={message.Gift.IsPaid}");
			}

			if (message.SuperChat != null)
			{
				builder.Append($" | SC ¥{message.SuperChat.Price} {message.SuperChat.DurationSeconds}s id={message.SuperChat.SuperChatId}");
			}

			if (message.Guard != null)
			{
				builder.Append($" | guard {message.Guard.Level} x{message.Guard.Count}{message.Guard.Unit} ¥{message.Guard.TotalPrice}");
			}

			if (message.Emotes.Count > 0)
			{
				builder.Append(" | emotes ").Append(string.Join(",", message.Emotes.Select(e => $"{e.Name}@{e.StartIndex}-{e.EndIndex}")));
			}

			return builder.ToString();
		}

		private static async Task Configure(HttpClient http, IReadOnlyList<string> settings)
		{
			// The internal API comes up in the background, wait for it
			JsonNode? state = null;
			for (var attempt = 0; attempt < 50 && state == null; attempt++)
			{
				try
				{
					state = JsonNode.Parse(await http.GetStringAsync(API_BASE + "state").ConfigureAwait(false));
				}
				catch (HttpRequestException)
				{
					await Task.Delay(200).ConfigureAwait(false);
				}
			}

			if (state == null)
			{
				throw new InvalidOperationException("CatCore internal API did not come up on port 8338");
			}

			var config = state["Config"]!.AsObject();
			if (settings.Count == 0)
			{
				Log($"Using saved config: enabled={config["Enabled"]}");
				return;
			}

			foreach (var setting in settings)
			{
				var separator = setting.IndexOf('=');
				if (separator <= 0)
				{
					throw new ArgumentException($"Expected --set Key=Value, got \"{setting}\"");
				}

				var value = setting.Substring(separator + 1);
				config[setting.Substring(0, separator)] = bool.TryParse(value, out var flag) ? JsonValue.Create(flag)
					: long.TryParse(value, out var number) ? JsonValue.Create(number)
					: JsonValue.Create(value);
			}

			var body = new JsonObject { ["Config"] = config.DeepClone() };
			using var response = await http.PostAsync(API_BASE + "state", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")).ConfigureAwait(false);
			Log($"Config saved via API: HTTP {(int) response.StatusCode}, {string.Join(", ", settings.Select(x => x.Substring(0, x.IndexOf('='))))}");
		}

		private static void EnsureBrowserDoesNotPopUp()
		{
			// CatCore opens the portal in a browser on first start by default, which is annoying for a console harness
			var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ".datcore");
			var settingsFile = Path.Combine(directory, "CatCoreSettings.json");
			if (!File.Exists(settingsFile))
			{
				Directory.CreateDirectory(directory);
				File.WriteAllText(settingsFile, "{\"GlobalConfig\":{\"LaunchInternalApiOnStartup\":true,\"LaunchWebPortalOnStartup\":false}}");
			}
		}

		private static string? ReadOption(string[] args, string name)
		{
			var index = Array.IndexOf(args, name);
			return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
		}

		private static List<string> ReadOptions(string[] args, string name)
		{
			var values = new List<string>();
			for (var i = 0; i + 1 < args.Length; i++)
			{
				if (args[i] == name)
				{
					values.Add(args[++i]);
				}
			}

			return values;
		}

		private static void Log(string message) => Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {message}");
	}
}
