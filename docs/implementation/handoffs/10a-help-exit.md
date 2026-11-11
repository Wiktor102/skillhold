# Help process inventory correction, 2026-11-11

This follow-up starts from `4bcd7e2deed99bf9746b7002b5a028e15cc788f2`
on `t3/implement-stage-10a`, targeting PR #24 directly. Local `main` and
merge-base are `8bbc4101815cddedbde33a2a5edeecb3307f4e06`. Existing
uncommitted pairing-acceptance work is unrelated and remains untouched.

The focused [Windows native run](https://github.com/Wiktor102/skills-sync/actions/runs/42999843287)
reproduced the failure on Windows Server 2025 with Windows PowerShell 5.1.
Its diagnostic was `pid=948,session=2,exited=True,executable-match=unavailable`.
The launched Help process had already passed bounded exit and zero-exit-code
checks. The inventory assertion incorrectly classified a confirmed exited
entry as a resident tray owner. Releasing the launch handle before enumeration
was insufficient on that runner.

The correction skips only entries whose `HasExited` value is boolean true.
Live processes and unreadable exit states still fail with redacted diagnostics;
all inventory handles are disposed. No product startup, WinUI, agent, package,
contract or generated code changes. A substantive `gpt-6.1-sol` low worker
independently traced the Help and activation paths before the coordinator made
this targeted harness correction.

Local Windows PowerShell 5.1 inventory fixtures pass for empty, running, exited,
different-executable, unreadable-path and unreadable-exit cases. Native harness
fixtures also pass. Before this correction, the published native executable
passed both Help switches locally, including 15 original-harness trials; those
local results did not reproduce the hosted enumeration behavior. No further
local dialog tests are being run following the user's interruption report.

Hosted [verification on e546c83](https://github.com/Wiktor102/skills-sync/actions/runs/43001832785)
passed both native Help switches with no retained state, resident tray or agent.
It then reached a separate custom-root assertion and failed there. This confirms
the original Help inventory correction, but does not establish a passing workflow.

The newly reached failure compares the test's raw TEMP paths with .NET-normalized
saved paths. A real Windows short-path fixture reproduces the same assertion on
unchanged `e546c83`; Windows PowerShell 5.1 retains the alias when joining paths,
while the app expands it. The test now takes the existing directories' full names
before launch. The real-alias regression passes and still rejects a different
root. This adds three harness lines and no product change. Hosted verification
of this second correction passed in [run 43004608955](https://github.com/Wiktor102/skills-sync/actions/runs/43004608955),
including real root-apphost XAML loading, close/reopen and argumentless,
explicit-root and startup duplicate routing. The run next timed out in the
optional notification COM fixture.

That fixture requires an unelevated UI process. Microsoft's
[App SDK implementation](https://github.com/microsoft/WindowsAppSDK/blob/main/dev/AppNotifications/AppNotificationManager.cpp)
returns unsupported when elevated and does not register the COM server.
[GitHub's hosted Windows images](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)
run as administrators with UAC disabled. A Limited scheduled task cannot supply
the missing normal user token under that configuration. A second low worker
independently confirmed this environment mismatch and the Microsoft/GitHub sources.

The hosted workflow now omits the already-optional callback parameter, emits an
explicit UNVERIFIED warning and step summary, and retains compilation of the
fixture. Its wrapper now rejects elevated callers immediately instead of timing
out. Strict warm/cold callback assertions remain available unchanged for an
unelevated disposable desktop. No notification pass is claimed from hosted CI.
Hosted verification of the remaining install/lifecycle sequence is pending.
Stage 10A stays draft; manual desktop, Windows 10 and other existing acceptance
gates remain open. No host trust, UAC, VM or product behavior changed.
