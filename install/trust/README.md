# Release trust setup

No production public key or private signing key is committed. Unconfigured installers fail closed.

Generate and protect an RSA key of at least 3072 bits outside the repository. The release job receives a private key file from its secret store. `scripts/package-release.py` embeds the matching SubjectPublicKeyInfo PEM public key into the hosted Linux installer and signs the exact `release.json` bytes with RSA-PSS, SHA-256 and a 32-byte salt. `release.sig` contains base64 text. HTTPS authenticates the bootstrap script; independently pinned signing keys authenticate the artifacts.

The manifest binds version, component, OS, architecture, byte length, SHA-256 and protocol compatibility. Linux packages use `.tar.gz`; Windows clients use `.msix`. Only Linux x64 client/server and Windows x64 client are supported. Package generation runs locally and does not publish assets. Windows packages must be built on Windows with the native project installed. Server packages include the built web app.

Build a complete catalog on Windows with `python scripts/package-release.py --platform windows --platform linux --output <release-directory> --public-key <public.pem> --private-key <private.pem>`. This emits all three artifacts under one signed manifest; Linux-only builds use `--platform linux`. Do not combine independent manifests by overwriting `release.json`. Client entry points are `bin/Skillhold.Agent.exe` and `bin/Skillhold.Tray.exe`; the native tray entry point loads `bin/tray/Skillhold.Tray.dll`, with its own complete runtime and dependencies. Agent and tray files never overwrite one another.

For isolated tests, pass `--development` when packaging and explicitly opt in to development verification in installers. Use a temporary test key and disposable roots. Production installers reject development manifests by default. A production host must never publish fixture keys or development assets as trusted releases.

For public releases use the [publishing runbook](../../operations/releasing.md). GitHub provides a version-pinned installer and packages. Windows recipients verify the independently supplied SHA-256 fingerprint before trusting the self-signed leaf in Local Machine → Trusted People. Never install a signing certificate in Trusted Root Certification Authorities.

For a private mirror, host versioned release directories and the Linux installer with its embedded key at an operator-controlled HTTPS origin. Never add credentials to release URLs. Set `Skillhold:Updates:ReleaseOrigin` on the server. **Devices > Add device** uses the HTTPS address returned by the trusted catalog.

Key rotation requires an operator upgrade distributing the new client pin and bootstrap scripts through a trusted channel. Remove revoked pins from server/client configuration and withdraw affected catalog entries. Already claimed jobs retain their signed envelope and can finish offline under the old client pin. Reinstall accepts the installed version only; dashboard updates require a strictly newer version and failed starts can roll back to the recorded previous installation. See [update trust and recovery](../../docs/implementation/stage07-updates.md).

The verification primitive follows [RSA.VerifyData](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rsa.verifydata?view=net-10.0). Production signing and HTTPS hosting remain operator prerequisites.
