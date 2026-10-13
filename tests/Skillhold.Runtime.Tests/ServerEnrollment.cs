using System.Net.Http.Headers;
using System.Net.Http.Json;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

internal static class ServerEnrollment {
	public static async Task<SessionResponse> SetupOwnerAsync(HttpClient client, string bootstrapSecret, string password) {
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/setup") {
			Content = JsonContent.Create(new SetupRequest(bootstrapSecret, password)),
		};
		request.Headers.Add("X-Skillhold-Bootstrap", bootstrapSecret);
		using var response = await client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
	}

	public static async Task<ClaimPairingResponse> EnrollAsync(HttpClient owner, HttpClient device, string csrfToken, string name) {
		using var begin = await owner.PostAsJsonAsync("/api/pairings",
			new BeginPairingRequest(name, "fixture-linux", "0.4.0-test",
				new ProtocolRange(1, 1, 1), ["shared-library-sync-v1"]));
		begin.EnsureSuccessStatusCode();
		var pairing = (await begin.Content.ReadFromJsonAsync<BeginPairingResponse>())!;
		using var approve = new HttpRequestMessage(HttpMethod.Post, $"/api/pairings/{pairing.PairingId:D}/approve");
		approve.Headers.Add("X-CSRF-Token", csrfToken);
		using var approved = await owner.SendAsync(approve);
		approved.EnsureSuccessStatusCode();
		using var claim = new HttpRequestMessage(HttpMethod.Post, $"/api/pairings/{pairing.PairingId:D}/claim");
		claim.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.PendingSecret);
		claim.Headers.Add("X-Skillhold-Protocol", "1");
		using var claimed = await device.SendAsync(claim);
		claimed.EnsureSuccessStatusCode();
		return (await claimed.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
	}
}