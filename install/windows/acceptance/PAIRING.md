# Disposable VM pairing checks

This is a separate product runner for explicitly authorized pairing trials. The
established `native-smoke` queue and its request protocol are unchanged. Read the
project [Windows acceptance skill](../../../.agents/skills/windows-acceptance/SKILL.md)
before using either runner.

The first actual product run on 2026-10-25 is UNVERIFIED. A separate redacted
diagnostic found the expected setup controls, while the case runner failed to
discover them and automatic Quit did not complete. No native pairing case has
passed. Preserve its pending marker until a fresh independent inventory resolves
ownership; helper tests do not unblock that gate.

Use only the documented disposable VM and its human-signed-in `agent` desktop.
One runner owns the desktop. Do not interact with the guest during a native
case. No pairing screenshots, UI trees, raw status text, approval codes, pending
secrets or credentials are retained.

## Host operator

Run `pairing-operator.ps1 -OperatorId <new-guid>` in a dedicated elevated Windows
PowerShell 5.1 console. Enter the dedicated guest credential privately in its
local dialog. Keep that console open while testing. Authentication is retained
only in that process. Close the console when finished.

The operator uses fixed commands from
`.artifacts/windows-acceptance/pairing/<operatorId>/commands/<commandId>.json`.
Publish a complete temporary file by renaming it on the same volume. Each command
has exactly these fields:

```json
{
	"schemaVersion": 1,
	"id": "00000000-0000-4000-8000-000000000001",
	"action": "Preflight",
	"case": "",
	"manifestPath": ""
}
```

The filename must match `id`. Responses are immutable files with the same name
under `responses`. Existing responses deduplicate commands. Never replace them.

Available actions:

- `Inspect` reads fixed staging ACL and reparse metadata without changing it.
- `Preflight` checks current package, process, enrollment and personal-root
  absence. With a Development server manifest, it also probes guest connectivity.
- `Install` stages and installs the exact retained package and public certificate
  documented in the skill reference. It refuses an existing product or staging
  directory. Public certificate trust is confined to the disposable guest.
- `RecoverInstall` observes the original installation after a collection timeout,
  verifies fixture hashes and saves its identity. It never repeats deployment.
- `Run` requires `case` and a running isolated server manifest. It reserves
  `pending.json` and request evidence before dispatching one limited Interactive
  scheduled task. It refuses another active case.
- `Collect` collects that same active run without dispatching it again. Result
  bytes pass a narrow schema/vocabulary validator before immutable retention.
  `hashes-<runId>.json` binds the retained request and result.
- `Diagnose` reserves a separate owned-process inspection before dispatch. It
  exports only fixed labels/HRESULTs and attempts normal cleanup without Pair.
- `CollectDiagnostic` retains that separate diagnostic and its hashes without
  replacing the original result. A successful cleanup also needs an independent
  process/enrollment inventory before pending ownership is released.
- `Restart` returns control for reviewed recovery while preserving pending-run
  ownership. A caller retaining its private credential can invoke the operator
  again with the same ID and `-GuestCredential`.
- `Stop` closes transport only after pending native ownership is resolved. It
  preserves the installed package and evidence.

A timed-out Direct session can remain busy. Later guarded exchanges can open a
fresh Direct session using its already retained credential. Never submit another
installation or native case merely because collection timed out. Pending native
ownership survives host exit, blocks other operator IDs, and can be collected
after reconnecting with the original operator ID. Task exit, graceful tray Quit,
successful final inventory, zero scoped agents and zero enrollment files are
required before the child declares cleanup complete.

## Cases and actual deadlines

`Run` accepts only `http-unchecked`, `production-http`, `cancel-pending`,
`server-expiry`, and `attempt-timeout`. These are unsuccessful cases; run them
before successful enrollment.

Start real disposable servers with `start-synthetic-server.ps1`. Use an explicit
local Hyper-V adapter address, unique port and new `-ManifestPath` directly under
`.artifacts/windows-acceptance`. Each launch creates new private state and a
private bootstrap-secret file. It adds no firewall or host trust rule.

- The ordinary expiry fixture uses the default `-PairingMinutes 10`. The runner
  observes the tray's expiry message. That alone does not establish server-side
  enforcement of the returned deadline.
- The UI attempt-timeout fixture requires `-PairingMinutes 20`, so server expiry
  cannot end the attempt before its real 15-minute cancellation timer. Leave the
  guest unlocked and let the local runner wait. Never alter clocks or database
  deadlines.
- `-Environment Production` retains actual HTTP refusal by middleware. The
  client displays a generic request error, so independently retain the real
  HTTP 400 `https_required` observation. Direct Production HTTP cannot return a
  successful bootstrap with `isDevelopment=false`; that additional client branch
  needs a separately documented controlled deployment fixture.

`-StopAfterSeconds` bounds only the launched server child, with a maximum of
1800 seconds. Choose enough time for setup, the actual challenge deadline and
collection. A manifest's `running` status records process launch, not HTTP
readiness.

`inspect-pairing-server.py --manifest <path> --output <new-evidence-path>` opens
the isolated SQLite database read-only and exports only pairing IDs, state,
creation/deadline times, device references and enrollment count. It never selects
display codes or secret verifiers. Collect terminal observations before beginning
another challenge, because ordinary server cleanup can delete terminal records.

## Limits

Native execution is required to validate the runner itself. Safe fixture tests
establish guards and serialization only. A generic request error, a retry wait,
or a tray expiry message does not prove a specific HTTP response, fresh server
challenge or server-side expiry without correlated server observations.

Approval and denial require the owner's authenticated dashboard on a second
physical device. A host browser does not close that path. Successful enrollment
with startup selected and cleared, separate user/policy Windows states,
reproducible native startup failures and first applied revision/hash remain
separate acceptance cases. This runner cannot close them through portable tests.

Export every pending result and its hashes before reset. Preserve the clean
checkpoints, shut down the guest normally and use the documented restore flow.
Do not manually unenroll repeatedly or replace evidence to make a case pass.
