using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Realtime;

namespace Skillhold.Server.Devices;

/// <summary>
/// Owns enrollment and device authority state. It stores only SHA-256
/// verifiers for the random bearer values generated here. The random values
/// are returned once to the enrolling client and never written to logs.
/// </summary>
public sealed class DeviceAuthorityService
{
    private readonly DeviceAuthorityOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly DeviceConnectionRegistry _connections;
    private readonly IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> _hubContext;
    private readonly ILogger<DeviceAuthorityService> _logger;

    private static readonly Action<ILogger, Exception?> LogAuthorityEventFailure = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(30, "AuthorityEventFailure"),
        "A device authority event could not be delivered before connection invalidation.");

    public DeviceAuthorityService(
        DeviceAuthorityOptions options,
        TimeProvider timeProvider,
        DeviceConnectionRegistry connections,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hubContext,
        ILogger<DeviceAuthorityService> logger)
    {
        _options = options;
        _timeProvider = timeProvider;
        _connections = connections;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<BeginPairingResponse> BeginPairingAsync(
        BeginPairingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = DeviceAuthorityInput.ValidateName(request.Name);
        var platform = DeviceAuthorityInput.ValidatePlatform(request.Platform);
        var agentVersion = DeviceAuthorityInput.ValidateAgentVersion(request.AgentVersion);
        var protocol = DeviceAuthorityInput.ValidateProtocol(request.Protocol);
        var capabilities = DeviceAuthorityInput.ValidateCapabilities(request.Capabilities);
        var negotiatedProtocol = DeviceProtocolNegotiator.Negotiate(protocol, _options);
        var pairingId = Guid.NewGuid();
        var pendingSecret = DeviceAuthoritySecurity.CreateBearerSecret();
        var pendingSecretHash = DeviceAuthoritySecurity.HashSecret(pendingSecret);
        var displayCode = DeviceAuthoritySecurity.CreateDisplayCode();
        var now = UtcNow();
        var expiresAt = now.Add(_options.PendingPairingLifetime);

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await ExpirePendingPairingsAsync(connection, transaction, now, cancellationToken);
        await DeleteTerminalPairingsAsync(connection, transaction, cancellationToken);
        var countCommand = connection.CreateCommand();
        countCommand.Transaction = transaction;
        countCommand.CommandText = "SELECT COUNT(*) FROM pending_pairings WHERE state IN ('pending', 'approved');";
        var pendingCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        await countCommand.DisposeAsync();
        if (pendingCount >= _options.MaxPendingPairings)
        {
            throw new DeviceAuthorityException(
                StatusCodes.Status429TooManyRequests,
                "too_many_pending_pairings",
                "Too many pairing requests are waiting for approval.");
        }

        var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO pending_pairings (
                pairing_id, pending_secret_hash, display_code, device_name, platform, agent_version,
                protocol_minimum, protocol_maximum, negotiated_protocol, capabilities_json, state,
                created_at, expires_at, decided_at, claimed_at, device_id)
            VALUES (
                $pairingId, $secretHash, $displayCode, $name, $platform, $agentVersion,
                $protocolMinimum, $protocolMaximum, $negotiatedProtocol, $capabilitiesJson, 'pending',
                $createdAt, $expiresAt, NULL, NULL, NULL);
            """;
        AddText(insert, "$pairingId", pairingId.ToString("D"));
        AddBlob(insert, "$secretHash", pendingSecretHash);
        AddText(insert, "$displayCode", displayCode);
        AddText(insert, "$name", name);
        AddText(insert, "$platform", platform);
        AddText(insert, "$agentVersion", agentVersion);
        AddInt(insert, "$protocolMinimum", protocol.Minimum);
        AddInt(insert, "$protocolMaximum", protocol.Maximum);
        AddInt(insert, "$negotiatedProtocol", negotiatedProtocol);
        AddText(insert, "$capabilitiesJson", DeviceAuthoritySecurity.SerializeCapabilities(capabilities));
        AddText(insert, "$createdAt", DeviceAuthorityTime.Format(now));
        AddText(insert, "$expiresAt", DeviceAuthorityTime.Format(expiresAt));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await insert.DisposeAsync();
        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();

        return new BeginPairingResponse(pairingId, pendingSecret, displayCode, expiresAt, negotiatedProtocol);
    }

    internal async Task<AuthenticatedPendingPairing?> AuthenticatePendingAsync(
        string? pendingSecret,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pendingSecret) || pendingSecret.Length > 512)
        {
            return null;
        }

        var hash = DeviceAuthoritySecurity.HashSecret(pendingSecret);
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pairing_id, negotiated_protocol, expires_at
            FROM pending_pairings
            WHERE pending_secret_hash = $secretHash
              AND state IN ('pending', 'approved');
            """;
        AddBlob(command, "$secretHash", hash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var expiresAt = DeviceAuthorityTime.Parse(reader.GetString(2));
        if (expiresAt <= now)
        {
            return null;
        }

        return new AuthenticatedPendingPairing(
            ParseGuid(reader.GetString(0), "pairing_id"),
            reader.GetInt32(1),
            hash);
    }

    public async Task<PairingStatusResponse> GetPairingStatusAsync(
        Guid pairingId,
        CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await ExpirePendingPairingsAsync(connection, null, now, cancellationToken);

        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pairing_id, state, expires_at, device_id
            FROM pending_pairings
            WHERE pairing_id = $pairingId;
            """;
        AddText(command, "$pairingId", pairingId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new DeviceAuthorityException(StatusCodes.Status404NotFound, "pairing_not_found", "The pairing request was not found.");
        }

        return new PairingStatusResponse(
            ParseGuid(reader.GetString(0), "pairing_id"),
            reader.GetString(1),
            DeviceAuthorityTime.Parse(reader.GetString(2)),
            ReadNullableGuid(reader, 3));
    }

    public async Task<PairingDecisionOutcome> DecidePairingAsync(
        Guid pairingId,
        bool approve,
        CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await ExpirePendingPairingsAsync(connection, transaction, now, cancellationToken);

        var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT state, expires_at FROM pending_pairings WHERE pairing_id = $pairingId;";
        AddText(read, "$pairingId", pairingId.ToString("D"));
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return PairingDecisionOutcome.NotFound;
        }

        var state = reader.GetString(0);
        var expiresAt = DeviceAuthorityTime.Parse(reader.GetString(1));
        await reader.DisposeAsync();
        await read.DisposeAsync();

        if (!state.Equals("pending", StringComparison.Ordinal))
        {
            return state.Equals("expired", StringComparison.Ordinal)
                ? PairingDecisionOutcome.Expired
                : PairingDecisionOutcome.AlreadyDecided;
        }

        if (expiresAt <= now)
        {
            return PairingDecisionOutcome.Expired;
        }

        var nextState = approve ? "approved" : "rejected";
        var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE pending_pairings
            SET state = $state, decided_at = $decidedAt
            WHERE pairing_id = $pairingId AND state = 'pending' AND expires_at > $now;
            """;
        AddText(update, "$state", nextState);
        AddText(update, "$decidedAt", DeviceAuthorityTime.Format(now));
        AddText(update, "$pairingId", pairingId.ToString("D"));
        AddText(update, "$now", DeviceAuthorityTime.Format(now));
        var changed = await update.ExecuteNonQueryAsync(cancellationToken);
        await update.DisposeAsync();
        if (changed != 1)
        {
            return PairingDecisionOutcome.AlreadyDecided;
        }

        await InsertAuditAsync(
            connection,
            transaction,
            approve ? "pairing-approved" : "pairing-rejected",
            "owner",
            null,
            approve ? "Pairing approved." : "Pairing rejected.",
            now,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();
        return approve ? PairingDecisionOutcome.Approved : PairingDecisionOutcome.Rejected;
    }

    public async Task<ClaimPairingResponse> ClaimPairingAsync(
        Guid pairingId,
        byte[] pendingSecretHash,
        CancellationToken cancellationToken = default)
    {
        if (pendingSecretHash is null || pendingSecretHash.Length != 32)
        {
            throw new DeviceAuthorityException(StatusCodes.Status409Conflict, "pairing_unavailable", "The pairing request is no longer claimable.");
        }

        var now = UtcNow();
        var deviceId = Guid.NewGuid();
        var credentialId = Guid.NewGuid();
        var credential = DeviceAuthoritySecurity.CreateBearerSecret();
        var credentialHash = DeviceAuthoritySecurity.HashSecret(credential);
        var credentialExpiresAt = now.Add(_options.DeviceCredentialLifetime);

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var claim = connection.CreateCommand();
        claim.Transaction = transaction;
        claim.CommandText = """
            UPDATE pending_pairings
            SET state = 'claimed', claimed_at = $claimedAt, device_id = $deviceId
            WHERE pairing_id = $pairingId
              AND pending_secret_hash = $secretHash
              AND state = 'approved'
              AND expires_at > $now;
            """;
        AddText(claim, "$claimedAt", DeviceAuthorityTime.Format(now));
        AddText(claim, "$deviceId", deviceId.ToString("D"));
        AddText(claim, "$pairingId", pairingId.ToString("D"));
        AddBlob(claim, "$secretHash", pendingSecretHash);
        AddText(claim, "$now", DeviceAuthorityTime.Format(now));
        var claimed = await claim.ExecuteNonQueryAsync(cancellationToken);
        await claim.DisposeAsync();
        if (claimed != 1)
        {
            await MarkPairingExpiredAsync(connection, transaction, pairingId, now, cancellationToken);
            throw new DeviceAuthorityException(StatusCodes.Status409Conflict, "pairing_unavailable", "The pairing request is no longer claimable.");
        }

        var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = """
            SELECT device_name, platform, agent_version, negotiated_protocol, capabilities_json
            FROM pending_pairings
            WHERE pairing_id = $pairingId AND state = 'claimed' AND device_id = $deviceId;
            """;
        AddText(read, "$pairingId", pairingId.ToString("D"));
        AddText(read, "$deviceId", deviceId.ToString("D"));
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new DeviceAuthorityException(StatusCodes.Status409Conflict, "pairing_unavailable", "The pairing request is no longer claimable.");
        }

        var deviceName = reader.GetString(0);
        var platform = reader.GetString(1);
        var agentVersion = reader.GetString(2);
        var negotiatedProtocol = reader.GetInt32(3);
        var capabilitiesJson = reader.GetString(4);
        await reader.DisposeAsync();
        await read.DisposeAsync();

        var insertDevice = connection.CreateCommand();
        insertDevice.Transaction = transaction;
        insertDevice.CommandText = """
            INSERT INTO devices (
                device_id, device_name, platform, agent_version, negotiated_protocol,
                capabilities_json, status, created_at, last_seen_at, revoked_at)
            VALUES (
                $deviceId, $deviceName, $platform, $agentVersion, $negotiatedProtocol,
                $capabilitiesJson, 'offline', $createdAt, NULL, NULL);
            """;
        AddText(insertDevice, "$deviceId", deviceId.ToString("D"));
        AddText(insertDevice, "$deviceName", deviceName);
        AddText(insertDevice, "$platform", platform);
        AddText(insertDevice, "$agentVersion", agentVersion);
        AddInt(insertDevice, "$negotiatedProtocol", negotiatedProtocol);
        AddText(insertDevice, "$capabilitiesJson", capabilitiesJson);
        AddText(insertDevice, "$createdAt", DeviceAuthorityTime.Format(now));
        await insertDevice.ExecuteNonQueryAsync(cancellationToken);
        await insertDevice.DisposeAsync();

        var insertCredential = connection.CreateCommand();
        insertCredential.Transaction = transaction;
        insertCredential.CommandText = """
            INSERT INTO device_credentials (
                credential_id, device_id, secret_hash, created_at, expires_at,
                last_used_at, revoked_at, replaced_by_id)
            VALUES (
                $credentialId, $deviceId, $secretHash, $createdAt, $expiresAt,
                NULL, NULL, NULL);
            """;
        AddText(insertCredential, "$credentialId", credentialId.ToString("D"));
        AddText(insertCredential, "$deviceId", deviceId.ToString("D"));
        AddBlob(insertCredential, "$secretHash", credentialHash);
        AddText(insertCredential, "$createdAt", DeviceAuthorityTime.Format(now));
        AddText(insertCredential, "$expiresAt", DeviceAuthorityTime.Format(credentialExpiresAt));
        await insertCredential.ExecuteNonQueryAsync(cancellationToken);
        await insertCredential.DisposeAsync();

        await InsertAuditAsync(
            connection,
            transaction,
            "device-paired",
            "device",
            deviceId,
            "Device claimed an approved pairing.",
            now,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();

        return new ClaimPairingResponse(deviceId, credential, credentialExpiresAt, negotiatedProtocol);
    }

    internal async Task<AuthenticatedDevice?> AuthenticateDeviceCredentialAsync(
        string? credential,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(credential) || credential.Length > 512)
        {
            return null;
        }

        var hash = DeviceAuthoritySecurity.HashSecret(credential);
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.credential_id, c.device_id, c.expires_at, d.revoked_at, d.negotiated_protocol
            FROM device_credentials AS c
            INNER JOIN devices AS d ON d.device_id = c.device_id
            WHERE c.secret_hash = $secretHash
              AND c.revoked_at IS NULL
              AND d.revoked_at IS NULL;
            """;
        AddBlob(command, "$secretHash", hash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var expiresAt = DeviceAuthorityTime.Parse(reader.GetString(2));
        if (expiresAt <= now || !reader.IsDBNull(3))
        {
            return null;
        }

        var credentialId = ParseGuid(reader.GetString(0), "credential_id");
        var deviceId = ParseGuid(reader.GetString(1), "device_id");
        var protocol = reader.GetInt32(4);
        if (!DeviceProtocolNegotiator.IsSupported(protocol, _options))
        {
            return null;
        }

        await reader.DisposeAsync();
        await command.DisposeAsync();
        var lastUsed = connection.CreateCommand();
        lastUsed.CommandText = """
            UPDATE device_credentials
            SET last_used_at = $lastUsedAt
            WHERE credential_id = $credentialId AND revoked_at IS NULL AND expires_at > $now;
            """;
        AddText(lastUsed, "$lastUsedAt", DeviceAuthorityTime.Format(now));
        AddText(lastUsed, "$credentialId", credentialId.ToString("D"));
        AddText(lastUsed, "$now", DeviceAuthorityTime.Format(now));
        await lastUsed.ExecuteNonQueryAsync(cancellationToken);
        await lastUsed.DisposeAsync();
        return new AuthenticatedDevice(deviceId, credentialId, protocol);
    }

    public async Task<bool> IsCredentialActiveAsync(
        Guid deviceId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM device_credentials AS c
            INNER JOIN devices AS d ON d.device_id = c.device_id
            WHERE c.credential_id = $credentialId
              AND c.device_id = $deviceId
              AND c.revoked_at IS NULL
              AND c.expires_at > $now
              AND d.revoked_at IS NULL;
            """;
        AddText(command, "$credentialId", credentialId.ToString("D"));
        AddText(command, "$deviceId", deviceId.ToString("D"));
        AddText(command, "$now", DeviceAuthorityTime.Format(now));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 1;
    }

    public async Task<HeartbeatResponse> HeartbeatAsync(
        Guid deviceId,
        Guid credentialId,
        HeartbeatRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var agentVersion = DeviceAuthorityInput.ValidateAgentVersion(request.AgentVersion);
        var protocol = DeviceAuthorityInput.ValidateProtocol(request.Protocol);
        var capabilities = DeviceAuthorityInput.ValidateCapabilities(request.Capabilities);
        var status = DeviceAuthorityInput.ValidateStatus(request.Status);
        var negotiatedProtocol = DeviceProtocolNegotiator.Negotiate(protocol, _options);
        var now = UtcNow();

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var credentialUpdate = connection.CreateCommand();
        credentialUpdate.Transaction = transaction;
        credentialUpdate.CommandText = """
            UPDATE device_credentials
            SET last_used_at = $lastUsedAt
            WHERE credential_id = $credentialId AND device_id = $deviceId
              AND revoked_at IS NULL AND expires_at > $now;
            """;
        AddText(credentialUpdate, "$lastUsedAt", DeviceAuthorityTime.Format(now));
        AddText(credentialUpdate, "$credentialId", credentialId.ToString("D"));
        AddText(credentialUpdate, "$deviceId", deviceId.ToString("D"));
        AddText(credentialUpdate, "$now", DeviceAuthorityTime.Format(now));
        var credentialChanged = await credentialUpdate.ExecuteNonQueryAsync(cancellationToken);
        await credentialUpdate.DisposeAsync();
        if (credentialChanged != 1)
        {
            throw UnauthorizedDevice();
        }

        var deviceUpdate = connection.CreateCommand();
        deviceUpdate.Transaction = transaction;
        deviceUpdate.CommandText = """
            UPDATE devices
            SET agent_version = $agentVersion,
                negotiated_protocol = $negotiatedProtocol,
                capabilities_json = $capabilitiesJson,
                status = $status,
                last_seen_at = $lastSeenAt
            WHERE device_id = $deviceId AND revoked_at IS NULL;
            """;
        AddText(deviceUpdate, "$agentVersion", agentVersion);
        AddInt(deviceUpdate, "$negotiatedProtocol", negotiatedProtocol);
        AddText(deviceUpdate, "$capabilitiesJson", DeviceAuthoritySecurity.SerializeCapabilities(capabilities));
        AddText(deviceUpdate, "$status", status);
        AddText(deviceUpdate, "$lastSeenAt", DeviceAuthorityTime.Format(now));
        AddText(deviceUpdate, "$deviceId", deviceId.ToString("D"));
        var deviceChanged = await deviceUpdate.ExecuteNonQueryAsync(cancellationToken);
        await deviceUpdate.DisposeAsync();
        if (deviceChanged != 1)
        {
            throw UnauthorizedDevice();
        }

        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();
        return new HeartbeatResponse(deviceId, negotiatedProtocol, now);
    }

    public async Task<RotateCredentialResponse> RotateCredentialAsync(
        Guid deviceId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        var replacementId = Guid.NewGuid();
        var replacement = DeviceAuthoritySecurity.CreateBearerSecret();
        var replacementHash = DeviceAuthoritySecurity.HashSecret(replacement);
        var expiresAt = now.Add(_options.DeviceCredentialLifetime);

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var revoke = connection.CreateCommand();
        revoke.Transaction = transaction;
        revoke.CommandText = """
            UPDATE device_credentials
            SET revoked_at = $revokedAt, replaced_by_id = $replacementId
            WHERE credential_id = $credentialId AND device_id = $deviceId
              AND revoked_at IS NULL AND expires_at > $now;
            """;
        AddText(revoke, "$revokedAt", DeviceAuthorityTime.Format(now));
        AddText(revoke, "$replacementId", replacementId.ToString("D"));
        AddText(revoke, "$credentialId", credentialId.ToString("D"));
        AddText(revoke, "$deviceId", deviceId.ToString("D"));
        AddText(revoke, "$now", DeviceAuthorityTime.Format(now));
        var revoked = await revoke.ExecuteNonQueryAsync(cancellationToken);
        await revoke.DisposeAsync();
        if (revoked != 1)
        {
            throw UnauthorizedDevice();
        }

        var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO device_credentials (
                credential_id, device_id, secret_hash, created_at, expires_at,
                last_used_at, revoked_at, replaced_by_id)
            VALUES (
                $credentialId, $deviceId, $secretHash, $createdAt, $expiresAt,
                NULL, NULL, NULL);
            """;
        AddText(insert, "$credentialId", replacementId.ToString("D"));
        AddText(insert, "$deviceId", deviceId.ToString("D"));
        AddBlob(insert, "$secretHash", replacementHash);
        AddText(insert, "$createdAt", DeviceAuthorityTime.Format(now));
        AddText(insert, "$expiresAt", DeviceAuthorityTime.Format(expiresAt));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await insert.DisposeAsync();

        await InsertAuditAsync(
            connection,
            transaction,
            "credential-rotated",
            "device",
            deviceId,
            "Device credential rotated.",
            now,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();

        // Closing an already-authorized socket is part of the security
        // transition. Do not let a caller cancellation leave it alive.
        await _connections.CloseDeviceConnectionsAsync(deviceId, null, CancellationToken.None);
        return new RotateCredentialResponse(deviceId, replacement, expiresAt);
    }

    public async Task<DeviceListResponse> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await ExpirePendingPairingsAsync(connection, null, now, cancellationToken);

        var devices = new List<DeviceSummaryResponse>();
        var deviceCommand = connection.CreateCommand();
        deviceCommand.CommandText = """
            SELECT device_id, device_name, platform, agent_version, negotiated_protocol,
                   capabilities_json, status, created_at, last_seen_at, revoked_at
            FROM devices
            ORDER BY created_at DESC
            LIMIT $limit;
            """;
        AddInt(deviceCommand, "$limit", _options.MaxDeviceListSize);
        await using (var reader = await deviceCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                devices.Add(ReadDeviceSummary(reader));
            }
        }

        var pairings = new List<PendingPairingSummaryResponse>();
        var pairingCommand = connection.CreateCommand();
        pairingCommand.CommandText = """
            SELECT pairing_id, device_name, platform, agent_version, display_code,
                   negotiated_protocol, capabilities_json, created_at, expires_at, state
            FROM pending_pairings
            WHERE state IN ('pending', 'approved')
            ORDER BY created_at DESC
            LIMIT $limit;
            """;
        AddInt(pairingCommand, "$limit", _options.MaxDeviceListSize);
        await using (var reader = await pairingCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                pairings.Add(new PendingPairingSummaryResponse(
                    ParseGuid(reader.GetString(0), "pairing_id"),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    DeviceAuthoritySecurity.DeserializeCapabilities(reader.GetString(6)),
                    DeviceAuthorityTime.Parse(reader.GetString(7)),
                    DeviceAuthorityTime.Parse(reader.GetString(8)),
                    reader.GetString(9)));
            }
        }

        return new DeviceListResponse(devices, pairings);
    }

    public async Task<DeviceSummaryResponse> GetDeviceAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT device_id, device_name, platform, agent_version, negotiated_protocol,
                   capabilities_json, status, created_at, last_seen_at, revoked_at
            FROM devices
            WHERE device_id = $deviceId;
            """;
        AddText(command, "$deviceId", deviceId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new DeviceAuthorityException(StatusCodes.Status404NotFound, "device_not_found", "The device was not found.");
        }

        return ReadDeviceSummary(reader);
    }

    public async Task<bool> RevokeDeviceAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var exists = connection.CreateCommand();
        exists.Transaction = transaction;
        exists.CommandText = "SELECT COUNT(*) FROM devices WHERE device_id = $deviceId;";
        AddText(exists, "$deviceId", deviceId.ToString("D"));
        var deviceExists = Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 1;
        await exists.DisposeAsync();
        if (!deviceExists)
        {
            throw new DeviceAuthorityException(StatusCodes.Status404NotFound, "device_not_found", "The device was not found.");
        }

        var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE devices
            SET status = 'revoked', revoked_at = COALESCE(revoked_at, $revokedAt)
            WHERE device_id = $deviceId AND revoked_at IS NULL;
            """;
        AddText(update, "$revokedAt", DeviceAuthorityTime.Format(now));
        AddText(update, "$deviceId", deviceId.ToString("D"));
        var changed = await update.ExecuteNonQueryAsync(cancellationToken);
        await update.DisposeAsync();
        if (changed == 1)
        {
            var credentials = connection.CreateCommand();
            credentials.Transaction = transaction;
            credentials.CommandText = """
                UPDATE device_credentials
                SET revoked_at = COALESCE(revoked_at, $revokedAt)
                WHERE device_id = $deviceId AND revoked_at IS NULL;
                """;
            AddText(credentials, "$revokedAt", DeviceAuthorityTime.Format(now));
            AddText(credentials, "$deviceId", deviceId.ToString("D"));
            await credentials.ExecuteNonQueryAsync(cancellationToken);
            await credentials.DisposeAsync();

            await InsertAuditAsync(
                connection,
                transaction,
                "device-revoked",
                "owner",
                deviceId,
                "Device access revoked.",
                now,
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        await NotifyDashboardAsync();
        if (changed == 1)
        {
            var eventPayload = new DeviceAuthorityEvent(Guid.NewGuid(), "device-revoked", deviceId, now);
            try
            {
                await _hubContext.Clients
                    .Group(DeviceAuthorityHub.GetDeviceGroup(deviceId))
                    .AuthorityChanged(eventPayload);
            }
            catch (Exception exception)
            {
                LogAuthorityEventFailure(_logger, exception);
            }
            finally
            {
                // Closing an already-authorized socket is part of the security
                // transition. Do not let a caller cancellation leave it alive.
                await _connections.CloseDeviceConnectionsAsync(deviceId, eventPayload, CancellationToken.None);
            }
        }

        return changed == 1;
    }

    private async Task NotifyDashboardAsync()
    {
        try
        {
            await _hubContext.Clients.Group(DeviceAuthorityHub.OwnerGroup).DeploymentChanged(
                new DeploymentSyncPrompt(Guid.NewGuid(), 1, Guid.Empty, UtcNow()));
        }
        catch (Exception exception) { LogAuthorityEventFailure(_logger, exception); }
    }

    public async Task<AuditEventListResponse> GetAuditEventsAsync(
        int? limit,
        long? beforeEventId,
        CancellationToken cancellationToken = default)
    {
        var pageSize = Math.Clamp(limit ?? _options.MaxAuditPageSize, 1, _options.MaxAuditPageSize);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_id, event_type, actor_type, device_id, created_at, detail
            FROM audit_events
            WHERE ($beforeEventId IS NULL OR event_id < $beforeEventId)
            ORDER BY event_id DESC
            LIMIT $limit;
            """;
        AddNullableInt64(command, "$beforeEventId", beforeEventId);
        AddInt(command, "$limit", pageSize);
        var events = new List<AuditEventResponse>(pageSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(new AuditEventResponse(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                ReadNullableGuid(reader, 3),
                DeviceAuthorityTime.Parse(reader.GetString(4)),
                reader.GetString(5)));
        }

        return new AuditEventListResponse(events);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_options.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task ExpirePendingPairingsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE pending_pairings
            SET state = 'expired'
            WHERE state IN ('pending', 'approved') AND expires_at <= $now;
            """;
        AddText(command, "$now", DeviceAuthorityTime.Format(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await command.DisposeAsync();
    }

    private static async Task DeleteTerminalPairingsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM pending_pairings WHERE state IN ('rejected', 'claimed', 'expired');";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await command.DisposeAsync();
    }

    private static async Task MarkPairingExpiredAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid pairingId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE pending_pairings
            SET state = 'expired'
            WHERE pairing_id = $pairingId AND state IN ('pending', 'approved') AND expires_at <= $now;
            """;
        AddText(command, "$pairingId", pairingId.ToString("D"));
        AddText(command, "$now", DeviceAuthorityTime.Format(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await command.DisposeAsync();
    }

    private async Task InsertAuditAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventType,
        string actorType,
        Guid? deviceId,
        string detail,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO audit_events (event_type, actor_type, device_id, created_at, detail)
            VALUES ($eventType, $actorType, $deviceId, $createdAt, $detail);
            """;
        AddText(insert, "$eventType", eventType);
        AddText(insert, "$actorType", actorType);
        AddNullableText(insert, "$deviceId", deviceId?.ToString("D"));
        AddText(insert, "$createdAt", DeviceAuthorityTime.Format(now));
        AddText(insert, "$detail", detail.Length <= 500 ? detail : detail[..500]);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await insert.DisposeAsync();

        var prune = connection.CreateCommand();
        prune.Transaction = transaction;
        prune.CommandText = """
            DELETE FROM audit_events
            WHERE event_id NOT IN (
                SELECT event_id FROM audit_events ORDER BY event_id DESC LIMIT $retentionLimit);
            """;
        AddInt(prune, "$retentionLimit", _options.AuditRetentionLimit);
        await prune.ExecuteNonQueryAsync(cancellationToken);
        await prune.DisposeAsync();
    }

    private static DeviceSummaryResponse ReadDeviceSummary(SqliteDataReader reader)
    {
        var revokedAt = ReadNullableDate(reader, 9);
        return new DeviceSummaryResponse(
            ParseGuid(reader.GetString(0), "device_id"),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            revokedAt is null ? reader.GetString(6) : "revoked",
            reader.GetInt32(4),
            DeviceAuthoritySecurity.DeserializeCapabilities(reader.GetString(5)),
            DeviceAuthorityTime.Parse(reader.GetString(7)),
            ReadNullableDate(reader, 8),
            revokedAt);
    }

    private static Guid ParseGuid(string value, string field)
    {
        return Guid.TryParse(value, out var result)
            ? result
            : throw new InvalidOperationException($"The {field} value in SQLite is invalid.");
    }

    private static Guid? ReadNullableGuid(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : ParseGuid(reader.GetString(ordinal), "id");
    }

    private static DateTimeOffset? ReadNullableDate(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : DeviceAuthorityTime.Parse(reader.GetString(ordinal));
    }

    private DateTimeOffset UtcNow()
    {
        return _timeProvider.GetUtcNow().ToUniversalTime();
    }

    private static DeviceAuthorityException UnauthorizedDevice()
    {
        return new DeviceAuthorityException(StatusCodes.Status401Unauthorized, "device_unauthorized", "The device credential is invalid, expired, or revoked.");
    }

    private static void AddText(SqliteCommand command, string name, string value)
    {
        command.Parameters.Add(name, SqliteType.Text).Value = value;
    }

    private static void AddNullableText(SqliteCommand command, string name, string? value)
    {
        command.Parameters.Add(name, SqliteType.Text).Value = value is null ? DBNull.Value : value;
    }

    private static void AddBlob(SqliteCommand command, string name, byte[] value)
    {
        command.Parameters.Add(name, SqliteType.Blob).Value = value;
    }

    private static void AddInt(SqliteCommand command, string name, int value)
    {
        command.Parameters.Add(name, SqliteType.Integer).Value = value;
    }

    private static void AddNullableInt64(SqliteCommand command, string name, long? value)
    {
        command.Parameters.Add(name, SqliteType.Integer).Value = value.HasValue ? value.Value : DBNull.Value;
    }
}
