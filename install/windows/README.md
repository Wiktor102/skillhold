# Windows companion installation

The primary Windows x64 installer is a signed MSIX. Open **Devices > Add device > Windows**, download the package, double-click it, then open Skillhold from Start. Enter the
server address and choose **Codes match** in Devices after comparing both codes. Approval may
happen on another computer. Installation does not require PowerShell 7, an owner
password in a download, administrator sync privileges or LocalSystem.

Windows 10 build 19041 or later, x64 and the Windows App Installer component are
required. Other architectures are unsupported. No production packages have been
published by Stage 10. Download links appear only for catalog-listed MSIX files.
The [package decision](../../docs/implementation/adr/0011-windows-native-package.md)
records documentation evidence and the native tests still needed.

The companion uses two retained WinUI 3 windows and a Win32 tray icon.
Closing a window keeps the tray running; reopen it from the tray or Start.
[Stage 10A native acceptance](../../docs/implementation/stage10a-windows.md)
records build requirements, executable/resource layout and outstanding desktop gates.

Sync and tray run separately as the signed-in user. Quitting the tray leaves the
agent running. First-run pairing shows a Start at sign-in checkbox, checked by
default for a fresh native installation. Clear it to sync only for this session.
Pairing starts the agent for the current session even if startup is disabled or
cannot be changed. The tray's Start at sign-in action remains available later.
User-disabled startup must be changed in Windows Settings > Apps > Startup;
administrator policy takes precedence over the checkbox. Fully logged-out Windows
sync is unsupported. Advanced installations keep their existing startup controls.

Enrollment uses CurrentUser DPAPI. The retained `%LOCALAPPDATA%\Skillhold` tree
contains config, outbox, private state, notification preferences and recovery
journals. MSIX disables filesystem write virtualization so these files remain
after uninstall. Uninstall through Windows Settings; shared skill folders and
unmanaged files stay in place. Revoke the computer separately in Devices.
Repair by reinstalling the trusted package through Windows. Do not delete retained
state to repair binaries. These preservation rules require the native acceptance
checks listed in the ADR before deployment to real computers.

## Development signing and builds

Provision an external code-signing certificate in CurrentUser/My. Its subject
must contain `Development`, and it must differ from production signing material.
Export only its public `.cer` for disposable Windows build and installation VMs.
Compare subject and thumbprint through a trusted channel before importing that
public certificate into **Local Computer > Trusted People** on each VM, including
the build VM for SignTool verification. Use the certificate import wizard with Local Machine
selected, or run this in administrator PowerShell:

```powershell
Import-Certificate -FilePath .\public.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

This one-time trust setup requires elevation and applies to every user on that
VM. The signing private key stays in the build user's CurrentUser/My store;
only the public `.cer` goes to the installation VM. Then install and launch the
per-user MSIX as the intended signed-in user. Remove the test certificate from
Local Computer > Trusted People after testing, or discard the VM.

Microsoft's [MSIX troubleshooting guide](https://learn.microsoft.com/en-us/windows/msix/msix-troubleshooting-guide#certificate-not-trusted-0x800b0109)
and [package-signing certificate guide](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing)
specify machine trust for full MSIX deployment and App Installer. Current-user
trust guidance for sparse packages does not apply to these full packages.
Do not put private certificate material in the repository, downloads or command
history. Build tools refer to the certificate by its public thumbprint.
Production uses a trusted certificate whose
subject excludes `Development`, with the separate `Skillhold` package identity.
Development uses `Skillhold.Development`.

On the Windows build host, set these non-secret build parameters:

```powershell
$env:SKILLHOLD_WINDOWS_PUBLISHER = 'CN=Skillhold Development'
$env:SKILLHOLD_WINDOWS_CERTIFICATE_THUMBPRINT = '<public certificate thumbprint>'
$env:SKILLHOLD_WINDOWS_DEVELOPMENT_SEQUENCE = '1'
pnpm restore
pnpm dev:packages
```

Use the pinned toolchain, Windows SDK MakePri/MakeAppx/SignTool, and Visual Studio
WinUI C# XAML build tools. The UI uses Windows App SDK 2.5.1 with real
`UseWinUI=true` compilation. Native builds on Linux deliberately fail. Increase
the sequence for every replacement build of the same product version. The
launcher reserves it in ignored `.dev/windows-development-sequences.json`; failed
builds consume their number. Keep the ledger when refreshing or repairing build
outputs, and coordinate numbers across build hosts. Validated cache reuse keeps
its existing number. The numeric
mapping and limits are in [versioning](../../docs/implementation/versioning.md).
The build fails if platform signing or trust verification fails. It never creates
or trusts a certificate itself. Windows SDK pack/sign/resource checks cannot run
on Linux. The separate Windows workflow is defined but was not triggered here.

Select the explicit Development HTTP checkbox in first-run setup only on a trusted
network. Anonymous bootstrap must identify a Development server before the app
sends pairing or enrollment secrets. Production pairing requires HTTPS. A public
certificate and the pinned RSA release key serve different purposes. Windows
validates the MSIX signer at initial installation. Dashboard updates also verify
the signed RSA release manifest, artifact hash, package identity, numeric version,
protocol and readable state schema before asking Windows to replace a package.
No certificate trust decision silently changes the installed RSA update key.

For remote updates, build with `--windows-release-origin` set to the trusted HTTPS
release origin, or set `SKILLHOLD_WINDOWS_RELEASE_ORIGIN` for `pnpm dev:packages`.
Without that origin, the native companion pairs and syncs but does not advertise
remote-update support. Development packages also omit remote-update support;
refresh them through an explicit native reinstall with a larger sequence.
A Development or no-origin package refuses retained remote-update configuration
from another installation. Use separate configuration/data roots for side-by-side
testing, or resolve the retained installation explicitly before switching. Startup
does not erase or replace pinned update trust.
Automatic production updates accept newer RC/stable versions. The helper is copied with its runtime outside the
package, launched by an on-demand current-user interactive Task Scheduler task,
and refuses deployment if it still has package identity. It uses inbox Windows
PowerShell's fixed `Add-AppxPackage` operation. No PowerShell installation is needed.
Durable checkpoints resume interrupted work. Windows may retain the old package
if deployment fails; a failed new-agent health check reports `msix-repair-required`.
There is no automatic MSIX downgrade promise. Repair can require manual reinstall.
An interrupted helper can leave an inert `Skillhold.NativeUpdate.<guid>` task;
normal helper completion deletes it. These tasks have no trigger or stored password.

## Migrate a script installation

Native startup refuses a retained `task-scheduler` update configuration. First use
the old installer to uninstall its owned binaries and tasks while retaining data.
Confirm its tasks are removed, then remove only `config/update-config.json` from
the retained Skillhold directory. Keep `device.json`, the data tree and all skill
folders. Open the native package to reuse enrollment and pending edits. Custom
legacy roots need explicit advanced arguments and separate verification; the
ordinary native install uses the current user's default roots.

## Advanced legacy script operations

Use PowerShell 7.4 or later (`pwsh`), x64 Windows and the enrolled user's
account. Stage 09 downloads contain a standalone `install.ps1` with its
lifecycle helper embedded; a source checkout uses `WindowsLifecycle.ps1`
beside the installer. The ordinary installation path is the native MSIX described above.
Only use Windows packages built and validated on Windows.

For a Development server, download `install.ps1` and
`release-public-key.pem` from the dashboard first. Then run:

```powershell
pwsh -File .\install.ps1 -Origin http://<LAN-host>:5173/api/development/downloads -AllowDevelopment -PublicKeyPath .\release-public-key.pem -AllowHttp -Server http://<LAN-host>:5173
```

Approve the code in the dashboard. No owner password or device credential is
included in these downloads or URLs. The external key and development manifest
require `-AllowDevelopment`; HTTP also requires `-AllowHttp`. Production uses
HTTPS and the embedded production verification key. RSA-PSS signatures and
archive hashes are checked for both flows. HTTP pairing and subsequent
credential requests require the server bootstrap to report Development mode.

`-InstallRoot` and `-DataRoot` select isolated roots for disposable tests. The
installer prints the complete pairing command with config and data roots.
Repeat installs retain enrollment, settings, skill content and pending edits.
`-Operation Stop` stops owned background and tray tasks while retaining their
registration. `-Operation Repair` repairs owned lifecycle tasks. `-Operation Uninstall`
stops/removes verified owned binaries and tasks while preserving config and
data; changed or unmanaged content is retained. Device revocation is separate
and must be performed in the dashboard. Task Scheduler logout behavior and
native tray notifications need validation on a real Windows host.
