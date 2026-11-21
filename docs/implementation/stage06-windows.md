# Stage 06 Windows installation and tray

This page describes the retained advanced ZIP/Task Scheduler installation.
Current installation uses [MSIX](../../install/windows/README.md), and
[Stage 10A](stage10a-windows.md) owns current WinUI build and acceptance instructions.

The Windows client is a per-user x64 installation. The background agent and
interactive tray are separate processes and separate Task Scheduler actions.
Closing the tray does not stop synchronization.

## Package and paths

The signed Windows client ZIP contains the following stable entry points:

```text
bin/Skillhold.Agent.exe
bin/Skillhold.Tray.exe
version.json
```

The tray executable is a flat native apphost. Its managed DLL, runtime files
and Windows App SDK payload live under `bin/tray`; the apphost uses that
relative layout. A legacy archive with `bin/tray/Skillhold.Tray.exe` is accepted
as a compatibility fallback by lifecycle registration.

The installer keeps versioned binaries under
`%LOCALAPPDATA%\Skillhold\app\versions\<version>`, with a signed-artifact
hash marker in each materialized version and a `current.json` pointer. The
default data root is `%LOCALAPPDATA%\Skillhold`; it contains `config`, `state`,
`shared` and `tray` data. Reinstall and repair retain these directories,
including the protected device credential and tray preferences. The installer
applies a user-only protected ACL to the install and data roots.

The release packager keeps the tray's managed/runtime files isolated under
`bin/tray`. It creates the flat `bin/Skillhold.Tray.exe` from the pinned .NET
native apphost template and embeds the relative `tray/Skillhold.Tray.dll`
target. This keeps the stable entry point without allowing the tray runtime to
overwrite agent files or silently share incompatible dependencies.

The tray accepts `--config-root`, `--data-root` and `--agent-path`. The
installer passes the tray path explicitly so a tray publish cannot
overwrite the agent runtime files.

The tray app project sets `WindowsPackageType=None` and enables
`WindowsAppSDKSelfContained` on native Windows builds. The self-contained
publish carries the Windows App SDK framework in the isolated `bin/tray`
directory, so
the installer does not assume a separately installed Windows App Runtime;
native App SDK files remain separate files in the ZIP.

## Hosted installer

Use a real HTTPS release origin in deployment documentation; the placeholder
below is intentionally not a usable host:

```powershell
$installer = (Invoke-WebRequest 'https://RELEASE-ORIGIN.example/install.ps1').Content
& ([scriptblock]::Create($installer)) -Origin 'https://RELEASE-ORIGIN.example' -Server 'https://skillhold.example'
```

For a safer reviewable invocation, save the hosted script and pass the origin
explicitly:

```powershell
pwsh .\install.ps1 -Origin https://RELEASE-ORIGIN.example -Server https://skillhold.example
```

`-Server` is optional. When supplied for an unpaired config root, installation
runs the existing agent `pair` command before registering or starting either
scheduled task. The approval code is displayed by the agent; the installer
never receives an owner password and never puts a credential in a URL. Without
`-Server`, the installer prints the explicit pairing command and leaves the
data root unpaired.

The installer downloads `release.json`, `release.sig` and the selected Windows
client ZIP over HTTPS without redirects or URL credentials. It verifies the
signature over the exact manifest bytes with RSA-PSS/SHA-256, requires an RSA
key of at least 3072 bits, validates protocol/version/platform metadata, and
checks both artifact size and SHA-256 before extraction. A production installer
must contain the embedded `__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__` replacement.
The source marker is deliberately unusable, so an unconfigured hosted script
fails closed. Development manifests require both `-AllowDevelopment` and an
explicit `-PublicKeyPath`; they cannot silently become production trust.
The installer requires PowerShell 7.4 or newer for the RSA-PSS APIs it uses.
When `-Version` is supplied, the artifact is resolved beside that version's
signed manifest, so a versioned release directory is self-contained.

The installer refuses a version change when another version is already current;
the Stage 07 updater owns that transition. Reinstalling the current version
extracts the release to a temporary directory, compares every existing release
file hash and rejects a missing, changed or unmarked version root. Each
installed version also records a per-file hash manifest outside its release tree
hash. Uninstall removes a version only when that manifest still matches every
file; modified or unrecognized trees remain for review. ZIP entries
are bounded and reject traversal, absolute/device/ADS paths, duplicate
case-insensitive names, Windows reserved names, trailing dots/spaces, symlinks
and reparse-point attributes.

Supported operations are `Install`, `Repair`, `Status` and `Uninstall`. Repair
re-registers only owned tasks. Uninstall stops and removes only tasks whose SID,
task path, executable, arguments and Skillhold definition all match the
current user's installation. It preserves config, state, shared skills,
preferences and credentials. Coding-agent links are removed only when the
agent's `state/deployments/deployments.json` registry records link mode, source directory
and path, and the current reparse target still matches that record; changed or
unmanaged links are preserved. Credential revocation remains an explicit
dashboard operation.

## Task Scheduler lifecycle

The lifecycle helper creates a SID-scoped folder and uses the current user's
interactive principal. It never registers a LocalSystem action:

| Task              | Trigger                  | Executable                                           | Behavior                                                                                       |
| ----------------- | ------------------------ | ---------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| `BackgroundAgent` | current user's `AtLogon` | `versions\<version>\bin\Skillhold.Agent.exe run ...` | foreground sync process, restart 3 times at one-minute intervals, no three-day execution limit |
| `Tray`            | current user's `AtLogon` | `versions\<version>\bin\Skillhold.Tray.exe ...`      | interactive WinUI tray and native notification consumer                                        |

Task registration validates an existing same-name task before `-Force`; an
unrelated executable, principal, path or arguments cause a refusal. The SID in
the task path prevents two Windows users on one machine from colliding. The
logon trigger is intentionally an interactive-user lifecycle; this stage does
not promise sync while logged out.

## Tray and notifications

The current tray uses WinUI 3 and a direct Win32 notification-area bridge.
It owns only UI state. Its dashboard reports agent
status, opens the configured server URL without credentials, refreshes status,
shows native notification availability and exposes the notification preference.
The context menu has Open dashboard, Status/preferences, Shared change
notifications and Quit tray actions. The shared-change preference does not
silence conflict or failure alerts. Quit exits only this process.

Windows App SDK `AppNotificationManager` is registered before the first
`Show` call. The tray uses the current user's named-pipe client from
`Skillhold.Notifications`; the pipe name is
`Skillhold.Notifications.<deviceId:N>`, frames are length-prefixed UTF-8 JSON,
and both client and server request `PipeOptions.CurrentUserOnly`. The tray
passes its instance ID and receives typed delivery batches. It acknowledges
the broker's offered sequence only after Windows accepts every toast in that
batch. Routine items remain suppressed when the preference is off, while
unresolved conflicts and failures stay visible. A disconnected or returning
tray asks the durable broker for one catch-up summary and retries with bounded
backoff; old individual routine successes are not replayed as a flood.

The toast carries a fixed `action=dashboard` activation argument. Activation
opens the tray dashboard after validating that action. Cold launches recover
config, data and agent paths from a user-local activation record bound to the
actual tray executable. The record is saved before notification registration,
so custom installations keep their device context. Missing or corrupt
activation settings stop with a repair message; start the tray through its
installed scheduled task to restore them. Source device names and
revision IDs are included in the body where present; skill bodies and
credentials are never copied into the notification.

The relevant platform APIs are documented by Microsoft in [WinForms/.NET app notifications](https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet), [unpackaged WinAppSDK deployment](https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps), [named pipes](https://learn.microsoft.com/dotnet/standard/io/how-to-use-named-pipes) and [New-ScheduledTaskPrincipal](https://learn.microsoft.com/powershell/module/scheduledtasks/new-scheduledtaskprincipal).

## Validation and limits

The dedicated `windows-native` workflow restores and builds the tray on
`windows-latest`, parses both PowerShell scripts, and registers disposable
SID-scoped Task Scheduler tasks with fake executable files before validating
ownership and cleaning them up. The Windows runner is also the place where
Windows App SDK's native `MakePri`/runtime tooling executes.

Linux can restore references for analysis, but native tray builds deliberately
fail. There is no XAML/PRI bypass. The portable solution and helper tests stay
runnable on Linux. Real XAML compilation, MakePri validation, native process
activation, signed MSIX deployment, Task Scheduler and desktop acceptance belong
on Windows. Defining CI checks does not mean they have passed. See the
[Stage 10A acceptance record](stage10a-windows.md) for the remaining Windows gates.
