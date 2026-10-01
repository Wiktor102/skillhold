using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.Server.Devices;

namespace Skillhold.Server.Settings;

public static class StreamSettingsEndpoints
{
    public static IEndpointRouteBuilder MapStreamSettings(this IEndpointRouteBuilder endpoints, string ownerPolicy)
    {
        var group = endpoints.MapGroup("/api/settings/streams").RequireAuthorization(ownerPolicy);
        group.MapGet("", static async (StreamSettingsRepository repository, CancellationToken cancellationToken) =>
                TypedResults.Ok(await repository.GetAsync(cancellationToken)))
            .WithName("GetStreamSettings")
            .Produces<StreamSettingsResponse>();
        group.MapPut("", UpdateAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("UpdateStreamSettings")
            .Accepts<UpdateStreamSettingsRequest>("application/json")
            .Produces<StreamSettingsResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status409Conflict);
        return endpoints;
    }

    private static async Task<IResult> UpdateAsync(
        UpdateStreamSettingsRequest request,
        StreamSettingsRepository repository,
        CancellationToken cancellationToken)
    {
        if (!IsValid(request))
        {
            return Results.BadRequest(new { error = "invalid_stream_settings" });
        }

        var updated = await repository.UpdateAsync(request, cancellationToken);
        return updated is null
            ? Results.Conflict(new { error = "stream_settings_changed" })
            : Results.Ok(updated);
    }

    private static bool IsValid(UpdateStreamSettingsRequest? request)
    {
        if (request is null || request.ExpectedRevision < 0 || request.Streams is null || request.Streams.Count > 12)
        {
            return false;
        }

        var ids = new HashSet<Guid>();
        foreach (var stream in request.Streams)
        {
            if (stream is null ||
                string.IsNullOrWhiteSpace(stream.Platform) ||
                stream.Platform.Trim().Length > 40 ||
                stream.Url is null ||
                stream.Url.Trim().Length > 2048 ||
                !Guid.TryParse(stream.Id, out var id) ||
                !ids.Add(id))
            {
                return false;
            }

            var url = stream.Url.Trim();
            if (url.Length > 0 &&
                (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                 parsed.Scheme != Uri.UriSchemeHttps ||
                 string.IsNullOrEmpty(parsed.Host) ||
                 parsed.UserInfo.Length > 0))
            {
                return false;
            }
        }

        return true;
    }
}
