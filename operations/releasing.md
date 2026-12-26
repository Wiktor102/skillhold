# Publishing a release

GitHub Releases distributes companion installers and signed metadata. GHCR distributes the server image. The running server remains the live sync authority. Publishing, production deployment and real-device enrollment each require explicit owner authorization; a dry run grants none of them.

## Prepare a candidate

Choose a reviewed clean source commit and the authoritative product version in `VERSION`. Follow [product versioning](../docs/implementation/versioning.md), including the Windows numeric mapping. For a stable version, include the validated RC and evidence arguments shown below even in a dry run. Create the matching `vVERSION` tag through the normal reviewed source process. The release command requires that tag to exist and point at the clean selected commit. Never reuse a version for changed bytes.

From that checkout, run:

```sh
pnpm release --dry-run
```

This validates local source/version/tag inputs and prints the intended workflow dispatch without publishing. It requires neither native Windows signing tools nor a local image builder. Resolve every reported mismatch before continuing. Use the pinned Node/pnpm versions, Git and Python 3.11 or newer. Dispatch also needs GitHub CLI authenticated with Actions write and contents read access. The workflow file must be on the default branch and the reviewed tag must be on GitHub.

After explicit authorization to publish a candidate:

```sh
pnpm release --dispatch
```

The command starts `.github/workflows/publish-release.yml` for the selected tag. Check the run in Actions under **Publish verified release**. Match the tag and commit to the command output before approving a job. A cancelled, pending or failed job leaves publication unconfirmed. A dispatched run is not proof of success. Do not retry failed publication blindly.

## Configure production trust

Configure required reviewers and restrict deployment to protected release tags in all three environments before the first run. `release-signing` holds private keys, `release-stable` gates stable signing on reviewed candidate evidence, and `release-publishing` approves the final GitHub and GHCR writes. Limit release-tag creation to release managers and disallow tag movement. Give this repository access to the GHCR package and ensure the package is public for anonymous pulls. Keep the workflow as the sole writer to the versioned tags. Give the workflow only repository content write permission for Releases and package write permission for GHCR, plus read access needed to check out source. Restrict signing credentials to signing jobs and keep them out of logs, caches and uploaded artifacts.

Set these environment secrets:

- `SKILLHOLD_RELEASE_PRIVATE_KEY_PEM`: production RSA manifest-signing private key.
- `SKILLHOLD_WINDOWS_SIGNING_PFX_BASE64`: password-protected Windows signing PFX with exactly one private signing key.
- `SKILLHOLD_WINDOWS_SIGNING_PFX_PASSWORD`: PFX password.

Set these public variables at repository scope, or consistently in both `release-signing` and `release-publishing` environments:

- `SKILLHOLD_RELEASE_PUBLIC_KEY_PEM`: matching RSA public key, independently pinned by production installers/companions.
- `SKILLHOLD_WINDOWS_PUBLISHER`: exact certificate subject beginning `CN=`, without Development identity.
- `SKILLHOLD_WINDOWS_RELEASE_ORIGIN`: `https://github.com/Wiktor102/skillhold/releases/download`.
- `SKILLHOLD_WINDOWS_CERT_SHA256`: 64 hexadecimal characters identifying the SHA256 hash of the signing certificate's DER bytes. This explicitly pins the approved certificate, including a deliberately self-signed certificate.

For a self-signed MSIX use a dedicated code-signing leaf, for example `CN=Skillhold`. Use the same publisher for upgrades. Export a password-protected PFX only through the approved secret provisioning process. Keep the separate RSA manifest key at 3072 bits or larger. The release manifest signature and Windows MSIX signature are separate trust requirements. Production must reject development keys, identities and versions. The workflow exports only the public Windows certificate as `Skillhold.cer`; a private PFX is never a release asset. Share its expected SHA256 fingerprint and publisher independently with recipients. A certificate downloaded beside an installer does not establish trust. For a self-signed publisher, verify the independent fingerprint before deliberately trusting the certificate in Windows Trusted People. Never instruct recipients to disable signature checks.

Plan key rotation before changing either key: retain the old trusted key long enough to deliver an authenticated replacement, update all independent pins and signing configuration, and test old/new client behavior. For compromise, stop publication and enrollment, revoke affected trust, communicate the incident through a trusted channel and issue a new version. Removing an asset alone does not revoke already installed trust.

## Verify the published candidate

Download the eight assets to an empty directory. From a clean checkout of the matching tag, provide the independent public pins as `VERIFY_KEY`, `WINDOWS_PUBLISHER` and `WINDOWS_CERT_SHA256`. With the pinned .NET SDK installed, run the same inventory check as CI.

```sh
python3 scripts/verify-release.py /path/to/assets "$(git rev-parse HEAD)"
```

On Windows check the public certificate with `Get-FileHash .\Skillhold.cer -Algorithm SHA256`. After comparing with the independent fingerprint, use the Windows certificate import wizard for **Local Machine → Trusted People**. Confirm that Windows verifies the installer signature and shows the expected publisher. See [Microsoft’s package signing guide](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing).

For the latest stable Linux installer, fetch just the bootstrap through the latest link. It contains the selected version and fetches the manifest, signature and archive from that tag. Use the dashboard command for an explicit version.

```sh
curl -fsSL --proto '=https' https://github.com/Wiktor102/skillhold/releases/latest/download/install.sh -o install.sh &&
  sh install.sh --pair --server https://skills.example.invalid
```

An `rc` version produces a GitHub prerelease and must remain excluded from automatic stable selection. Verify the complete release inventory: standalone `install.sh`, Linux companion archive, Linux server archive, Windows x64 MSIX with the WinUI companion, `Skillhold.cer`, signed `release.json` and `release.sig`, public release verification key and operator release notes. Confirm artifact hashes, signatures, source/version/protocol metadata, and the matching `ghcr.io/wiktor102/skillhold-server:VERSION` image and labels.

Use disposable hosts to install from the immutable `https://github.com/Wiktor102/skillhold/releases/download/vVERSION/` layout. Test pairing, sync and signed replacement/rollback with pending edits preserved. Windows 11 desktop acceptance must cover pairing/status/preferences, Start at sign-in, notifications/cold activation, native update and locked-file recovery. Linux systemd acceptance must cover user lingering and explicitly opted-in root scope. Container acceptance must cover deployment behind HTTPS, persistent storage, recreation, backup/restore and companion access. Artifact creation or CI compilation does not close these native gates.

The production Devices dialog pins installation to the running server version, obtains the pairing server address from the browser origin and downloads directly from GitHub. It does not require the API to mirror public release assets. Development continues to use locally built API downloads. Check both flows, including a public server with no local catalog.

Record the candidate tag, source commit, workflow URL, image digest, signed inventory and native/Docker evidence in the [release checklist](release-checklist.md). Carry every unresolved Stage 08, 10, 10A and 11 gate forward.

## Promote to stable

Validate a release candidate through native installation, pairing/update and Docker deployment first. Review the stable source diff and repeat affected checks. From the clean stable tag, dry-run, then obtain explicit publication authorization before dispatching:

```sh
pnpm release --dry-run --validated-rc v0.8.0-rc.1 --rc-evidence https://example.invalid/release-evidence
pnpm release --dispatch --validated-rc v0.8.0-rc.1 --rc-evidence https://example.invalid/release-evidence
```

Replace the illustrative tag and evidence URL with the actual validated candidate and durable evidence. The protected `release-stable` environment requires an operator to review that evidence before publication. Do not mark the checklist ready when native gates remain open.

## Recover from failure

Inspect the failed workflow and remote release/image inventory before taking action. Published releases, existing assets and existing versioned images must never be overwritten. Any existing release, including a draft, or existing versioned image blocks automated publication. Before any remote mutation, a failed build job may be rerun safely. After draft creation, retain the exact original assets for audit and manual recovery; do not rerun the publisher automatically. Choose a new version and tag for another automated publication attempt. Keep failure evidence; do not delete and recreate bytes under the same public identity.

Server upgrades remain operator-controlled. Pin the versioned image or reviewed digest in Compose and follow the [hosting guide](docker-hosting.md). Back up the entire persistent server store before an upgrade. Container rollback is safe only when the older server supports the resulting database/file schema; otherwise restore a consistent backup and follow the historical-restore client recovery procedure in the [runbook](runbook.md). Device updater rollback likewise requires local-state schema compatibility. Dashboard update controls update companions, never the server container.

## Enable dashboard companion updates

Installation links work without a local catalog. To offer a verified release through dashboard update controls, explicitly import that exact version with the independently trusted public manifest key:

```sh
dotnet run --project apps/release-tool -c Release -- import-github VERSION /path/to/release-public-key.pem /path/to/catalog
```

Keep the key at `${SKILLHOLD_UPDATES_DIR}/release-public-key.pem` and the imported manifests under `${SKILLHOLD_UPDATES_DIR}/catalog/`. Add `deploy/compose.updates.yaml` to the Compose files when recreating the server and set `SKILLHOLD_UPDATES_DIR` to that protected host directory. The overlay mounts the verified metadata and trust key; companion assets remain on GitHub. Importing an RC is an explicit operator decision, separate from automatic stable selection. Re-run the import for each approved version; never install a new public key merely because it was fetched beside the release.
