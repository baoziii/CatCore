using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CatCore;
using CatCore.Logging;
using CatCore.Models.Bilibili;
using CatCore.Services;
using CatCore.Services.Bilibili.Interfaces;

namespace CatCoreConsole
{
	/// <summary>
	/// Standalone console for CatCore's Bilibili connection: shows the received messages, status changes and errors.
	/// Settings (identity code, filters, ...) are edited in the CatCore web portal, which is shared with the game mods.
	/// </summary>
	internal static class Program
	{
		private const string PORTAL_URL = "http://localhost:8338/#bilibili";

		private static readonly object ConsoleLock = new();

		private static int Main()
		{
			Console.OutputEncoding = Encoding.UTF8;
			Console.Title = "CatCore 弹幕控制台";
			AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(ConsoleColor.Red, "程序出错：" + e.ExceptionObject);

			try
			{
				Run();
				return 0;
			}
			catch (Exception e)
			{
				Write(ConsoleColor.Red, "启动失败：" + e);
				Console.WriteLine("按任意键退出…");
				Console.ReadKey(true);
				return 1;
			}
		}

		private static void Run()
		{
			var version = typeof(CatCoreInstance).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
			Write(ConsoleColor.White, $"CatCore 弹幕控制台（CatCore {version}）");
			Write(ConsoleColor.Gray, $"设置页：{PORTAL_URL}（填写身份码、选择显示哪些消息）");
			Write(ConsoleColor.Gray, "按 P 打开设置页，按 Q 或 Ctrl+C 退出。");
			Console.WriteLine();

			// This build only covers Bilibili, so the portal leaves out the Twitch section
			KittenApiService.HideTwitchInPortal = true;
			var instance = CatCoreInstance.Create(OnLog);
			var service = instance.RunBilibiliServices();
			var chat = service.GetChatService();

			chat.OnStatusChanged += () => WriteStatus(chat);
			service.OnJoinChannel += (_, channel) => Write(ConsoleColor.Green, $"已进入直播间 {channel.Id}（{channel.Name}）");
			service.OnLeaveChannel += (_, channel) => Write(ConsoleColor.DarkGray, $"已离开直播间 {channel.Id}");
			service.OnMessageDeleted += (_, _, id) => Write(ConsoleColor.DarkGray, $"消息已撤回：{id}");
			service.OnTextMessageReceived += (_, message) => WriteMessage(message);

			// Disabled is also the initial state, so turning it off in the settings raises no change event at startup
			_ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ =>
			{
				if (chat.Status == BilibiliConnectionStatus.Disabled)
				{
					WriteStatus(chat);
				}
			});

			using var quit = new ManualResetEventSlim();
			Console.CancelKeyPress += (_, e) =>
			{
				e.Cancel = true;
				quit.Set();
			};

			_ = Task.Run(() =>
			{
				while (!quit.IsSet && !Console.IsInputRedirected)
				{
					var key = Console.ReadKey(true).Key;
					if (key == ConsoleKey.P)
					{
						instance.LaunchWebPortal();
					}
					else if (key == ConsoleKey.Q)
					{
						quit.Set();
					}
				}
			});

			quit.Wait();
			Write(ConsoleColor.Gray, "正在断开…");
			instance.StopBilibiliServices();

			// Gives the open platform session time to end cleanly, otherwise the room stays occupied until it times out
			Thread.Sleep(1500);
		}

		private static void OnLog(CustomLogLevel level, string context, string message)
		{
			// Twitch isn't used here (CatCore still creates its services), so its log lines are left out too
			if (level < CustomLogLevel.Warning || context.IndexOf("Twitch", StringComparison.OrdinalIgnoreCase) >= 0 ||
			    message.IndexOf("Twitch", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return;
			}

			var source = context.Split('.').Last();
			Write(level >= CustomLogLevel.Error ? ConsoleColor.Red : ConsoleColor.Yellow, $"{(level >= CustomLogLevel.Error ? "错误" : "警告")} [{source}] {message.Trim()}");
		}

		private static void WriteStatus(IBilibiliChatService chat)
		{
			var detail = string.IsNullOrEmpty(chat.StatusDetail) ? string.Empty : "：" + chat.StatusDetail;
			switch (chat.Status)
			{
				case BilibiliConnectionStatus.Disabled:
					Write(ConsoleColor.DarkGray, "哔哩哔哩未启用。请在设置页打开「启用哔哩哔哩」并填写身份码。" + detail);
					break;
				case BilibiliConnectionStatus.Connecting:
					Write(ConsoleColor.Gray, "正在连接…" + detail);
					break;
				case BilibiliConnectionStatus.Connected:
					Write(ConsoleColor.Green, $"已连接直播间 {chat.Channel?.Id}" + detail);
					break;
				case BilibiliConnectionStatus.Retrying:
					Write(ConsoleColor.Yellow, "连接断开，正在重试" + detail);
					break;
				case BilibiliConnectionStatus.ConfigurationError:
					Write(ConsoleColor.Red, "配置有问题" + detail + "。请在设置页检查后保存。");
					break;
			}
		}

		private static void WriteMessage(BilibiliMessage message)
		{
			var builder = new StringBuilder();
			builder.Append(message.Type switch
			{
				BilibiliMessageType.Danmaku => "[弹幕]",
				BilibiliMessageType.Sticker => "[表情]",
				BilibiliMessageType.SuperChat => "[醒目留言]",
				BilibiliMessageType.Gift => "[礼物]",
				BilibiliMessageType.GuardPurchase => "[上舰]",
				BilibiliMessageType.Enter or BilibiliMessageType.GuardEnter => "[进场]",
				BilibiliMessageType.Like => "[点赞]",
				BilibiliMessageType.Local => "[本地]",
				_ => "[系统]"
			});
			builder.Append(' ').Append(message.BilibiliSender.DisplayName).Append('：').Append(message.Message);

			var color = message.Type switch
			{
				BilibiliMessageType.SuperChat => ConsoleColor.Cyan,
				BilibiliMessageType.Gift when message.Gift is { IsPaid: true } => ConsoleColor.Yellow,
				BilibiliMessageType.GuardPurchase => ConsoleColor.Magenta,
				BilibiliMessageType.Danmaku or BilibiliMessageType.Sticker => ConsoleColor.White,
				_ => ConsoleColor.Gray
			};
			Write(color, builder.ToString());
		}

		private static void Write(ConsoleColor color, string text)
		{
			lock (ConsoleLock)
			{
				Console.ForegroundColor = ConsoleColor.DarkGray;
				Console.Write($"{DateTime.Now:HH:mm:ss} ");
				Console.ForegroundColor = color;
				Console.WriteLine(text);
				Console.ResetColor();
			}
		}
	}
}
