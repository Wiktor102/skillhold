using System.Net.Http.Json;
using System.Text.Json;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

public sealed class ServerStartupIsolationTests {
	[Fact]
	public async Task SimultaneousHostsBindIndependentConfigurationBeforeStartup() {
		await using var first = new ServerTestFactory();
		await using var second = new ServerTestFactory();
		using var firstClient = first.CreateClient();
		using var secondClient = second.CreateClient();
		var sessions = await Task.WhenAll(
			ServerEnrollment.SetupOwnerAsync(firstClient, "synthetic-bootstrap-secret-value-32-bytes", "synthetic-first-owner-password"),
			ServerEnrollment.SetupOwnerAsync(secondClient, "synthetic-bootstrap-secret-value-32-bytes", "synthetic-second-owner-password"));
		Assert.All(sessions, session => Assert.True(session.IsAuthenticated));
		using var failedLogin = await secondClient.PostAsJsonAsync("/api/auth/login", new LoginRequest("synthetic-first-owner-password"));
		Assert.Equal(System.Net.HttpStatusCode.Unauthorized, failedLogin.StatusCode);
	}
}