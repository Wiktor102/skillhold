using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Skillhold.Contracts.Transport;

namespace Skillhold.Agent;

public sealed class BackgroundServiceApiException(
    HttpStatusCode statusCode,
    string code,
    string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;

    public string Code { get; } = code;
}

public sealed class BackgroundServiceApiClient : IDisposable
{
    public const int ProtocolVersion = 1;
    private const long MaximumResponseBytes = 96L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client;

    public BackgroundServiceApiClient(Uri serverUri, string? credential = null, HttpMessageHandler? handler = null)
    {
        client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        client.BaseAddress = EnsureTrailingSlash(serverUri);
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Add("X-Skillhold-Protocol", ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(credential))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        }
    }

    public Task<UpdateJobListResponse> GetUpdatesAsync(CancellationToken token) =>
        SendAsync<UpdateJobListResponse>(HttpMethod.Get, "api/devices/me/updates", null, token);

    public Task<UpdateCommandResponse> ClaimUpdateAsync(Guid jobId, CancellationToken token) =>
        SendAsync<UpdateCommandResponse>(HttpMethod.Post, $"api/devices/me/updates/{jobId:D}/claim", new { }, token);

    public Task<UpdateJobResponse> ReportUpdateAsync(Guid jobId, ReportUpdateCheckpointRequest report, CancellationToken token) =>
        SendAsync<UpdateJobResponse>(HttpMethod.Post, $"api/devices/me/updates/{jobId:D}/checkpoint", report, token);

    public Task<BootstrapResponse> GetBootstrapAsync(CancellationToken cancellationToken) =>
        SendAsync<BootstrapResponse>(HttpMethod.Get, "api/bootstrap", null, cancellationToken);

    public Task<BeginPairingResponse> BeginPairingAsync(
        BeginPairingRequest request,
        CancellationToken cancellationToken) =>
        SendAsync<BeginPairingResponse>(HttpMethod.Post, "api/pairings", request, cancellationToken);

    public Task<PairingStatusResponse> GetPairingStatusAsync(
        Guid pairingId,
        CancellationToken cancellationToken) =>
        SendAsync<PairingStatusResponse>(HttpMethod.Get, $"api/pairings/{pairingId:D}/status", null, cancellationToken);

    public Task<ClaimPairingResponse> ClaimPairingAsync(
        Guid pairingId,
        CancellationToken cancellationToken) =>
        SendAsync<ClaimPairingResponse>(HttpMethod.Post, $"api/pairings/{pairingId:D}/claim", new { }, cancellationToken);

    public Task<HeartbeatResponse> HeartbeatAsync(
        HeartbeatRequest request,
        CancellationToken cancellationToken) =>
        SendAsync<HeartbeatResponse>(HttpMethod.Post, "api/devices/me/heartbeat", request, cancellationToken);

    public Task<LibraryChangeListResponse> ListChangesAsync(
        long after,
        int limit,
        CancellationToken cancellationToken) =>
        SendAsync<LibraryChangeListResponse>(
            HttpMethod.Get,
            $"api/devices/me/library/changes?after={after}&limit={limit}",
            null,
            cancellationToken);

    public Task<DeviceLibrarySnapshotResponse> DownloadSnapshotAsync(
        Guid skillId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        SendAsync<DeviceLibrarySnapshotResponse>(
            HttpMethod.Get,
            $"api/devices/me/library/skills/{skillId:D}?revisionId={revisionId:D}",
            null,
            cancellationToken);

    public Task<LibraryMutationResponse> CreateAsync(
        DeviceCreateSkillRequest request,
        CancellationToken cancellationToken) =>
        SendAsync<LibraryMutationResponse>(HttpMethod.Post, "api/devices/me/library/skills", request, cancellationToken);

    public Task<LibraryMutationResponse> PublishAsync(
        Guid skillId,
        PublishSkillRevisionRequest request,
        CancellationToken cancellationToken) =>
        SendAsync<LibraryMutationResponse>(
            HttpMethod.Post,
            $"api/devices/me/library/skills/{skillId:D}/revisions",
            request,
            cancellationToken);

    public Task<LibraryMutationResponse> DeleteAsync(
        Guid skillId,
        DeleteSkillRequest request,
        CancellationToken cancellationToken) =>
        SendAsync<LibraryMutationResponse>(
            HttpMethod.Post,
            $"api/devices/me/library/skills/{skillId:D}/delete",
            request,
            cancellationToken);

    public async Task AcknowledgeAsync(
        DeviceLibraryAcknowledgementRequest request,
        CancellationToken cancellationToken) =>
        _ = await SendAsync<object>(
            HttpMethod.Post,
            "api/devices/me/library/acknowledgements",
            request,
            cancellationToken,
            allowEmpty: true);

    public Task<DeploymentStateResponse> GetDeploymentsAsync(CancellationToken ct) =>
        SendAsync<DeploymentStateResponse>(HttpMethod.Get, "api/devices/me/deployment/", null, ct);

    public Task ReportInventoryAsync(DeploymentInventoryRequest request, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Post, "api/devices/me/deployment/inventory", request, ct, allowEmpty: true);

    public Task ReportDeploymentsAsync(DeploymentObservationsRequest request, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Post, "api/devices/me/deployment/observations", request, ct, allowEmpty: true);

    public Task<LocalSkillCommandListResponse> PollLocalCommandsAsync(CancellationToken ct) =>
        SendAsync<LocalSkillCommandListResponse>(HttpMethod.Get, "api/devices/me/deployment/local-commands", null, ct);

    public Task CompleteLocalCommandAsync(Guid requestId, LocalSkillCommandResponse response, CancellationToken ct) =>
        SendAsync<object>(HttpMethod.Post, $"api/devices/me/deployment/local-commands/{requestId:D}", response, ct, allowEmpty: true);

    private async Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken,
        bool allowEmpty = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
        {
            throw new InvalidDataException("The server response exceeds the background service transfer limit.");
        }

        await response.Content.LoadIntoBufferAsync(MaximumResponseBytes, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await ReadProblemAsync(response, cancellationToken);
            throw new BackgroundServiceApiException(response.StatusCode, detail.Code, detail.Message);
        }

        if (allowEmpty)
        {
            return default!;
        }

        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken) ??
            throw new InvalidDataException("The server returned an empty response.");
    }

    private static async Task<(string Code, string Message)> ReadProblemAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            var root = document.RootElement;
            var code = root.TryGetProperty("code", out var codeValue)
                ? codeValue.GetString()
                : root.TryGetProperty("title", out var titleValue) ? titleValue.GetString() : null;
            var message = root.TryGetProperty("detail", out var detailValue)
                ? detailValue.GetString()
                : null;
            return (code ?? $"http_{(int)response.StatusCode}", message ?? "The server rejected the request.");
        }
        catch (JsonException)
        {
            return ($"http_{(int)response.StatusCode}", "The server rejected the request.");
        }
    }

    private static Uri EnsureTrailingSlash(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var text = uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : $"{uri.AbsoluteUri}/";
        return new Uri(text, UriKind.Absolute);
    }

    public void Dispose() => client.Dispose();
}
