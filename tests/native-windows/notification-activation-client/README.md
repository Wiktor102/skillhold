# Native notification activation callback client

This external .NET 10 Windows console fixture calls `CoInitializeEx`,
`CoCreateInstance` with the fixed product CLSID and `CLSCTX_LOCAL_SERVER`, then
`INotificationActivationCallback.Activate` with an explicit Development package
AUMID, `action=dashboard;kind=Conflict;sequence=4` and zero user inputs. The three
fields match the format of a Skillhold toast body payload. The fixture exercises
the OS-registered COM launch/callback handshake. It does not send a toast or
simulate a genuine click.

Build this project separately with the repository-pinned SDK. It stays outside
the portable solution and retains Windows 10 build 19041 as its minimum.
Record its bin/obj/output paths in the acceptance cleanup ledger before running.
Building does not activate or install anything.

Run only through `invoke.ps1`, under an authorized external acceptance harness.
The caller and product must run unelevated. The wrapper refuses elevated callers
before touching package state. Windows App SDK does not support
[notifications for elevated apps](https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet).
GitHub-hosted Windows runners run as administrators with UAC disabled, so their
native workflow compiles this fixture but leaves COM activation UNVERIFIED.
Warm/cold callback acceptance still requires an unelevated disposable desktop.
Supply `-Client` with the built apphost, `-ExpectedPackageFullName`,
`-ExpectedInstallRoot`, `-ExpectedExecutable` and `-Aumid` with the exact owned
current-user Development package values. The wrapper requires exactly that
Development package and no Production package, matching roots/executable/family,
and the owned manifest's COM/application wiring. It reads no unrelated manifests.
It requires both the 64-bit HKLM `Software\Classes\PackagedCom\ClassIndex\{CLSID}`
and merged HKCR `PackagedCom\ClassIndex\{CLSID}` to have no values and exactly
one child named by the exact expected package full name. It rejects any traditional
HKCU `Software\Classes\CLSID\{CLSID}` or HKCR `CLSID\{CLSID}` key in either
registry view. All registry access is read-only.

`ClassIndex` is an OS implementation detail, not a documented stable public
ownership API. This acceptance fixture fails closed if either index is absent,
unreadable or has an unknown shape, including on a future OS. Product code does
not depend on it. This targeted ownership proof avoids failures from unrelated
stale packages whose manifests are missing.

The wrapper bounds the client to 30 seconds. Before timeout cleanup it verifies
the PID's start time and executable path against the launched client and refuses
to kill a mismatched process. The caller owns product observation and cleanup.

For warm acceptance record the original UI PID, close its window, invoke the
callback, then verify one original owner, visible pairing/status XAML and retained
roots. For cold acceptance gracefully Quit the owned tray, verify its exit, invoke
the callback and verify one new UI owner with the same retained roots and real
XAML. An HRESULT success alone does not prove these product assertions.
`test-activation.ps1 -NotificationActivationClient <apphost>` optionally performs
the warm check; that source script still requires a disposable account with no
existing product state and must not run in a user's existing primary account.

A bare `----AppNotificationActivated:` argument has no callback payload. App SDK
activation deserialization waits for `Activate`, so it supplies no notification
proof. Removing it from ordinary duplicate acceptance does not erase the earlier
observed 20-second timeout and product error dialog from the external evidence.
See [AppInstance source](https://github.com/microsoft/WindowsAppSDK/blob/main/dev/AppLifecycle/AppInstance.cpp#L464),
[notification manager source](https://github.com/microsoft/WindowsAppSDK/blob/main/dev/AppNotifications/AppNotificationManager.cpp#L78)
and [notification activation specification](https://github.com/microsoft/WindowsAppSDK/blob/main/specs/AppNotifications/AppNotifications-spec.md).
