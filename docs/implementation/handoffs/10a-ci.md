# Stage 10A CI repair, 2026-11-11

PR [#24](https://github.com/Wiktor102/skills-sync/pull/24) remains draft.
This follow-up starts at exact local and remote PR head
`02ef07cf4d52dd51a79816b2c87f9ff842f8e85c`. Its current `main` base and merge
base are `8bbc4101815cddedbde33a2a5edeecb3307f4e06`, with no pending parent.
Preexisting uncommitted pairing infrastructure and changes in PROGRESS and the
main Stage 10A handoff are preserved and excluded from this follow-up.

## Failures and changes

The owner authorized one CI pass after quota renewal. Each of the six existing
failed workflows received one failed-jobs retry on the existing head. The old
jobs had never started because GitHub reported payment/spending restrictions.
The owner subsequently requested that any further CI use be limited to relevant
checks. This follow-up requests no additional CI executions and uses `[skip ci]`
on its commit to avoid another full suite on push.

- [Tray job](https://github.com/Wiktor102/skills-sync/actions/runs/40339377090/job/130424199477):
  locked restore with `win-x64` rejected portable dependency lockfiles with no
  runtime identifier. The isolated tray job now uses ignored
  `packages.release.lock.json` files and unlocked RID-specific restore, matching
  the existing native packaging workflow. Portable CI retains locked restore;
  no committed lockfile or generated source is edited.
- [Browser job](https://github.com/Wiktor102/skills-sync/actions/runs/40339377001/job/130424184136):
  pinned Playwright 1.58.2 refused the runner's Ubuntu 26.04 image before any
  browser assertion. Both workflows using that tooling now pin Ubuntu 24.04.
- [Installer job](https://github.com/Wiktor102/skills-sync/actions/runs/40339377108/job/130424249058):
  spoofing shell `id` did not make Python's filesystem ownership checks run as
  root. CI now explicitly runs the disposable shell suite as real root with
  passwordless sudo and `/tmp`. The suite checks actual identity before creating
  fixtures and removes the misleading root `id` mock. Production ownership
  checks are unchanged. Systemctl remains mocked and fixture state is temporary.

## Ownership and validation

Two `gpt-6.1-sol` low-reasoning workers owned the tray workflow and Linux fixture
fix respectively. The coordinator owned browser workflow changes, reviewed the
combined five-file implementation diff and ran acceptance checks. No migration,
contract, application behavior, installation or desktop acceptance changed.

Passed locally:

- Worker restore with SDK 10.0.112 and the corrected tray command, followed by
  real Release `win-x64` self-contained publish. The coordinator independently
  repeated publish with `--no-restore`; actual XAML/native publish succeeded.
- All three packaging tests in `tests/install/test-package.py`.
- Complete `tests/install/test-install.sh`, using actual root in WSL Ubuntu and
  copies of the two source scripts under a private `/tmp` source directory.
  The suite reported success with systemd user-manager behavior explicitly
  unverified. No real service-manager or user-skill integration was tested.
- Shell syntax, YAML parsing and focused workflow assertions, scoped Prettier,
  and `git diff --check`.

The browser acceptance scenario was not rerun locally. Corrected hosted CI has
not executed on this follow-up. Historical results retain their original source
and scope. Stage 10A's native, Windows 10, accessibility, pairing/startup and
production acceptance gates remain open; implementation stage state is unchanged.

## Remaining old-head failures

This follow-up starts at `ed44a97`, directly after the repair above, on the same
base. It handles two more failures from the already authorized CI attempt on
`02ef07c`; no additional CI run is requested. The same two low-reasoning workers
owned the Linux assertion and Windows help harness respectively; the coordinator
reviewed the combined diff and independently ran the focused checks.

The [Development onboarding job](https://github.com/Wiktor102/skills-sync/actions/runs/40339377094/job/130424234946)
passed real LAN downloads, verified installation, approved pairing, two-client
sync and offline outbox preservation through reinstall/restart/reconnect. It
then expected obsolete `user systemd is unavailable` wording from a fixture that
explicitly sets `--no-systemd`. That selects scope `none` and refuses stop before
probing any real manager. The assertion now checks the actual disabled-scope
diagnostic and reports exit status/stderr on failure. The coordinator exercised
the actual helper and installer under WSL with both available and unavailable
mock managers, confirming refusal without either mock being called. The full
LAN suite has not been rerun on the changed assertion.

The [Windows native job](https://github.com/Wiktor102/skills-sync/actions/runs/40339377215/job/130424222406)
passed native compilation, package creation, signing and signature verification.
After dismissing the verified help dialog, the launched process exited with code
zero, but a subsequent global process query reported a tray owner. **This native
residual-process failure remains unresolved.** The old log contains no process
identity, so it does not establish whether the result is a real surviving owner
or an enumeration issue. A safe non-UI fixture did not reproduce a retained-handle
explanation. No application fix or native pass is claimed.

The help harness now releases its verified exited launch handle before inventory
and reports only PID, session ID, exit state and executable-match Boolean if any
tray entry remains. It still rejects all reported tray processes, including
exited entries and different executables; diagnostics do not relax acceptance.
Raw paths, command lines and exception text are excluded. Safe actual Windows
PowerShell 5.1 tests cover empty/running/exited/different/unreadable inventory,
in addition to the existing help-content/dismissal/bounded-exit harness tests.
No product launch, desktop installation or trust change was performed locally.

Portable .NET Linux and both real server/two-client process jobs passed in the
old-head CI attempt. Hosted verification of these follow-ups and the native
residual-process diagnosis remain outstanding. Both repair commits skip CI to
respect the owner's quota constraint. Stage 10A remains draft.

## Local signing-tool discovery, 2026-11-11

Manual startup from `d9bf782c334ba39ff2dd8966fa1773e6dfe20a89` failed after
MakeAppx succeeded: PATH selected Squirrel's bundled SignTool instead of the
installed Windows SDK, and SignerSign returned `0x80080209`. The base remains
`8bbc4101815cddedbde33a2a5edeecb3307f4e06`. SDK discovery now prefers an existing
x64 tool in the highest numeric installed Windows SDK version, with PATH retained
only as a fallback for custom SDK installations. No app behavior changes.

A low-reasoning worker owned the discovery change and regression tests; the
coordinator reviewed the diff, independently passed all 13 packaging policy tests
and completed an actual Development package build with SDK 10.0.26100.0 tools.
The existing signer completed signing and trusted signature verification, and
release-manifest verification passed. Sequence 9 was consumed by the failed
user build; successful validation used sequence 10. No certificate, trust,
installation, desktop, VM or CI changes were performed. A subsequent clean-source
package refresh uses a further increasing sequence so manual downloads identify
the committed source. Signing success closes this local build failure only.
