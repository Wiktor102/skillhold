using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using SkillSync.Contracts.Transport;

namespace SkillSync.Server;

public partial class Program
{
    private static readonly Action<ILogger, string, Exception?> LogServerStarting =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(1, "ServerStarting"),
            "{ServerName} starting. Bootstrap endpoint is available at /api/bootstrap.");

    public static async Task Main(string[] args)
    {
        if (args.Any(static argument => string.Equals(argument, "--version", StringComparison.Ordinal)))
        {
            Console.WriteLine(ServerVersion.DisplayName);
            return;
        }

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddOpenApi("v1");

        var app = builder.Build();

        app.MapOpenApi();
        app.MapGet("/api/bootstrap", static () =>
                TypedResults.Ok(BootstrapResponseFactory.Create()))
            .WithName("GetBootstrap")
            .WithSummary("Returns the server version and supported protocol range.")
            .Produces<BootstrapResponse>(StatusCodes.Status200OK);

        LogServerStarting(app.Logger, ServerVersion.DisplayName, null);

        await app.RunAsync();
    }
}

public static class ServerVersion
{
    public const string Value = "0.1.0";
    public const string DisplayName = $"SkillSync Server {Value}";
}

public static class BootstrapResponseFactory
{
    private static readonly string[] Capabilities = ["bootstrap", "openapi"];

    public const int ProtocolMinimum = 1;
    public const int ProtocolMaximum = 1;
    public const int ProtocolPreferred = 1;

    public static BootstrapResponse Create() => new(
        ServerVersion.Value,
        new ProtocolRange(ProtocolMinimum, ProtocolMaximum, ProtocolPreferred),
        Capabilities);
}
