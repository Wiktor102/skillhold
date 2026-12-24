# Stage 06 Windows tray

[MSIX](../../install/windows/README.md) replaced the Stage 06 installer, and
[Stage 10A](stage10a-windows.md) owns current WinUI build and acceptance instructions.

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
activation settings stop with a repair message; start Skillhold from the Start
menu to restore them. Source device names and
revision IDs are included in the body where present; skill bodies and
credentials are never copied into the notification.

The relevant platform APIs are documented by Microsoft in [WinForms/.NET app notifications](https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet), [unpackaged WinAppSDK deployment](https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps) and [named pipes](https://learn.microsoft.com/dotnet/standard/io/how-to-use-named-pipes).
