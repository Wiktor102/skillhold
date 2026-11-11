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
