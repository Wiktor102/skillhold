using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Auth;

public sealed class AuthService
{
    private readonly AuthDatabase database;
    private readonly IPasswordHasher passwordHasher;
    private readonly AuthOptions options;
    private readonly TimeProvider timeProvider;
    private readonly Skillhold.Server.Realtime.OwnerConnectionRegistry ownerConnections;

    public AuthService(
        AuthDatabase database,
        IPasswordHasher passwordHasher,
        AuthOptions options,
        TimeProvider timeProvider,
        Skillhold.Server.Realtime.OwnerConnectionRegistry ownerConnections)
    {
        this.database = database;
        this.passwordHasher = passwordHasher;
        this.options = options;
        this.timeProvider = timeProvider;
        this.ownerConnections = ownerConnections;
        options.Validate();
    }

    internal DateTimeOffset UtcNow => timeProvider.GetUtcNow();

    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await IsConfiguredAsync(connection, null, cancellationToken);
    }

    public async Task<SetupResult> SetupAsync(
        SetupRequest request,
        string? setupHeaderSecret,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        if (await IsConfiguredAsync(connection, null, cancellationToken))
        {
            return new SetupResult(AuthOperationStatus.AlreadyConfigured);
        }

        if (!SecretUtilities.FixedTimeSecretEquals(options.BootstrapSecret, setupHeaderSecret) ||
            !SecretUtilities.FixedTimeSecretEquals(options.BootstrapSecret, request.BootstrapSecret))
        {
            return new SetupResult(AuthOperationStatus.InvalidBootstrapSecret);
        }

        if (!IsValidPassword(request.Password))
        {
            return new SetupResult(AuthOperationStatus.InvalidPassword);
        }

        var passwordHash = passwordHasher.HashPassword(request.Password);
        var now = timeProvider.GetUtcNow();
        var session = CreateSession(now);

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        try
        {
            if (await IsConfiguredAsync(connection, sqliteTransaction, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return new SetupResult(AuthOperationStatus.AlreadyConfigured);
            }

            await ExecuteAsync(
                connection,
                sqliteTransaction,
                """
                INSERT INTO owner_account
                    (singleton_id, password_hash, created_at, password_changed_at)
                VALUES (1, $passwordHash, $createdAt, $passwordChangedAt);
                """,
                cancellationToken,
                ("$passwordHash", passwordHash),
                ("$createdAt", AuthDatabaseValues.Format(now)),
                ("$passwordChangedAt", AuthDatabaseValues.Format(now)));

            await InsertSessionAsync(connection, sqliteTransaction, session, now, cancellationToken);
            await InsertAuditEventAsync(
                connection,
                sqliteTransaction,
                "owner-setup",
                "owner",
                null,
                now,
                "account-created",
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new SetupResult(AuthOperationStatus.Success, session);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SetupResult(AuthOperationStatus.AlreadyConfigured);
        }
    }

    public async Task<LoginResult> LoginAsync(
        LoginRequest request,
        string? throttleKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedThrottleKey = NormalizeThrottleKey(throttleKey);
        var now = timeProvider.GetUtcNow();

        await PruneExpiredSessionsAsync(cancellationToken);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var throttle = await ReadThrottleAsync(connection, null, normalizedThrottleKey, cancellationToken);
        if (throttle.BlockedUntil is { } blockedUntil && blockedUntil > now)
        {
            return new LoginResult(AuthOperationStatus.Throttled, RetryAfter: blockedUntil);
        }

        var passwordHash = await ReadOwnerPasswordHashAsync(connection, null, cancellationToken);
        if (request.Password is null || request.Password.Length > options.MaximumPasswordLength ||
            passwordHash is null || !passwordHasher.VerifyHashedPassword(passwordHash, request.Password))
        {
            var blocked = await RecordThrottleFailureAsync(
                connection,
                normalizedThrottleKey,
                now,
                cancellationToken);
            return new LoginResult(AuthOperationStatus.InvalidPassword, RetryAfter: blocked);
        }

        var session = CreateSession(now);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        await DeleteThrottleAsync(connection, sqliteTransaction, normalizedThrottleKey, cancellationToken);
        await InsertSessionAsync(connection, sqliteTransaction, session, now, cancellationToken);
        await InsertAuditEventAsync(
            connection,
            sqliteTransaction,
            "owner-login",
            "owner",
            null,
            now,
            "authenticated",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new LoginResult(AuthOperationStatus.Success, session);
    }

    public async Task<SessionContext?> AuthenticateSessionAsync(
        string? sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (!SecretUtilities.TryGetIdentifier(sessionToken, out var sessionId))
        {
            return null;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT token_hash, csrf_hash, expires_at, revoked_at
            FROM browser_sessions
            WHERE session_id = $sessionId;
            """;
        command.Parameters.AddWithValue("$sessionId", sessionId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var tokenHash = (byte[])reader[0];
        var csrfHash = (byte[])reader[1];
        if (!AuthDatabaseValues.TryParseDateTimeOffset(reader[2], out var expiresAt) ||
            reader[3] is not DBNull ||
            expiresAt <= timeProvider.GetUtcNow() ||
            !SecretUtilities.FixedTimeTokenEquals(sessionToken, tokenHash))
        {
            return null;
        }

        await reader.DisposeAsync();
        await using var touch = connection.CreateCommand();
        touch.CommandText = """
            UPDATE browser_sessions
            SET last_seen_at = $lastSeenAt
            WHERE session_id = $sessionId AND revoked_at IS NULL;
            """;
        touch.Parameters.AddWithValue("$lastSeenAt", AuthDatabaseValues.Format(timeProvider.GetUtcNow()));
        touch.Parameters.AddWithValue("$sessionId", sessionId.ToString("D"));
        await touch.ExecuteNonQueryAsync(cancellationToken);
        return new SessionContext(sessionId.ToString("D"), expiresAt, csrfHash);
    }

    public async Task<(AuthOperationStatus Status, string? CsrfToken)> GetSessionCsrfAsync(
        SessionContext session,
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var csrfToken = SecretUtilities.DeriveSessionCsrf(sessionToken);
        var csrfHash = SecretUtilities.HashToken(csrfToken);
        var now = timeProvider.GetUtcNow();

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE browser_sessions
            SET csrf_hash = $csrfHash, last_seen_at = $lastSeenAt
            WHERE session_id = $sessionId AND token_hash = $tokenHash
              AND revoked_at IS NULL AND expires_at > $now;
            """;
        command.Parameters.AddWithValue("$csrfHash", csrfHash);
        command.Parameters.AddWithValue("$lastSeenAt", AuthDatabaseValues.Format(now));
        command.Parameters.AddWithValue("$sessionId", session.SessionId);
        command.Parameters.AddWithValue("$tokenHash", SecretUtilities.HashToken(sessionToken));
        command.Parameters.AddWithValue("$now", AuthDatabaseValues.Format(now));
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1
            ? (AuthOperationStatus.Success, csrfToken)
            : (AuthOperationStatus.NotAuthenticated, null);
    }

    public async Task<AuthOperationStatus> LogoutAsync(
        SessionContext session,
        string? csrfToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!SecretUtilities.FixedTimeTokenEquals(csrfToken, session.CsrfHash))
        {
            return AuthOperationStatus.InvalidCsrf;
        }

        using var authorityLease = await ownerConnections.AcquireAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        await using var command = connection.CreateCommand();
        command.Transaction = sqliteTransaction;
        command.CommandText = """
            UPDATE browser_sessions
            SET revoked_at = $revokedAt
            WHERE session_id = $sessionId AND revoked_at IS NULL;
            """;
        command.Parameters.AddWithValue("$revokedAt", AuthDatabaseValues.Format(now));
        command.Parameters.AddWithValue("$sessionId", session.SessionId);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        if (changed != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return AuthOperationStatus.NotAuthenticated;
        }

        await InsertAuditEventAsync(
            connection,
            sqliteTransaction,
            "owner-logout",
            "owner",
            null,
            now,
            "session-revoked",
            cancellationToken);
        // Once the authority transition is ready, request cancellation must
        // not leave a committed revocation with live sockets.
        await transaction.CommitAsync(CancellationToken.None);
        ownerConnections.CloseSession(session.SessionId);
        return AuthOperationStatus.Success;
    }

    public async Task<bool> ValidateCsrfAsync(
        SessionContext session,
        string? csrfToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!SecretUtilities.FixedTimeTokenEquals(csrfToken, session.CsrfHash))
        {
            return false;
        }

        return await IsSessionActiveAsync(session, cancellationToken);
    }

    public async Task<bool> IsSessionActiveAsync(SessionContext session, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1
            FROM browser_sessions
            WHERE session_id = $sessionId AND revoked_at IS NULL AND expires_at > $now;
            """;
        command.Parameters.AddWithValue("$sessionId", session.SessionId);
        command.Parameters.AddWithValue("$now", AuthDatabaseValues.Format(timeProvider.GetUtcNow()));
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task PruneExpiredSessionsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM browser_sessions WHERE expires_at <= $now OR revoked_at IS NOT NULL;";
        command.Parameters.AddWithValue("$now", AuthDatabaseValues.Format(timeProvider.GetUtcNow()));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private bool IsValidPassword(string? password) =>
        password is not null &&
        password.Length >= options.MinimumPasswordLength &&
        password.Length <= options.MaximumPasswordLength;

    private SessionTicket CreateSession(DateTimeOffset now)
    {
        var sessionId = Guid.NewGuid();
        var token = SecretUtilities.CreateOpaqueToken(sessionId);
        var csrfToken = SecretUtilities.DeriveSessionCsrf(token);
        return new SessionTicket(token, csrfToken, now.Add(options.SessionLifetime));
    }

    private static string NormalizeThrottleKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "login:global";
        }

        var trimmed = key.Trim();
        return trimmed.Length <= 200 ? trimmed : trimmed[..200];
    }

    private static async Task<bool> IsConfiguredAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM owner_account WHERE singleton_id = 1);";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 1;
    }

    private static async Task<string?> ReadOwnerPasswordHashAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT password_hash FROM owner_account WHERE singleton_id = 1;";
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static async Task InsertSessionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SessionTicket session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!SecretUtilities.TryGetIdentifier(session.Token, out var sessionId))
        {
            throw new InvalidOperationException("Generated session token has an invalid identifier.");
        }

        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO browser_sessions
                (session_id, token_hash, csrf_hash, created_at, expires_at, revoked_at, last_seen_at)
            VALUES ($sessionId, $tokenHash, $csrfHash, $createdAt, $expiresAt, NULL, $lastSeenAt);
            """,
            cancellationToken,
            ("$sessionId", sessionId.ToString("D")),
            ("$tokenHash", SecretUtilities.HashToken(session.Token)),
            ("$csrfHash", SecretUtilities.HashToken(session.CsrfToken)),
            ("$createdAt", AuthDatabaseValues.Format(now)),
            ("$expiresAt", AuthDatabaseValues.Format(session.ExpiresAt)),
            ("$lastSeenAt", AuthDatabaseValues.Format(now)));
    }

    private async Task<DateTimeOffset?> RecordThrottleFailureAsync(
        SqliteConnection connection,
        string throttleKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        var current = await ReadThrottleAsync(connection, sqliteTransaction, throttleKey, cancellationToken);
        var windowStarted = current.WindowStartedAt is null || now - current.WindowStartedAt >= options.LoginThrottleWindow
            ? now
            : current.WindowStartedAt.Value;
        var failureCount = current.WindowStartedAt is null || now - current.WindowStartedAt >= options.LoginThrottleWindow
            ? 1
            : current.FailureCount + 1;
        DateTimeOffset? blockedUntil = failureCount >= options.LoginThrottleFailureLimit
            ? now.Add(options.LoginThrottleBlock)
            : null;

        await ExecuteAsync(
            connection,
            sqliteTransaction,
            """
            INSERT INTO auth_throttles (throttle_key, failure_count, window_started_at, blocked_until)
            VALUES ($key, $failureCount, $windowStarted, $blockedUntil)
            ON CONFLICT(throttle_key) DO UPDATE SET
                failure_count = excluded.failure_count,
                window_started_at = excluded.window_started_at,
                blocked_until = excluded.blocked_until;
            """,
            cancellationToken,
            ("$key", throttleKey),
            ("$failureCount", failureCount),
            ("$windowStarted", AuthDatabaseValues.Format(windowStarted)),
            ("$blockedUntil", blockedUntil is null ? DBNull.Value : AuthDatabaseValues.Format(blockedUntil.Value)));
        await transaction.CommitAsync(cancellationToken);
        return blockedUntil;
    }

    private static async Task<ThrottleState> ReadThrottleAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string throttleKey,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT failure_count, window_started_at, blocked_until
            FROM auth_throttles
            WHERE throttle_key = $key;
            """;
        command.Parameters.AddWithValue("$key", throttleKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new ThrottleState(0, null, null);
        }

        var windowStarted = AuthDatabaseValues.TryParseDateTimeOffset(reader[1], out var parsedWindow)
            ? parsedWindow
            : (DateTimeOffset?)null;
        var blocked = reader[2] is not DBNull && AuthDatabaseValues.TryParseDateTimeOffset(reader[2], out var parsedBlocked)
            ? parsedBlocked
            : (DateTimeOffset?)null;
        return new ThrottleState(reader.GetInt32(0), windowStarted, blocked);
    }

    private static async Task DeleteThrottleAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string throttleKey,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            "DELETE FROM auth_throttles WHERE throttle_key = $key;",
            cancellationToken,
            ("$key", throttleKey));
    }

    private async Task InsertAuditEventAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventType,
        string actorType,
        Guid? deviceId,
        DateTimeOffset now,
        string detail,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO audit_events (event_type, actor_type, device_id, created_at, detail)
            VALUES ($eventType, $actorType, $deviceId, $createdAt, $detail);
            """,
            cancellationToken,
            ("$eventType", eventType),
            ("$actorType", actorType),
            ("$deviceId", deviceId is null ? DBNull.Value : deviceId.Value.ToString("D")),
            ("$createdAt", AuthDatabaseValues.Format(now)),
            ("$detail", detail.Length <= 512 ? detail : detail[..512]));

        await ExecuteAsync(
            connection,
            transaction,
            """
            DELETE FROM audit_events
            WHERE event_id NOT IN (
                SELECT event_id FROM audit_events ORDER BY event_id DESC LIMIT $retention
            );
            """,
            cancellationToken,
            ("$retention", options.AuditRetentionLimit));
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string commandText,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record ThrottleState(
        int FailureCount,
        DateTimeOffset? WindowStartedAt,
        DateTimeOffset? BlockedUntil);
}
