using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Server;
using Skillhold.Server.Devices;

namespace Skillhold.Runtime.Tests;

public sealed class HubRouteValidationTests
{
    [Theory]
    [InlineData("/hubs/dashboard")]
    [InlineData("/HUBS/DASHBOARD")]
    [InlineData("/hubs/dashboard/")]
    [InlineData("/Hubs/Dashboard///")]
    public void ServerSettingsRejectReservedOwnerRoute(string path)
    {
        var builder = WebApplication.CreateBuilder();
        var settings = new AuthorityServerSettings { HubPath = path };

        var error = Assert.Throws<InvalidOperationException>(() => settings.Validate(builder.Environment));

        Assert.Contains("Authority:HubPath", error.Message);
        Assert.Contains("reserved for owner sessions", error.Message);
    }

    [Theory]
    [InlineData("/hubs/dashboard")]
    [InlineData("/HUBS/DASHBOARD")]
    [InlineData("/hubs/dashboard/")]
    [InlineData("/Hubs/Dashboard///")]
    public void ServiceRegistrationRejectsReservedOwnerRoute(string path)
    {
        var services = new ServiceCollection();

        var error = Assert.Throws<ArgumentException>(() =>
            services.AddDeviceAuthority("Data Source=:memory:", options => options.HubPath = path));

        Assert.Equal("hubPath", error.ParamName);
        Assert.Contains("reserved for owner sessions", error.Message);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("/hubs/dashboard")]
    [InlineData("/HUBS/DASHBOARD")]
    [InlineData("/hubs/dashboard/")]
    [InlineData("/Hubs/Dashboard///")]
    public async Task ExplicitRouteOverrideRejectsCollisionBeforeRegisteringEndpoints(string path)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDeviceAuthority("Data Source=:memory:");
        await using var app = builder.Build();

        var error = Assert.Throws<ArgumentException>(() => app.MapDeviceAuthorityEndpoints(
            new DeviceAuthorityRouteOptions { HubPath = path }));

        Assert.Equal("hubPath", error.ParamName);
        Assert.Contains("reserved for owner sessions", error.Message);
        Assert.Empty(((IEndpointRouteBuilder)app).DataSources);
    }

    [Theory]
    [InlineData("/hubs/device-events", false)]
    [InlineData("/hubs/custom-device-events", true)]
    public async Task DistinctDeviceRoutesKeepBothNegotiateEndpointsUnambiguous(string path, bool explicitOverride)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDeviceAuthority("Data Source=:memory:", options =>
            options.HubPath = explicitOverride ? "/hubs/device-events" : path);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("Owner", policy => policy.RequireAssertion(_ => true)));
        await using var app = builder.Build();
        app.MapDeviceAuthorityEndpoints(explicitOverride
            ? new DeviceAuthorityRouteOptions { HubPath = path }
            : null);
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var device = await client.PostAsync($"{path}/negotiate?negotiateVersion=1", null);
        using var owner = await client.PostAsync("/hubs/dashboard/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.Unauthorized, device.StatusCode);
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
    }
}
