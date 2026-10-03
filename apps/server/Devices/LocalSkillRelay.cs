using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

// Only live HTTP requests hold content. Nothing in this relay is persisted or logged.
public sealed class LocalSkillRelay(TimeProvider timeProvider)
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, DateTimeOffset> polls = [];
    private readonly Dictionary<Guid, Pending> pending = [];
    public const int MaximumEncodedBytes = 6 * 1024 * 1024;

    public static void Validate(LocalSkillCommandRequest request)
    {
        if (request.OperationId == Guid.Empty || request.SkillId == Guid.Empty ||
            request.Action is not ("read" or "edit" or "import" or "promote") ||
            request.Name?.Length > 200 ||
            (request.Action is "edit" or "promote" or "import" && request.ExpectedRevisionId is null) ||
            (request.Action == "edit" && request.Files is null) ||
            (request.Action != "edit" && request.Files is not null))
            throw new LibraryException(400, "invalid_local_command", "The local skill command is invalid.");
        ValidateFiles(request.Files);
    }

    public static void ValidateFiles(IReadOnlyList<LibraryFileInput>? files)
    {
        if (files is null) return;
        if (files.Count > 2000 || files.Any(f => f is null || f.RelativePath is null || f.RelativePath.Length > 1024 ||
            f.ContentBase64 is null) || files.Sum(f => (long)f.ContentBase64.Length) > MaximumEncodedBytes)
            throw new LibraryException(413, "local_transfer_limit", "The online local skill transfer exceeds its limit.");
    }

    public async Task<LocalSkillCommandResponse> RequestAsync(Guid deviceId, LocalSkillCommandRequest request, CancellationToken ct)
    {
        Validate(request);
        var requestId = Guid.NewGuid();
        var item = new Pending(deviceId, new(requestId, request));
        lock (gate)
        {
            if (!polls.TryGetValue(deviceId, out var last) || timeProvider.GetUtcNow() - last > TimeSpan.FromSeconds(10))
                throw new LibraryException(409, "device_offline", "The owning background service must be online.");
            if (pending.Count >= 16 || pending.Values.Any(p => p.DeviceId == deviceId))
                throw new LibraryException(429, "local_request_busy", "A local skill request is already running.");
            pending.Add(requestId, item);
        }
        try
        {
            return await item.Completion.Task.WaitAsync(TimeSpan.FromSeconds(20), timeProvider, ct);
        }
        catch (TimeoutException)
        {
            throw new LibraryException(409, "device_offline", "The device did not finish the request. Reconnect and retry the same operation ID.");
        }
        finally
        {
            lock (gate) pending.Remove(requestId);
        }
    }

    public LocalSkillCommandListResponse Poll(Guid deviceId)
    {
        lock (gate)
        {
            polls[deviceId] = timeProvider.GetUtcNow();
            foreach (var expired in polls.Where(p => timeProvider.GetUtcNow() - p.Value > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToArray())
                polls.Remove(expired);
            return new(pending.Values.Where(p => p.DeviceId == deviceId && !p.Delivered).Select(p =>
            {
                p.Delivered = true;
                return p.Command;
            }).ToArray());
        }
    }

    public bool Complete(Guid deviceId, Guid requestId, LocalSkillCommandResponse result)
    {
        if (result.Status is not ("ok" or "conflict" or "failed") || result.Name?.Length > 200 || result.ErrorCode?.Length > 128)
            throw new LibraryException(400, "invalid_local_response", "The local skill response is invalid.");
        ValidateFiles(result.Files);
        if (result.Status == "ok" && (result.SkillId is null || result.SkillId == Guid.Empty ||
            result.RevisionId is null || result.RevisionId == Guid.Empty || string.IsNullOrWhiteSpace(result.Name)))
            throw new LibraryException(400, "invalid_local_response", "A successful local response requires its identity and revision.");
        lock (gate)
        {
            if (!pending.TryGetValue(requestId, out var item) || item.DeviceId != deviceId) return false;
            if ((item.Command.Request.Action is "read" or "edit" && result.Status == "ok" &&
                result.SkillId != item.Command.Request.SkillId) ||
                (item.Command.Request.Action != "read" && result.Files is not null) ||
                (item.Command.Request.Action == "read" && result.Status == "ok" && result.Files is null))
                throw new LibraryException(400, "invalid_local_response", "The response does not match the requested local action.");
            return item.Completion.TrySetResult(result);
        }
    }

    private sealed class Pending(Guid deviceId, LocalSkillCommand command)
    {
        public Guid DeviceId { get; } = deviceId;
        public LocalSkillCommand Command { get; } = command;
        public bool Delivered { get; set; }
        public TaskCompletionSource<LocalSkillCommandResponse> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
