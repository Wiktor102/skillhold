using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Skillhold.Notifications;

/// <summary>
/// A separate, metadata-only SQLite journal for tray delivery.  It is kept
/// outside the local sync database so notification recovery never competes
/// with a local sync schema migration or transaction.
/// </summary>
public sealed class NotificationJournal : IAsyncDisposable
{
    private const int MaximumSourceEventIdLength = 256;
    private const int MaximumTextLength = 160;
    private const int MaximumItems = 128;
    private const int MaximumReadEvents = 2048;
    private readonly string databasePath;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim initializationGate = new(1, 1);
    private bool initialized;
    private bool disposed;

    public NotificationJournal(string databasePath, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A notification journal path is required.", nameof(databasePath));
        }

        this.databasePath = Path.GetFullPath(databasePath);
        clock = timeProvider ?? TimeProvider.System;
    }

    public string DatabasePath => databasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (initialized) return;

        await initializationGate.WaitAsync(cancellationToken);
        try
        {
            if (initialized) return;
            var directory = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
                RestrictUnixDirectory(directory);
            }

            await using var connection = await OpenConnectionAsync(cancellationToken);
            await ExecuteAsync(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA busy_timeout = 5000;", cancellationToken);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE IF NOT EXISTS notification_events (
                    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                    source_event_id TEXT NOT NULL UNIQUE,
                    kind TEXT NOT NULL,
                    origin TEXT NOT NULL,
                    source_device_id TEXT NULL,
                    source_device_name TEXT NULL,
                    skill_id TEXT NULL,
                    skill_name TEXT NULL,
                    revision_id TEXT NULL,
                    entity_id TEXT NULL,
                    code TEXT NULL,
                    occurred_at TEXT NOT NULL,
                    resolved_at TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS notification_event_ids (
                    source_event_id TEXT PRIMARY KEY,
                    first_sequence INTEGER NOT NULL DEFAULT 0
                );
                INSERT OR IGNORE INTO notification_event_ids (source_event_id, first_sequence)
                    SELECT source_event_id, sequence FROM notification_events;
                CREATE INDEX IF NOT EXISTS ix_notification_events_unresolved
                    ON notification_events (resolved_at, kind, sequence);
                CREATE INDEX IF NOT EXISTS ix_notification_events_entity
                    ON notification_events (entity_id, kind);
                CREATE TABLE IF NOT EXISTS notification_entity_episodes (
                    entity_id TEXT PRIMARY KEY,
                    generation INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS notification_delivery_cursors (
                    device_id TEXT PRIMARY KEY,
                    acknowledged_sequence INTEGER NOT NULL DEFAULT 0,
                    last_seen_at TEXT NULL
                );
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            RestrictUnixFile(databasePath);
            initialized = true;
        }
        finally
        {
            initializationGate.Release();
        }
    }

    public Task<NotificationAppendResult> AppendAsync(NotificationEvent notification,
        CancellationToken cancellationToken = default) => AppendCoreAsync(notification, false, cancellationToken);

    public Task<NotificationAppendResult> AppendEpisodeAsync(NotificationEvent notification,
        CancellationToken cancellationToken = default) => AppendCoreAsync(notification, true, cancellationToken);

    private async Task<NotificationAppendResult> AppendCoreAsync(
        NotificationEvent notification,
        bool trackEntityEpisode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        await EnsureInitializedAsync(cancellationToken);
        var sourceEventId = NormalizeRequired(notification.SourceEventId, MaximumSourceEventIdLength,
            nameof(notification.SourceEventId));

        // An ordinary save made in the web editor is shown inline by the web
        // app.  It is not a native notification-worthy event.
        if (notification.Kind == NotificationKind.SharedChange &&
            notification.Origin == NotificationOrigin.WebEditor &&
            notification.NormalSuccess)
        {
            return new(false, null, sourceEventId);
        }

        var kind = notification.Kind.ToString();
        var origin = notification.Origin.ToString();
        var occurredAt = (notification.OccurredAt ?? clock.GetUtcNow()).ToUniversalTime().ToString("O");
        var sourceDeviceName = NormalizeOptional(notification.SourceDeviceName, MaximumTextLength);
        var skillName = NormalizeOptional(notification.SkillName, MaximumTextLength);
        var code = NormalizeOptional(notification.Code, MaximumTextLength);
        var entityId = notification.EntityId ?? notification.SkillId;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        if (trackEntityEpisode && entityId is Guid episodeEntity)
        {
            await using var episode = connection.CreateCommand();
            episode.Transaction = transaction;
            episode.CommandText = "SELECT generation FROM notification_entity_episodes WHERE entity_id = $entityId;";
            AddGuid(episode, "$entityId", episodeEntity);
            var generation = ScalarLongAsyncResult(await episode.ExecuteScalarAsync(cancellationToken));
            var identity = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sourceEventId));
            sourceEventId = $"episode:{Convert.ToHexString(identity)}:{generation}";
        }

        // Keep source IDs in a small durable tombstone table even after the
        // delivery row is pruned.  A replay after acknowledgement must remain
        // a duplicate and must not recreate a notification.
        var reserved = false;
        await using (var reserve = connection.CreateCommand())
        {
            reserve.Transaction = transaction;
            reserve.CommandText = "INSERT OR IGNORE INTO notification_event_ids (source_event_id) VALUES ($sourceEventId);";
            AddText(reserve, "$sourceEventId", sourceEventId);
            reserved = await reserve.ExecuteNonQueryAsync(cancellationToken) != 0;
        }

        if (!reserved)
        {
            await using var existing = connection.CreateCommand();
            existing.Transaction = transaction;
            existing.CommandText = "SELECT first_sequence FROM notification_event_ids WHERE source_event_id = $sourceEventId;";
            AddText(existing, "$sourceEventId", sourceEventId);
            var existingSequence = ScalarLongAsyncResult(await existing.ExecuteScalarAsync(cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            return new(false, existingSequence == 0 ? null : existingSequence, sourceEventId);
        }

        var inserted = false;
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO notification_events (
                    source_event_id, kind, origin, source_device_id,
                    source_device_name, skill_id, skill_name, revision_id,
                    entity_id, code, occurred_at, resolved_at)
                VALUES ($sourceEventId, $kind, $origin, $sourceDeviceId,
                    $sourceDeviceName, $skillId, $skillName, $revisionId,
                    $entityId, $code, $occurredAt, $resolvedAt);
                """;
            AddText(insert, "$sourceEventId", sourceEventId);
            AddText(insert, "$kind", kind);
            AddText(insert, "$origin", origin);
            AddGuid(insert, "$sourceDeviceId", notification.SourceDeviceId);
            AddText(insert, "$sourceDeviceName", sourceDeviceName);
            AddGuid(insert, "$skillId", notification.SkillId);
            AddText(insert, "$skillName", skillName);
            AddGuid(insert, "$revisionId", notification.RevisionId);
            AddGuid(insert, "$entityId", entityId);
            AddText(insert, "$code", code);
            AddText(insert, "$occurredAt", occurredAt);
            AddText(insert, "$resolvedAt", notification.Resolved ? occurredAt : null);
            inserted = await insert.ExecuteNonQueryAsync(cancellationToken) != 0;
        }

        long sequence;
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT sequence FROM notification_events WHERE source_event_id = $sourceEventId;";
            AddText(read, "$sourceEventId", sourceEventId);
            sequence = Convert.ToInt64(await read.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        }

        await using (var updateTombstone = connection.CreateCommand())
        {
            updateTombstone.Transaction = transaction;
            updateTombstone.CommandText = "UPDATE notification_event_ids SET first_sequence = $sequence WHERE source_event_id = $sourceEventId;";
            AddInteger(updateTombstone, "$sequence", sequence);
            AddText(updateTombstone, "$sourceEventId", sourceEventId);
            await updateTombstone.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new(inserted, sequence, sourceEventId);
    }

    public async Task ResolveAsync(string sourceEventId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var normalized = NormalizeRequired(sourceEventId, MaximumSourceEventIdLength, nameof(sourceEventId));
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE notification_events SET resolved_at = $resolvedAt WHERE source_event_id = $sourceEventId;";
        AddText(command, "$resolvedAt", clock.GetUtcNow().ToUniversalTime().ToString("O"));
        AddText(command, "$sourceEventId", normalized);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task ResolveEntityAsync(Guid entityId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE notification_events SET resolved_at = $resolvedAt WHERE entity_id = $entityId AND kind IN ('Conflict', 'Failure') AND resolved_at IS NULL;";
        AddText(command, "$resolvedAt", clock.GetUtcNow().ToUniversalTime().ToString("O"));
        AddText(command, "$entityId", entityId.ToString("D"));
        if (await command.ExecuteNonQueryAsync(cancellationToken) > 0)
        {
            await using var advance = connection.CreateCommand();
            advance.Transaction = transaction;
            advance.CommandText = """
                INSERT INTO notification_entity_episodes (entity_id, generation) VALUES ($entityId, 1)
                ON CONFLICT(entity_id) DO UPDATE SET generation = generation + 1;
                """;
            AddGuid(advance, "$entityId", entityId);
            await advance.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<NotificationDelivery> GetDeliveryAsync(
        Guid deviceId,
        NotificationFetchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new();
        var maximumItems = Math.Clamp(options.MaximumItems, 1, MaximumItems);
        await EnsureInitializedAsync(cancellationToken);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        if (options.IsReturning)
            return await GetReturningDeliveryAsync(connection, deviceId, options, cancellationToken);
        var cursor = await ReadCursorAsync(connection, deviceId, cancellationToken);
        var pending = await ReadEventsAsync(connection, $"sequence > {cursor}", null, MaximumReadEvents, cancellationToken);
        var merged = pending.ToArray();
        var pendingSequences = pending.Select(eventItem => eventItem.Sequence).ToHashSet();
        var hasRoutine = merged.Any(eventItem => eventItem.Kind == NotificationKind.SharedChange);
        var suppressedByQuiet = options.IsQuiet && hasRoutine;
        var visible = merged
            .Where(eventItem => eventItem.Kind != NotificationKind.SharedChange || (!options.IsQuiet && options.Enabled))
            .ToArray();
        var grouping = Group(visible, pendingSequences, options.IsReturning, maximumItems);
        var acknowledgeThrough = ComputeAcknowledgeThrough(cursor, pending, options, grouping.OfferedSequences);
        var hasMore = pending.Count >= MaximumReadEvents ||
            pending.Count > 0 && acknowledgeThrough < pending[^1].Sequence;
        await TouchCursorAsync(connection, deviceId, cancellationToken);
        return new(deviceId, cursor, acknowledgeThrough, options.IsReturning, suppressedByQuiet, grouping.Items, hasMore);
    }

    private async Task<NotificationDelivery> GetReturningDeliveryAsync(SqliteConnection connection,
        Guid deviceId, NotificationFetchOptions options, CancellationToken cancellationToken)
    {
        // Read a single SQLite snapshot. Aggregate the entire range in SQL,
        // rather than turning each bounded read page into another toast.
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var cursor = await ReadCursorAsync(connection, deviceId, cancellationToken, transaction);
        var events = new List<JournalEvent>();
        var latest = cursor;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT kind, MIN(sequence), MAX(sequence), COUNT(*),
                       CASE WHEN MIN(code) = MAX(code) THEN MIN(code) ELSE NULL END,
                       MAX(CASE WHEN resolved_at IS NULL THEN 1 ELSE 0 END)
                  FROM notification_events WHERE sequence > $cursor GROUP BY kind;
                """;
            AddInteger(command, "$cursor", cursor);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var kind = Enum.Parse<NotificationKind>(reader.GetString(0));
                var first = reader.GetInt64(1);
                var last = reader.GetInt64(2);
                latest = Math.Max(latest, last);
                events.Add(new(first, string.Empty, kind, NotificationOrigin.BackgroundService,
                    null, null, null, null, null, null, reader.IsDBNull(4) ? null : reader.GetString(4),
                    clock.GetUtcNow(), reader.GetInt64(5) != 0,
                    checked((int)Math.Min(int.MaxValue, reader.GetInt64(3))), last));
            }
        }
        for (var index = 0; index < events.Count; index++)
        {
            var aggregate = events[index];
            var sample = await ReadEventsAsync(connection, $"sequence = {aggregate.Sequence}", transaction, 1, cancellationToken);
            events[index] = sample[0] with
            {
                EventCount = aggregate.EventCount,
                LastSequence = aggregate.LastSequence,
                Code = aggregate.Code,
                IsUnresolved = aggregate.IsUnresolved,
            };
        }
        var historical = await ReadUnresolvedSummariesAsync(connection, cursor, cancellationToken, transaction);
        var routine = events.Any(item => item.Kind == NotificationKind.SharedChange);
        var visible = events.Where(item => item.Kind != NotificationKind.SharedChange || (!options.IsQuiet && options.Enabled)).ToArray();
        // There are at most three pending aggregates and two historical ones.
        // Each has one metadata summary, keeping the IPC frame bounded even
        // for arbitrary backlog sizes and codes.
        var grouping = Group(visible.Concat(historical).ToArray(), visible.Select(item => item.Sequence).ToHashSet(), true, 3);
        var items = grouping.Items;
        await transaction.CommitAsync(cancellationToken);
        await TouchCursorAsync(connection, deviceId, cancellationToken);
        return new(deviceId, cursor, latest, true, options.IsQuiet && routine, items, false);
    }

    public async Task<NotificationAckResult> AcknowledgeAsync(
        Guid deviceId,
        long sequence,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        await EnsureInitializedAsync(cancellationToken);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var current = await ReadCursorAsync(connection, deviceId, cancellationToken, transaction);
        if (sequence <= current)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(deviceId, current, false);
        }

        await using (var maximum = connection.CreateCommand())
        {
            maximum.Transaction = transaction;
            maximum.CommandText = "SELECT COALESCE(MAX(sequence), 0) FROM notification_events;";
            var latest = Convert.ToInt64(await maximum.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            if (sequence > latest) throw new ArgumentOutOfRangeException(nameof(sequence), "The notification sequence is not in the journal.");
        }

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                INSERT INTO notification_delivery_cursors (device_id, acknowledged_sequence, last_seen_at)
                VALUES ($deviceId, $sequence, $lastSeenAt)
                ON CONFLICT(device_id) DO UPDATE SET
                    acknowledged_sequence = excluded.acknowledged_sequence,
                    last_seen_at = excluded.last_seen_at
                WHERE excluded.acknowledged_sequence > notification_delivery_cursors.acknowledged_sequence;
                """;
            AddText(update, "$deviceId", deviceId.ToString("D"));
            AddInteger(update, "$sequence", sequence);
            AddText(update, "$lastSeenAt", clock.GetUtcNow().ToUniversalTime().ToString("O"));
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        await PruneAcknowledgedAsync(connection, cancellationToken);
        return new(deviceId, sequence, sequence > current);
    }

    public async Task<NotificationCursor> GetCursorAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var sequence = await ReadCursorAsync(connection, deviceId, cancellationToken);
        return new(deviceId, sequence, await ReadLastSeenAsync(connection, deviceId, cancellationToken));
    }

    public async Task<NotificationJournalStatus> GetStatusAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var cursor = await ReadCursorAsync(connection, deviceId, cancellationToken);
        var latest = await ScalarLongAsync(connection, "SELECT COALESCE(MAX(sequence), 0) FROM notification_events;", cancellationToken);
        var pending = await ScalarLongAsync(connection, "SELECT COUNT(*) FROM notification_events WHERE sequence > $cursor;", cancellationToken,
            ("$cursor", cursor));
        var unresolved = await ScalarLongAsync(connection, "SELECT COUNT(*) FROM notification_events WHERE resolved_at IS NULL AND kind IN ('Conflict', 'Failure');", cancellationToken);
        return new(deviceId, cursor, latest, checked((int)pending), checked((int)unresolved));
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        initializationGate.Dispose();
        await ValueTask.CompletedTask;
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (!initialized) await InitializeAsync(cancellationToken);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            // Each operation owns its connection. Pooling would keep the native
            // database handle open after disposal and prevent Windows cleanup.
            Pooling = false,
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        RestrictUnixFile(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction,
        string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> ReadCursorAsync(SqliteConnection connection, Guid deviceId,
        CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT acknowledged_sequence FROM notification_delivery_cursors WHERE device_id = $deviceId;";
        AddText(command, "$deviceId", deviceId.ToString("D"));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null || value is DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static async Task<DateTimeOffset?> ReadLastSeenAsync(SqliteConnection connection, Guid deviceId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_seen_at FROM notification_delivery_cursors WHERE device_id = $deviceId;";
        AddText(command, "$deviceId", deviceId.ToString("D"));
        var value = await command.ExecuteScalarAsync(cancellationToken) as string;
        return value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    private async Task TouchCursorAsync(SqliteConnection connection, Guid deviceId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO notification_delivery_cursors (device_id, acknowledged_sequence, last_seen_at)
            VALUES ($deviceId, 0, $lastSeenAt)
            ON CONFLICT(device_id) DO UPDATE SET last_seen_at = excluded.last_seen_at;
            """;
        AddText(command, "$deviceId", deviceId.ToString("D"));
        AddText(command, "$lastSeenAt", clock.GetUtcNow().ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task PruneAcknowledgedAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        // A normal success is useful only until every tray that has announced
        // itself has acknowledged it.  Resolved failures/conflicts follow the
        // same rule. Unresolved failures remain durable regardless of cursor.
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM notification_events
             WHERE sequence <= (
                 SELECT MIN(acknowledged_sequence)
                   FROM notification_delivery_cursors)
               AND (kind = 'SharedChange' OR resolved_at IS NOT NULL);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<IReadOnlyList<JournalEvent>> ReadEventsAsync(
        SqliteConnection connection,
        string where,
        SqliteTransaction? transaction,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT sequence, source_event_id, kind, origin, source_device_id,
                   source_device_name, skill_id, skill_name, revision_id,
                   entity_id, code, occurred_at, resolved_at
              FROM notification_events
             WHERE {where}
             ORDER BY sequence
             LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        var events = new List<JournalEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(new(
                reader.GetInt64(0),
                reader.GetString(1),
                Enum.Parse<NotificationKind>(reader.GetString(2), ignoreCase: true),
                Enum.Parse<NotificationOrigin>(reader.GetString(3), ignoreCase: true),
                ReadNullableGuid(reader, 4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                ReadNullableGuid(reader, 6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                ReadNullableGuid(reader, 8),
                ReadNullableGuid(reader, 9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.IsDBNull(12)));
        }
        return events;
    }

    private static async Task<IReadOnlyList<JournalEvent>> ReadUnresolvedSummariesAsync(
        SqliteConnection connection,
        long cursor,
        CancellationToken cancellationToken,
        SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT MIN(sequence), MAX(sequence), kind, COUNT(*)
              FROM notification_events
             WHERE resolved_at IS NULL AND sequence <= $cursor
               AND kind IN ('Conflict', 'Failure')
             GROUP BY kind
             ORDER BY MIN(sequence);
            """;
        AddInteger(command, "$cursor", cursor);
        var summaries = new List<JournalEvent>(2);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var count = Math.Min(
                int.MaxValue,
                Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture));
            summaries.Add(new(
                reader.GetInt64(0),
                string.Empty,
                Enum.Parse<NotificationKind>(reader.GetString(2), ignoreCase: true),
                NotificationOrigin.BackgroundService,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                true,
                checked((int)count),
                reader.GetInt64(1)));
        }
        return summaries;
    }

    private static long ComputeAcknowledgeThrough(
        long cursor,
        IReadOnlyList<JournalEvent> pending,
        NotificationFetchOptions options,
        IReadOnlySet<long> offeredSequences)
    {
        if (pending.Count == 0) return cursor;

        var acknowledge = cursor;
        foreach (var eventItem in pending.OrderBy(eventItem => eventItem.Sequence))
        {
            var safe = eventItem.Kind == NotificationKind.SharedChange &&
                (options.IsQuiet || !options.Enabled || offeredSequences.Contains(eventItem.Sequence));
            safe |= eventItem.Kind != NotificationKind.SharedChange && offeredSequences.Contains(eventItem.Sequence);
            if (!safe) break;
            acknowledge = eventItem.Sequence;
        }
        return acknowledge;
    }

    private static NotificationGrouping Group(
        IReadOnlyList<JournalEvent> events,
        HashSet<long> pendingSequences,
        bool isCatchUp,
        int maximumItems)
    {
        static (NotificationKind Kind, string? Code) Key(JournalEvent item) =>
            (item.Kind, item.Kind == NotificationKind.SharedChange ? null : item.Code);
        var selectedKeys = events.Where(item => pendingSequences.Contains(item.Sequence))
            .OrderBy(item => item.Sequence).Select(Key).Distinct().Take(maximumItems).ToHashSet();
        var firstExcluded = events.Where(item => pendingSequences.Contains(item.Sequence) && !selectedKeys.Contains(Key(item)))
            .Select(item => item.Sequence).DefaultIfEmpty(long.MaxValue).Min();
        // Offer only a contiguous prefix. A later row in an earlier group
        // cannot be displayed until intervening groups fit in the delivery.
        var groups = events.Where(item => !pendingSequences.Contains(item.Sequence) || item.Sequence < firstExcluded)
            .GroupBy(Key).ToArray();
        var pendingGroups = groups
            .Where(group => group.Any(eventItem => pendingSequences.Contains(eventItem.Sequence)))
            .OrderBy(group => group.Min(eventItem => eventItem.Sequence))
            .Take(maximumItems);
        var historicalGroups = groups
            .Where(group => !group.Any(eventItem => pendingSequences.Contains(eventItem.Sequence)))
            .OrderBy(group => group.Min(eventItem => eventItem.Sequence));
        // Returning deliveries use at most two aggregate historical groups
        // (conflict and failure). Keep them alongside pending groups even when
        // MaximumItems is small, so unresolved work is not hidden by a new
        // pending group and cannot cause an endless catch-up replay.
        var selectedGroups = pendingGroups.Concat(historicalGroups.Take(isCatchUp ? 2 : maximumItems));
        var offeredSequences = selectedGroups
            .SelectMany(group => group)
            .Where(eventItem => pendingSequences.Contains(eventItem.Sequence))
            .Select(eventItem => eventItem.Sequence)
            .ToHashSet();
        var items = selectedGroups
            .Select(group =>
            {
                var first = group.Min(eventItem => eventItem.Sequence);
                var last = group.Max(eventItem => eventItem.LastSequence ?? eventItem.Sequence);
                var count = group.Sum(eventItem => eventItem.EventCount);
                var unresolved = group.Any(eventItem => eventItem.IsUnresolved);
                var sources = group.Select(eventItem => new NotificationSourceSummary(
                        eventItem.SourceDeviceId,
                        eventItem.SourceDeviceName,
                        eventItem.SkillId,
                        eventItem.SkillName,
                        eventItem.RevisionId,
                        eventItem.Code))
                    .Distinct()
                    .Take(32)
                    .ToArray();
                return new NotificationItem(
                    group.Key.Kind,
                    Title(group.Key.Kind, count, isCatchUp),
                    Detail(group.Key.Kind, group.Key.Code, group, isCatchUp),
                    count,
                    first,
                    last,
                    sources,
                    isCatchUp,
                    unresolved);
            })
            .ToArray();
        return new(items, offeredSequences);
    }

    private static string Title(NotificationKind kind, int count, bool isCatchUp) => kind switch
    {
        NotificationKind.SharedChange when isCatchUp => count == 1 ? "One shared change while away" : $"{count} shared changes while away",
        NotificationKind.SharedChange => count == 1 ? "Shared skill changed" : $"{count} shared skills changed",
        NotificationKind.Conflict => count == 1 ? "Shared skill conflict" : $"{count} shared conflicts",
        NotificationKind.Failure => count == 1 ? "Skillhold sync failed" : $"{count} Skillhold sync failures",
        _ => "Skillhold notification",
    };

    private static string Detail(NotificationKind kind, string? code, IEnumerable<JournalEvent> events, bool isCatchUp)
    {
        var names = events.Select(eventItem => eventItem.SkillName ?? eventItem.SkillId?.ToString("D"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        var sources = events.Select(eventItem => eventItem.SourceDeviceName ?? eventItem.SourceDeviceId?.ToString("D"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        var revisions = events.Select(eventItem => eventItem.RevisionId?.ToString("D"))
            .Where(revision => !string.IsNullOrWhiteSpace(revision))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        var detail = kind switch
        {
            NotificationKind.SharedChange => names.Length == 0 ? "Shared library changes are ready." : $"Changed: {string.Join(", ", names)}.",
            NotificationKind.Conflict => code is null ? "A shared change needs conflict resolution." : $"Conflict needs review ({code}).",
            NotificationKind.Failure => code is null ? "A shared change could not be delivered." : $"Delivery needs attention ({code}).",
            _ => "Skillhold has an update.",
        };
        if (sources.Length != 0) detail += $" Source: {string.Join(", ", sources)}.";
        if (revisions.Length != 0) detail += $" Revision: {string.Join(", ", revisions)}.";
        return isCatchUp && kind != NotificationKind.SharedChange ? $"While away: {detail}" : detail;
    }

    private static long ScalarLongAsyncResult(object? value) => value is null or DBNull
        ? 0
        : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static async Task<long> ScalarLongAsync(SqliteConnection connection, string sql,
        CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return ScalarLongAsyncResult(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static Guid? ReadNullableGuid(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Guid.ParseExact(reader.GetString(ordinal), "D");

    private static string NormalizeRequired(string value, int maximum, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("A non-empty value is required.", parameterName);
        var normalized = value.Trim();
        if (normalized.Length > maximum) throw new ArgumentException($"The value cannot exceed {maximum} characters.", parameterName);
        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim().Replace('\r', ' ').Replace('\n', ' ');
        return normalized.Length <= maximum ? normalized : normalized[..maximum];
    }

    private static void AddText(SqliteCommand command, string name, string? value) =>
        command.Parameters.AddWithValue(name, value is null ? DBNull.Value : value);

    private static void AddGuid(SqliteCommand command, string name, Guid? value) =>
        AddText(command, name, value?.ToString("D"));

    private static void AddInteger(SqliteCommand command, string name, long value) =>
        command.Parameters.AddWithValue(name, value);

    private static void RestrictUnixDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            // .NET exposes chmod through File.SetUnixFileMode for both regular
            // files and directories.
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (PlatformNotSupportedException)
        {
            // The supported Linux/macOS targets expose Unix modes. Keep the
            // fallback for unusual test filesystems without weakening Windows
            // ACL handling performed by the installer.
        }
    }

    private static void RestrictUnixFile(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path)) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (PlatformNotSupportedException)
        {
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private sealed record NotificationGrouping(
        NotificationItem[] Items,
        IReadOnlySet<long> OfferedSequences);

    private sealed record JournalEvent(
        long Sequence,
        string SourceEventId,
        NotificationKind Kind,
        NotificationOrigin Origin,
        Guid? SourceDeviceId,
        string? SourceDeviceName,
        Guid? SkillId,
        string? SkillName,
        Guid? RevisionId,
        Guid? EntityId,
        string? Code,
        DateTimeOffset OccurredAt,
        bool IsUnresolved,
        int EventCount = 1,
        long? LastSequence = null);
}
