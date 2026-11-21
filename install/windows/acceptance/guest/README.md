# Interactive guest runner

Setup only. This proves that an inbox Windows PowerShell 5.1 worker can observe
its own standard Win32 dialog through UIAutomationClient. It installs no
product or runtime and does not close any Stage 10A acceptance gate.

Copy this entire directory into a dedicated Windows guest, for example
`C:\SkillholdAcceptance\guest`. Use PowerShell Direct only to copy files and
exchange queue/results. Keep credentials in the operator's PowerShell session.
Do not serialize credentials into this bundle or its requests.

Inside the guest, manually sign in, open Windows PowerShell and run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File C:\SkillholdAcceptance\guest\bootstrap.ps1 -DedicatedGuest
```

This registers `SkillholdAcceptance-<current SID>` with an Interactive logon
principal, limited privileges and a per-user logon trigger, then starts it.
It stores no password and configures no automatic logon. RemoteSigned applies
only to each guest process; persisted policy and Group Policy remain authoritative.
Keep the bundle at that location. The guest must stay
signed in and unlocked; a PowerShell Direct session alone supplies no desktop.
Use a dedicated guest with no private windows or real data. Restrict access to
the bundle, queue and results to that guest account and the operator/admin.

Host interface, using the existing PowerShell Direct session, is file exchange:

- Atomically rename a fully written temporary request to
  `C:\SkillholdAcceptance\queue\<runId>.json` on the guest volume.
- Request: `{"schemaVersion":1,"runId":"GUID","scenario":"native-smoke","timeoutSeconds":20}`.
  Only these four fields are accepted. Timeout must be an integer from 1 to 120.
- Collect `C:\SkillholdAcceptance\results\<runId>\result.json`. The result has
  `schemaVersion`, `runId`, `scenario`, `status`, `reason`, `startedUtc`,
  `completedUtc`, `checks` and `evidence`. Evidence entries are relative filenames.
  Status is `PASS`, `FAIL`, `UNVERIFIED` or `NEEDS_HUMAN`.
- A final result is immutable. Reusing a completed runId consumes the duplicate
  request without rerunning it. Use a new GUID for an intentional retry.
- Invalid requests remain as `*.claimed.rejected` without echoing their contents.
  They produce no protocol result because a valid runId cannot be assumed.

The worker renames requests to claims under a named ownership mutex. A restart
marks unfinished claims `UNVERIFIED` without repeating desktop actions. Each
result is published by a same-volume rename. `started.json` and `child.json` are
internal state, not final results. No lock screen or Session 0 check can pass.
The child runs UIA on a non-UI MTA thread and creates one standard dialog on a
separate STA thread. It finds the top-level window by PID and HWND, then reads
its unique descendant control with UIA. Exact text plus PID/root/HWND and native
`Static` class establish identity. The observed UIA type can be Text or Pane.
Passed
checks retain the observed session ID, PID/HWND, control type and synthetic text.
It checks input-desktop availability before and after UIA. The parent terminates
a timed-out child. An independent 125-second child watchdog bounds lifetime if
the worker dies, and a separate action mutex prevents overlapping orphan actions.
No product process is opened or controlled.

Only a failed run attempts a PNG through PrintWindow for its own synthetic HWND.
No whole-desktop capture occurs. Timeout/crash may leave no screenshot. Successful
runs produce no screenshot. Fixed failure text avoids logging API exceptions or
arbitrary desktop content.

Safe host verification, without opening a window:

```powershell
powershell.exe -NoProfile -File install/windows/acceptance/guest/test-protocol.ps1
```

This checks all script parsers, request rejection, interrupted claim recovery,
completed-request deduplication and termination of a sleeping child. To test a
real negative desktop path, lock the dedicated guest and submit a fresh request;
expect `NEEDS_HUMAN`. Unlock it and submit another fresh request for the native
smoke. Do not execute that smoke on the host. Real scheduled-task startup, UIA,
unlocked/locked transitions and failure capture require guest validation.

To stop/remove setup inside the guest:

```powershell
$name = 'SkillholdAcceptance-' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
Stop-ScheduledTask -TaskName $name
Unregister-ScheduledTask -TaskName $name -Confirm:$false
```

Wait up to 125 seconds for an interrupted child to exit before removing the
bundle. Keep results for inspection. No full native acceptance or install script
is invoked by any file in this directory.
