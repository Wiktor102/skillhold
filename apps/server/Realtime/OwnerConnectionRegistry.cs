using System.Collections.Concurrent;
using Skillhold.Server.Auth;

namespace Skillhold.Server.Realtime;

public sealed class OwnerConnectionRegistry : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, Entry> connections = new(StringComparer.Ordinal);

    // Registration, logout and protected delivery share this gate. A delivery
    // starts before logout commits its revocation. Transport backpressure must
    // not delay revocation, so writes finish outside the gate.
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    public async Task<bool> RegisterAsync(string connectionId, SessionContext session, Action abort,
        AuthService auth, CancellationToken cancellationToken = default)
    {
        using var lease = await AcquireAsync(cancellationToken);
        if (!await auth.IsSessionActiveAsync(session, cancellationToken)) return false;
        connections[connectionId] = new Entry(session, abort);
        return true;
    }

    public int Count(string sessionId) => connections.Values.Count(entry => entry.Session.SessionId == sessionId);

    public void Unregister(string connectionId) => connections.TryRemove(connectionId, out _);

    public void CloseSession(string sessionId)
    {
        foreach (var pair in connections)
        {
            if (pair.Value.Session.SessionId == sessionId)
            {
                Close(pair.Key, pair.Value);
            }
        }
    }

    public async Task DeliverAsync(AuthService auth, Func<string, Task> send, CancellationToken cancellationToken, Func<Task>? beforeDelivery = null)
    {
        var writes = new List<Task>();
        using (await AcquireAsync(cancellationToken))
        {
            if (beforeDelivery is not null) writes.Add(beforeDelivery());
            foreach (var pair in connections)
            {
                if (!await auth.IsSessionActiveAsync(pair.Value.Session, cancellationToken))
                {
                    Close(pair.Key, pair.Value);
                    continue;
                }
                writes.Add(send(pair.Key));
            }
        }
        await Task.WhenAll(writes);
    }

    private void Close(string connectionId, Entry entry)
    {
        if (connections.TryRemove(new KeyValuePair<string, Entry>(connectionId, entry)))
        {
            entry.Abort();
        }
    }

    public void Dispose() => gate.Dispose();

    private sealed record Entry(SessionContext Session, Action Abort);
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
