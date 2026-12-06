using System;
using CatCore;
using CatCore.Services.Interfaces;
using CatCore.Services.Twitch;
using FluentAssertions;
using Serilog;
using Xunit;

namespace CatCoreTests
{
	/// <summary>
	/// Tests for the authorization scope handling of the Twitch auth service.
	/// </summary>
	public class TwitchAuthServiceScopeTests
	{
		private static TwitchAuthService CreateAuthService()
		{
			var logger = new LoggerConfiguration().CreateLogger();
			return new TwitchAuthService(logger, new TestKittenPathProvider(), new TestConstants(), new Version(2, 0, 0));
		}

		[Fact]
		public void AuthorizationUrlLeavesOutTheOptionalEventSubScopes()
		{
			var authService = CreateAuthService();

			var url = authService.AuthorizationUrl("https://localhost/callback");

			url.Should().Contain("scope=");
			foreach (var scope in new[]
			         {
				         "channel:read:hype_train", "channel:read:goals", "channel:read:charity", "channel:read:vips", "moderation:read", "moderator:manage:automod",
				         "moderator:read:blocked_terms", "moderator:read:moderators", "moderator:read:shield_mode", "moderator:read:shoutouts",
				         "moderator:read:suspicious_users", "moderator:read:unban_requests", "moderator:read:vips", "moderator:read:warnings", "user:read:whispers"
			         })
			{
				url.Should().NotContain(scope);
			}
		}

		[Fact]
		public void AuthorizationUrlStillRequestsTheRequiredScopes()
		{
			var authService = CreateAuthService();

			var url = authService.AuthorizationUrl("https://localhost/callback");

			url.Should().Contain("chat:read");
			url.Should().Contain("chat:edit");
			url.Should().Contain("bits:read");
			url.Should().Contain("channel:read:subscriptions");
			url.Should().Contain("channel:moderate");
		}

		private sealed class TestKittenPathProvider : IKittenPathProvider
		{
			public string DataPath => System.IO.Path.GetTempPath();
		}

		private sealed class TestConstants : ConstantsBase
		{
			internal override string TwitchClientId => "test-client-id";

			internal override string CatCoreAuthServerUri => "https://localhost/auth";
		}
	}
}
