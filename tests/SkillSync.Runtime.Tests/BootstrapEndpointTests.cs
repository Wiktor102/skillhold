using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using SkillSync.Contracts.Transport;
using SkillSync.Server;

namespace SkillSync.Runtime.Tests;

public sealed class BootstrapEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient client;

    public BootstrapEndpointTests(WebApplicationFactory<Program> factory)
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task BootstrapReportsServerVersionAndProtocol()
    {
        using var response = await client.GetAsync("/api/bootstrap");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var bootstrap = await response.Content.ReadFromJsonAsync<BootstrapResponse>();

        Assert.NotNull(bootstrap);
        Assert.Equal(ServerVersion.Value, bootstrap.ServerVersion);
        Assert.Equal(BootstrapResponseFactory.ProtocolMinimum, bootstrap.Protocol.Minimum);
        Assert.Equal(BootstrapResponseFactory.ProtocolMaximum, bootstrap.Protocol.Maximum);
        Assert.Equal(BootstrapResponseFactory.ProtocolPreferred, bootstrap.Protocol.Preferred);
        Assert.Contains("bootstrap", bootstrap.Capabilities);
    }
}
