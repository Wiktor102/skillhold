# MSIX feasibility prototype

This packages the existing self-contained Windows x64 agent and tray as a
full-trust desktop MSIX. It is source for a disposable Windows experiment.
It has not been built or run on Windows in this Linux workspace. See the
[package ADR](../../../docs/implementation/adr/0011-windows-native-package.md).

The package uses the existing default `%LOCALAPPDATA%\Skillhold` paths and
`%USERPROFILE%\.agents\skills`. Use a fresh disposable Windows account with no
personal Skillhold state or skills. Do not run this alongside a script-installed
agent. The prototype does not implement graphical first run or release trust;
those belong to production Stage 10. Its identity and startup task names are
separate from the production installer.

## Build and signing

On Windows x64, use the pinned .NET SDK and an installed Windows SDK containing
MakeAppx and SignTool. Supply an extracted Stage 09 self-contained companion
bundle with `bin/Skillhold.Agent.exe`, `bin/Skillhold.Tray.exe` and the isolated
tray runtime directory. The build copies its entire `bin` to the package root.
Run this in inbox Windows PowerShell 5.1, with paths adjusted to the SDK and
disposable output directory. It does not install or trust anything.

```powershell
.\install\windows\msix-prototype\build.ps1 `
  -PayloadRoot C:\disposable\companion `
  -OutputRoot C:\disposable\prototype-1 `
  -MakeAppx 'C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\makeappx.exe'
```

MakeAppx validates the manifest while packing. Sign the resulting
`Skillhold.MsixPrototype.msix` using an externally supplied disposable
certificate with subject `CN=Skillhold development`. For an existing certificate
in the current-user personal store:

```powershell
& $signTool sign /fd SHA256 /sha1 $developmentCertificateThumbprint /s My $packagePath
& $signTool verify /pa /v $packagePath
```

For local testing, explicitly install only that public certificate into the
disposable account's Trusted People store before double-clicking the MSIX.
Do not commit certificate private material or turn off signature validation.
Production requires a trusted publisher certificate and release-manifest
verification. Signing success alone does not establish release authenticity.

## Disposable checks

1. Install by double-click. Launch **Skillhold MSIX prototype** once through
   Start to register its startup tasks. The unpaired existing tray should show
   status rather than imply enrollment. For this feasibility package only, pair
   the package's `Skillhold.Agent.exe pair --server <disposable-https-server>`
   from an administrator-free console and approve the code in the dashboard.
   Do not pass credentials on the command line. Production first run replaces
   this test-only CLI step with the graphical pairing flow.
2. Sign out and back in. Confirm `Prototype.AgentLauncher`, `Skillhold.Agent`
   and `Skillhold.Tray` run under the ordinary current account. Verify actual
   disposable sync, then close the tray and verify the agent continues syncing.
   The launcher starts `Skillhold.Agent.exe run` with no shell or custom root.
3. Use Task Manager to disable the agent/tray startup entries independently.
   Sign out and back in and confirm the affected process stays stopped. Enable
   again through Windows. The prototype deliberately has two tasks; production
   uses the single tray startup activation that starts the separate agent.
4. Create a synthetic shared skill and an unmanaged neighbor. Check copies and
   link fallback, edit while offline and retain the outbox. Confirm new files
   under `%LOCALAPPDATA%\Skillhold` are visible from an unpackaged console.
   Record file hashes without printing credentials or skill contents. Attempt
   IPC from a second ordinary account and verify rejection.
5. Generate grouped notifications through the disposable server. Check quiet
   settings, tray exit, cold toast activation and catch-up. On a clean VM,
   record any required Windows App SDK Main/Singleton installation. Do not call
   notification registration successful solely because the package installed.
6. Build a second package with the same publisher and identity and
   `-PackageVersion 1.7.0.2`. Exercise repeat installation and replacement using
   App Installer and the external production update helper. Test in-use and
   failed/interrupted operations. Record deployment and post-restart health as
   separate outcomes. The prototype numbers are fixtures, not the product's
   SemVer mapping or release versions.
7. Stop the disposable processes, uninstall the prototype through Settings and
   check that the external Skillhold directory, protected credential blob,
   outbox and owned/unmanaged skills remain. Reinstall under the same account
   and confirm DPAPI still decrypts enrollment. Repeat repair and trust rejection
   tests. Do not delete the retained data as part of package uninstall.

Record every unavailable check as unverified. This source does not close the
interactive Windows, production signing or physical-device acceptance gates.
