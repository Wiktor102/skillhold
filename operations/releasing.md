# Publishing a release

`pnpm release` checks that a version is ready. `pnpm release --dispatch` tags that version and starts the GitHub workflow that builds, signs and publishes it. The apps go to GitHub Releases and the server image goes to GitHub's container registry. Published versions are never replaced.

## Set up GitHub once

1. **Make the repository public.** GitHub serves release files from a private repository only to signed-in collaborators, so **Add device** and app updates would fail. On GitHub Pro, required reviewers also work only in public repositories.
2. Create the `release-signing` and `release-publishing` environments. Allow only `v*` tags in both and protect those tags from being moved. Add yourself as a required reviewer only in `release-signing`. Leave `release-publishing` without required reviewers.
3. Add these secrets to `release-signing`:

    | Secret                                   | Value                                                            |
    | ---------------------------------------- | ---------------------------------------------------------------- |
    | `SKILLHOLD_RELEASE_PRIVATE_KEY_PEM`      | RSA key that signs release manifests, 3072 bits or more          |
    | `SKILLHOLD_WINDOWS_SIGNING_PFX_BASE64`   | Password-protected Windows signing certificate, with private key |
    | `SKILLHOLD_WINDOWS_SIGNING_PFX_PASSWORD` | Its password                                                     |

4. Add these repository variables:

    | Variable                           | Value                                                                |
    | ---------------------------------- | -------------------------------------------------------------------- |
    | `SKILLHOLD_RELEASE_PUBLIC_KEY_PEM` | Public half of the manifest key                                      |
    | `SKILLHOLD_WINDOWS_PUBLISHER`      | Exact subject of the Windows certificate, for example `CN=Skillhold` |
    | `SKILLHOLD_WINDOWS_CERT_SHA256`    | SHA-256 fingerprint of that certificate, 64 hex characters           |

5. After the first release candidate, check that the `skillhold-server` package is public. Make it public if needed, then pull the candidate on a Linux x64 host without signing in to GHCR.

Installed apps trust the manifest key and Windows publisher they came with. Keep both keys backed up. Before changing either, read [how rotation works](../install/trust/README.md). If a key leaks, stop publishing and tell users through another channel. Deleting a release does not undo trust on computers that already have it.

## Publish a release candidate

1. Set `VERSION`, for example `0.8.0-rc.1`, following [product versioning](../docs/implementation/versioning.md), and get that commit onto `main` on GitHub.
2. From a clean checkout of that commit, run `pnpm release`. It changes nothing and reports problems with the version or checkout.
3. Run `pnpm release --dispatch` and confirm. It creates the tag `v0.8.0-rc.1` on GitHub and starts the workflow. This needs the GitHub CLI signed in with permission to push tags and run workflows. The tag cannot be moved or deleted later. If the workflow did not start, run the command again.
4. Open **Publish verified release** in GitHub Actions. Check the tag and commit, then approve `release-signing` once. This authorizes both signing and publication. Tests run alongside the build. GitHub publishes automatically after all checks pass.

A candidate becomes a GitHub prerelease. The dashboard never preselects it.

## Try the candidate

Install it on real machines before publishing a stable version, and record the results in the [release checklist](release-checklist.md):

- Windows 11: certificate, pairing, notifications, Start at sign-in and an update.
- Linux with systemd: install, pairing and an update, for a user account and for root.
- The server image behind HTTPS, including backup and restore.

To check the published files yourself, download all eight to an empty folder. From a clean checkout of the tag, set `VERIFY_KEY`, `WINDOWS_PUBLISHER` and `WINDOWS_CERT_SHA256` to the variables above and run:

```sh
python3 scripts/verify-release.py /path/to/files
```

**Add device** shows the expected certificate fingerprint from `apps/web/src/components/windowsCertificate.json`. If you change the certificate, update that file and `SKILLHOLD_WINDOWS_CERT_SHA256` before tagging a release. Verification fails if they differ. The check catches a certificate replaced on GitHub later, but not a server release that was malicious from the start.

## Publish a stable version

Repeat the steps with a stable `VERSION`, naming the candidate you tested and a link to the results:

```sh
pnpm release --dispatch --validated-rc v0.8.0-rc.1 --rc-evidence https://example.invalid/results
```

Before approving `release-signing`, open the evidence link in the run summary and check the candidate's installation, update and Docker results. This is the only approval for a stable release.

## If publishing fails

Look at the workflow run, and at the releases on GitHub.

- **No draft release exists:** rerun the failed job.
- **A draft or an image exists:** publish again under a new version. Keep the draft, because someone may already have pulled that image.

## Offer an update to existing devices

A new release does not reach devices on its own. Import each version you approve on the server host:

```sh
version=0.8.0
cd "$SKILLHOLD_UPDATES_DIR"
curl --fail --fail-early --location --create-dirs --output-dir "new-$version" --remote-name-all \
  "https://github.com/Wiktor102/skillhold/releases/download/v$version/release.json" \
  "https://github.com/Wiktor102/skillhold/releases/download/v$version/release.sig" &&
  mkdir -p catalog && mv "new-$version" "catalog/$version"
```

Put the manifest public key, received through a channel you trust, in the same folder as `release-public-key.pem`. The files must be readable by UID `1654`. The server checks the signature against that key and hides the whole catalog if any entry is invalid.

Download [`compose.updates.yaml`](../deploy/compose.updates.yaml) next to `compose.yaml` and set `SKILLHOLD_UPDATES_DIR` in the host’s `.env`. Add this line to the same file so the [upgrade command](docker-maintenance.md#upgrade-and-roll-back) keeps the catalog mounted:

```dotenv
COMPOSE_FILE=compose.yaml:compose.updates.yaml
```

Run `docker compose up -d --wait` to apply the settings.

The dashboard updates only the apps. To upgrade the server, follow the [upgrade steps](docker-maintenance.md#upgrade-and-roll-back).
