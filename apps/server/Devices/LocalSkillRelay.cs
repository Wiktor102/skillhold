using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

// Only live HTTP requests hold file contents. Durable activity contains identity metadata only.
public sealed class LocalSkillRelay(TimeProvider timeProvider, LocalActivityStore? activity = null) {
	private readonly object gate = new();
	private readonly Dictionary<Guid, DateTimeOffset> polls = [];
	private readonly Dictionary<Guid, Pending> pending = [];
	// One held request per device. It completes with true when a command arrives, false when a newer request replaces it.
	private readonly Dictionary<Guid, TaskCompletionSource<bool>> waiting = [];
	public static readonly TimeSpan MaximumWait = TimeSpan.FromSeconds(20);
	public const int MaximumEncodedBytes = 6 * 1024 * 1024;

	public static void Validate(LocalSkillCommandRequest request) {
		if (request.OperationId == Guid.Empty || request.SkillId == Guid.Empty ||
			request.Action is not ("read" or "edit" or "promote" or "delete") ||
			request.Name?.Length > 200 ||
			(request.Action is "edit" or "promote" or "delete" && request.ExpectedRevisionId is null) ||
			(request.Action == "edit" && request.Files is null) ||
			(request.Action != "edit" && request.Files is not null))
			throw new LibraryException(400, "invalid_local_command", "The local skill command is invalid.");
		ValidateFiles(request.Files);
	}

	public static void ValidateFiles(IReadOnlyList<LibraryFileInput>? files) {
		if (files is null) return;
		if (files.Count > 2000 || files.Any(f => f is null || f.RelativePath is null || f.RelativePath.Length > 1024 ||
			f.ContentBase64 is null) || files.Sum(f => (long)f.ContentBase64.Length) > MaximumEncodedBytes)
			throw new LibraryException(413, "local_transfer_limit", "The online local skill transfer exceeds its limit.");
	}

	public async Task<LocalSkillCommandResponse> RequestAsync(Guid deviceId, LocalSkillCommandRequest request, CancellationToken ct) {
		Validate(request);
		if (activity is not null) await activity.ValidateOperationAsync(deviceId, request);
		var requestId = Guid.NewGuid();
		var item = new Pending(deviceId, new(requestId, request), timeProvider.GetUtcNow());
		lock (gate) {
			RemoveExpired();
			if (!waiting.ContainsKey(deviceId) &&
				(!polls.TryGetValue(deviceId, out var last) || timeProvider.GetUtcNow() - last > TimeSpan.FromSeconds(10)))
				throw new LibraryException(409, "device_offline", "The owning background service must be online.");
			if (pending.Count >= 16 || pending.Values.Any(p => p.DeviceId == deviceId && !p.Abandoned))
				throw new LibraryException(429, "local_request_busy", "A local skill request is already running.");
			pending.Add(requestId, item);
			if (waiting.Remove(deviceId, out var held)) held.TrySetResult(true);
		}
		try {
			return await item.Completion.Task.WaitAsync(TimeSpan.FromSeconds(20), timeProvider, ct);
		} catch (TimeoutException) {
			throw new LibraryException(409, "device_offline", "The device did not finish the request. Reconnect and retry the same operation ID.");
		} finally {
			lock (gate) {
				if (request.Action != "edit" || !item.Delivered || item.Completion.Task.IsCompleted) pending.Remove(requestId);
				else {
					item.Command = item.Command with { Request = request with { Files = null } };
					item.Abandoned = true;
				}
			}
		}
	}

	/// <summary>
	/// Without a wait, hands out the queued commands. With one, only says whether there is one, as soon as
	/// it arrives: the device may be busy for longer than the command lives, so it takes it when ready.
	/// </summary>
	public async Task<LocalSkillCommandListResponse> PollAsync(Guid deviceId, TimeSpan wait, CancellationToken ct) {
		var arrival = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (gate) {
			if (wait <= TimeSpan.Zero) return Poll(deviceId);
			RemoveExpired();
			polls[deviceId] = timeProvider.GetUtcNow();
			if (pending.Values.Any(p => p.DeviceId == deviceId && !p.Delivered && !p.Abandoned)) return new([], Waiting: true);
			if (waiting.Remove(deviceId, out var replaced)) replaced.TrySetResult(false);
			waiting.Add(deviceId, arrival);
		}
		var arrived = false;
		try {
			arrived = await arrival.Task.WaitAsync(wait < MaximumWait ? wait : MaximumWait, timeProvider, ct);
		} catch (TimeoutException) { } finally {
			lock (gate) {
				if (waiting.GetValueOrDefault(deviceId) == arrival) waiting.Remove(deviceId);
				polls[deviceId] = timeProvider.GetUtcNow();
			}
		}
		return new([], arrived);
	}

	public LocalSkillCommandListResponse Poll(Guid deviceId) {
		lock (gate) {
			RemoveExpired();
			polls[deviceId] = timeProvider.GetUtcNow();
			foreach (var expired in polls.Where(p => timeProvider.GetUtcNow() - p.Value > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToArray())
				polls.Remove(expired);
			return new(pending.Values.Where(p => p.DeviceId == deviceId && !p.Delivered && !p.Abandoned).Select(p => {
				p.Delivered = true;
				return p.Command;
			}).ToArray());
		}
	}

	public bool Complete(Guid deviceId, Guid requestId, LocalSkillCommandResponse result) =>
		CompleteAsync(deviceId, requestId, result).GetAwaiter().GetResult();

	public async Task<bool> CompleteAsync(Guid deviceId, Guid requestId, LocalSkillCommandResponse result) {
		if (result.Status is not ("ok" or "conflict" or "failed") || result.Name?.Length > 200 || result.ErrorCode?.Length > 128)
			throw new LibraryException(400, "invalid_local_response", "The local skill response is invalid.");
		ValidateFiles(result.Files);
		if (result.Status == "ok" && (result.SkillId is null || result.SkillId == Guid.Empty ||
			result.RevisionId is null || result.RevisionId == Guid.Empty || string.IsNullOrWhiteSpace(result.Name)))
			throw new LibraryException(400, "invalid_local_response", "A successful local response requires its identity and revision.");
		Pending item;
		lock (gate) {
			if (!pending.TryGetValue(requestId, out item!) || item.DeviceId != deviceId) return false;
			if ((result.Status == "ok" &&
				result.SkillId != item.Command.Request.SkillId) ||
				(item.Command.Request.Action != "read" && result.Files is not null) ||
				(item.Command.Request.Action == "read" && result.Status == "ok" && result.Files is null))
				throw new LibraryException(400, "invalid_local_response", "The response does not match the requested local action.");
		}
		await item.CompletionGate.WaitAsync();
		try {
			if (item.Completion.Task.IsCompleted) return item.Completion.Task.Result == result;
			if (item.Command.Request.Action == "edit" && result.Status == "ok" && activity is not null)
				await activity.RecordAsync(deviceId, item.Command.Request, result.RevisionId!.Value);
			lock (gate) {
				var accepted = item.Completion.TrySetResult(result);
				if (item.Abandoned) pending.Remove(requestId);
				return accepted;
			}
		} finally { item.CompletionGate.Release(); }
	}

	private void RemoveExpired() {
		foreach (var expired in pending.Where(p => timeProvider.GetUtcNow() - p.Value.CreatedAt > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToArray())
			pending.Remove(expired);
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
		Justification = "This asynchronous-only semaphore never creates a wait handle; pending entries can have concurrent completion waiters when removed.")]
	private sealed class Pending(Guid deviceId, LocalSkillCommand command, DateTimeOffset createdAt) {
		public Guid DeviceId { get; } = deviceId;
		public LocalSkillCommand Command { get; set; } = command;
		public DateTimeOffset CreatedAt { get; } = createdAt;
		public bool Abandoned { get; set; }
		public bool Delivered { get; set; }
		public SemaphoreSlim CompletionGate { get; } = new(1, 1);
		public TaskCompletionSource<LocalSkillCommandResponse> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	}
}