# ADR-0011: Windows native package

- Status: MSIX selected for implementation; native acceptance remains open
- Date: 2026-10-19
- Base: `main` at `08c1101f8a0e7bd4ead92dcbdb94406765ec948b`

## Decision

Ship one primary per-user, full-trust MSIX package for Windows x64. Keep the
agent and WinForms tray in separate processes. This is a desktop package, not an
AppContainer application or a Windows service. Fully logged-out sync remains
unsupported. The Linux installer stays separate.

MSIX meets the documented access and lifecycle requirements. No concrete
limitation justifies switching to MSI. The runnable prototype packaged
the existing agent/tray and exposed the remaining Windows checks. It was removed
once the production package replaced it; see `install/windows/msix-prototype/` in
git history at `f5e6d7e`. Source and Microsoft documentation establish
feasibility, not a passed Windows experiment.
No Windows build, package registration or desktop session was available here.

## Findings

Microsoft documentation was consulted on 2026-10-19. The links below support
the model; the native gates below still require execution.

| Requirement                    | Finding and implementation consequence                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| ------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Personal skill folders         | Full-trust desktop packages can write outside the package wherever the user has permission. The supported personal destination is outside AppData. Preserve existing copy ownership checks; packaging gives no permission to overwrite unmanaged files. Links still depend on filesystem privileges and must retain the existing copy fallback. [Desktop runtime behavior](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)                                                                                                                                                                                                                                                                                                                                                                                                                    |
| Retained enrollment and outbox | Declare `unvirtualizedResources` and `desktop6:FileSystemWriteVirtualization` with value `disabled`. This makes AppData writes visible outside the package and leaves them after uninstall. Retain `%LOCALAPPDATA%\Skillhold`, including credentials, pending edits, notification state and update journals. Keep mutable data outside the read-only package. Registry virtualization need not be disabled because enrollment is file based. [Flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)                                                                                                                                                                                                                                                                                                                                 |
| Current-user credentials       | `DataProtectionScope.CurrentUser` binds decryption to the user's context. Retain the encrypted blob and filesystem permissions. A different account or lost Windows profile cannot be promised recovery. DPAPI is not a substitute for access control on the retained directory. [DPAPI scope](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope?view=windowsdesktop-10.0)                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| Agent/tray IPC                 | Full-trust processes retain ordinary .NET pipes. `PipeOptions.CurrentUserOnly` checks the current user and, on Windows, elevation level. Both processes must run unelevated under the enrolled user. Keep bounded messages, device-scoped names and ACK checks. Do not apply UWP AppContainer pipe assumptions to these full-trust processes. [Pipe options](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions?view=net-10.0)                                                                                                                                                                                                                                                                                                                                                                                                                                   |
| Notifications                  | Packaged App SDK notifications require a manifest COM server and toast activation CLSID. The executable that calls `Register` must match the COM server. Keep the tray apphost at the package root; current .NET guidance requires a filename rather than a subdirectory in `com:ExeServer`. Match the toast and COM CLSIDs and use `----AppNotificationActivated:`. Verify App SDK Singleton/Main dependencies on a clean VM despite self-contained deployment. [Packaged .NET setup](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet), [Register requirements](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.windows.appnotifications.appnotificationmanager.register)                                                                                                                     |
| Startup                        | Packaged desktop startup tasks run at user login after the first application launch. Windows can disable them; the app cannot override a user-disabled task. Production uses `SkillholdStartup` for tray activation, which starts the separate agent. Closing the tray must leave that process running. Show the actual `StartupTask.State`, with Windows Startup settings guidance for a disabled task. [Desktop extensions](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions), [StartupTask](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.startuptask)                                                                                                                                                                                                                                                               |
| Package replacement            | The package store is protected. A separate helper must quiesce owned processes and use Windows deployment, never rename or overwrite installed package binaries. `PackageManager.AddPackageAsync` deploys for the current user. An unpackaged helper can instead invoke the fixed Appx `Add-AppxPackage -Path` operation through inbox Windows PowerShell. This does not require users to install PowerShell 7. Copy the helper and its complete runtime outside the package before replacement, use an owned directory and fixed local paths, reverify signed-release trust, preserve durable job state and report deployment errors. [PackageManager](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.packagemanager.addpackageasync), [Appx deployment](https://learn.microsoft.com/en-us/powershell/module/appx/add-appxpackage?view=windowsserver2025-ps) |
| Upgrade and recovery           | Updates retain the package family identity and publisher. Preserve full product version separately from numeric package version. Normal replacement must require increasing numeric versions. The deployment API offers explicit downgrade flags, but Stage 07 file-tree rollback cannot be reused. Do not promise automatic post-install downgrade or undo data/schema changes. Distinguish a deployment failure from a successful deployment whose restarted agent fails health checks. [Deployment options](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.deploymentoptions), [Appx deployment](https://learn.microsoft.com/en-us/powershell/module/appx/add-appxpackage?view=windowsserver2025-ps)                                                                                                                                                       |
| Signing                        | Sign the MSIX using a certificate whose subject matches the manifest publisher. Production needs a trusted signing certificate; development requires an explicit disposable-account trust step. Keep private keys outside Git. Windows package signing supplements the pinned signed release manifest and cannot replace its version/platform/hash/protocol policy. [MSIX signing](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)                                                                                                                                                                                                                                                                                                                                                                                                                    |

The broad file virtualization opt-out works from Windows 10 version 1903.
The package minimum is Windows 10 build 19041 because the existing tray targets
that API level. No claim is made about unsupported Windows releases or arm64.
The restricted capability needs review if Store distribution is introduced;
this stage uses directly distributed signed packages. Production and development
must use distinct package identities and trust policies.

## Prototype boundary

Copying the updater outside the package does not establish that it runs without
package identity. A child can inherit desktop runtime policy. Production uses
a one-shot current-user Task Scheduler launch to start the copied updater as a
fresh process. The updater must check `GetCurrentPackageFullName` and require
`APPMODEL_ERROR_NO_PACKAGE` before deployment. Refuse the operation if the check
fails. Ordinary `Process.Start`, a moved executable and PowerShell
`Start-Process` alone do not prove escape. Task ownership, cleanup, process
identity and helper survival still require a Windows process test. See
[task process launch](https://learn.microsoft.com/en-us/windows/win32/taskschd/task-scheduler-start-page)
and [identity detection](https://learn.microsoft.com/en-us/windows/win32/api/appmodel/nf-appmodel-getcurrentpackagefullname).

An alternative explicit Win32 breakaway bridge uses
`PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY` set to
`PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE`. Its documented
guarantee applies to the created process's children, so that bridge would
launch the copied updater. This alternative is not the selected production
path. See [process policy](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute).

The feasibility package has its own `Skillhold.MsixPrototype` identity. Its two
startup tasks and small agent launcher isolate testing from unfinished product
first-run work. These are not a second installation path or a production
lifecycle contract. Production packaging uses the single `SkillholdStartup`
activation described above and owns graphical pairing. The coordinator owns
numeric version mapping, release trust and update-state integration. The
Windows application worker owns lifecycle and first-run UI. The feasibility
worker owned only this ADR and the prototype.

## Native gates

On disposable Windows accounts, record OS build, SDK, artifact hashes, package
identity, signer and actual commands. Check installation by double-click without
PowerShell 7; graphical pairing against a disposable server; skill copy/link
ownership and unmanaged content; second-user pipe rejection; DPAPI decryption
after upgrade and reinstall; external visibility of newly created AppData files;
and exact retained enrollment, outbox, private files and skills after uninstall.

Exercise startup enabled, disabled by user, first launch, session restart and
logout. Check separate PIDs and ongoing sync after tray closure. Test toast
delivery, quiet settings, cold activation and catch-up without flooding.
Verify App SDK dependencies on a clean desktop. Test trusted/untrusted signing,
publisher mismatch, numeric version ordering, repeat install, repair, locked
processes, interrupted deployment, failed health check, helper survival and
honest recovery reporting. An Appx or process CI check does not close desktop
or physical-device gates.

These checks remain unverified. The Stage 08 production signing, HTTPS,
backup/restore and physical-device gates and the Stage 06/07 interactive native
gates remain open until their recorded acceptance evidence closes them.

After registration, the external helper starts the registered agent with explicit
retained roots and restores the tray through the package family/application ID,
using the documented `explorer.exe shell:AppsFolder\<family>!Skillhold`
activation. This avoids retaining a versioned tray path. Actual activation and
notification recovery remain Windows gates. See Microsoft's
[packaged application launch guidance](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-transition-users-from-your-web-unpackaged-app-to-store-packaged-app).
