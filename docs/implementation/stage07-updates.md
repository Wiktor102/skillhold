# Client updates

The Devices page queues trusted client releases for selected computers. Only the
owner session can create or cancel jobs. Device credentials can claim and report
their own jobs. A queued job remains queued while the client is offline. Cancel
works before claim; a claimed replacement completes or rolls back locally.

## Operator setup

Configure these server settings through its environment or protected configuration:

| Setting                              | Value                                                             |
| ------------------------------------ | ----------------------------------------------------------------- |
| `Skillhold:Updates:CatalogRoot`      | Local directory containing one subdirectory per published version |
| `Skillhold:Updates:PublicKeyPath`    | Protected RSA public-key PEM file, at least 3072 bits             |
| `Skillhold:Updates:ReleaseOrigin`    | Operator-controlled HTTPS directory serving versioned artifacts   |
| `Skillhold:Updates:AllowDevelopment` | Fixture opt-in; only accepted in the Development environment      |

Each catalog version directory contains the exact signed `release.json` and its
base64 RSA-PSS/SHA-256 signature in `release.sig`. Publish each artifact at
`ReleaseOrigin/VERSION/FILENAME`. The server reads at most 50 releases, rejects
unsigned or invalid entries and binds job identity to the manifest's SHA-256.
The signing-key identity is the SHA-256 of its SubjectPublicKeyInfo DER bytes.
No owner API accepts a download URL, command or replacement trust key.

The client installer pins its own public key and release origin in protected
installation-account-owned configuration. A server's catalog key does not change that client
pin. The helper follows up to five redirects, because GitHub Releases answers
every download with one. It accepts files from GitHub only when they
come from `githubusercontent.com`, and from any other origin only when they come from
the same host. The helper rejects incorrect signatures, sizes, hashes, OS,
architecture and protocol before stopping the client. Signed package
`version.json` also declares `clientStateSchema: 1` and
`rollbackReadableSchema: 1`. Both must match this helper's supported state
generation. A release that requires a new or destructive local migration needs
an operator-managed helper/client upgrade.

Stage 06 clients cannot accept update jobs or emit the new health marker. To
bootstrap Stage 07, stop and uninstall the old client through its owned installer,
preserving its data, then install the signed Stage 07 package with the same
config and data roots. Verify enrollment and queued edits after restart. The
old installer intentionally refuses an in-place version change. Do this once
before using dashboard updates. Ordinary development foreground clients remain
ineligible until they have a valid installed update configuration.

## Trust changes and downgrade policy

Production private keys stay outside Git. The manual `prepare-release.yml`
workflow uses disposable development keys by default. Its production option
requires the protected `release-signing` environment, secret
`SKILLHOLD_RELEASE_PRIVATE_KEY_PEM` and variable
`SKILLHOLD_RELEASE_PUBLIC_KEY_PEM`. It produces downloadable signed artifacts
and never creates a GitHub release or uploads to a production origin.

For rotation, distribute and verify the new client pin through an operator
upgrade, change the server's configured public key, then add manifests signed
by that key. For revocation, remove the compromised key from server and client
configuration and withdraw affected catalog entries. There is one active key,
with no automatic overlap or downloaded key replacement. Unclaimed jobs fail
trust revalidation when the server pin or origin changes. Already claimed jobs
retain their signed envelope and can finish offline under the client's pin;
remote revocation cannot recall those bytes from a disconnected device.

Automatic updates require a strictly newer semantic version. Downgrades, equal
versions and unsupported version syntax fail. Rollback may return to the
recorded previous installation after a failed start. Keep previous release
directories until the operator has checked data compatibility and recovery.
The stable helper stays outside version directories. After a Linux update has
finished, the new client replaces the helper with the one from its own verified
release. It first checks that the new helper runs, and leaves the old one in
place if it does not. A verified installer operation also replaces the helper
when no update is pending. Uninstall removes its
owned recovery registration and update configuration but preserves its files.
Finish or recover a pending update before uninstalling. Pending requests,
nonterminal journals and unreadable update state block cleanup so the recovery
registration, configuration and binaries remain available.

## Recovery and health

| State          | Durable behavior                                                                                     |
| -------------- | ---------------------------------------------------------------------------------------------------- |
| `queued`       | Server stores target and exact signed envelope; cancellation is permitted                            |
| `downloading`  | Device claims once; helper holds one updater lock and retries an interrupted download three times    |
| `verifying`    | Exact archive bytes must match the signed size and hash                                              |
| `staged`       | Complete validated files occupy a separate version directory                                         |
| `quiescing`    | Client stops at a synchronization boundary; config, edits and outbox stay in their existing roots    |
| `restarting`   | Helper switches the version pointer and starts the owned client lifecycle                            |
| `healthy`      | New process has opened durable state and emitted the job, actual version, PID and fresh health nonce |
| `rolling-back` | Helper restores the previous pointer and restarts the previous client                                |
| `rolled-back`  | Previous process confirms local health; both version directories remain available                    |
| `failed`       | Verification/staging failed or bounded rollback recovery failed; diagnostics identify the phase      |
| `cancelled`    | The queued job cannot be claimed later                                                               |

Every local checkpoint has an immutable report file. The client uploads reports
in sequence and persists acknowledgements, so a lost response replays exactly
and network loss cannot skip phases. Server health acknowledgement requires the
requested actual version and local health. Rollback acknowledgement requires
the original version recorded when the device first claimed the job.

Local health runs after durable state initialization and before HTTP
reconciliation. A disconnected healthy process keeps running and reports when
the server returns. A missing/dead/wrong-version process reaches a configurable
health deadline, 60 seconds by default, and rolls back. Rollback has at most
three attempts before reporting failure and retaining the previous pointer.

Linux uses a separate enabled `skillhold-updater.service` pointing to the
stable helper. Its recorded lifecycle selects the user manager or, for an
explicit root companion, the system manager. Root units must retain `User=root`,
the recorded home, root ownership and boot startup; mismatches block updates.
The helper remains independent when it stops the agent, and its registration can
start without a working current agent binary. Windows updates its
[native package](../../install/windows/README.md) instead of switching version directories. Lifecycle operations verify owned registrations before
changing them. Fixture process mode and interruption hooks require explicit
fixture configuration and are absent from production installer configuration.

The client sync schema is unchanged in Stage 07. Update JSON journals and
checkpoints do not migrate the sync database. The helper retains old binaries
and never replaces config, credentials, shared working folders, local-only
folders, the outbox, notification database or tray preferences with a backup.
Those roots must also remain covered by the operator's backup policy.

## Server upgrades

Dashboard updates affect clients. Back up SQLite and revision storage together,
stop the server, install a compatible signed server package and run the new
server migrations before rolling out clients. Keep the previous server binary
and the consistent pre-upgrade backup. Server rollback requires checking schema
compatibility or restoring that backup; it is not an automatic client rollback.
Do not advertise client protocols the running server cannot serve.
