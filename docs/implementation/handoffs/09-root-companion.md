# Root-owned Linux companion maintenance

Date: 2026-10-13. Branch `maintenance/root-companion` in the T3-bound isolated
worktree starts directly from `main` at
`369f9b048888ba78481b746c68820f48524604f3`, the merge of cleanup PR #18.
PR [#21](https://github.com/Wiktor102/skills-sync/pull/21) targets that exact
`main` base, with no stack or pending parent. Implementation commit is
`bdb5f03`; the follow-up records this PR link only. Stage 10 remains planned. No migration or shared HTTP/event contract changes.

## Behavior and decisions

Linux companion installation accepts explicit `--allow-root` independently of
development trust and HTTP. Without it, root remains refused except for the
existing disposable `--development --no-systemd` fixture path. Root server
installation remains refused. Windows lifecycle is unchanged.

An opted root companion uses root-owned agent and updater system units under
`/etc/systemd/system`, with `User=root`, explicit `HOME`, recorded `PATH` and
discovery environment, `After=network.target` and `multi-user.target` startup.
User installations retain user scope and authorized lingering. Foreground
scope records no automatic startup. Root home and installation ancestry must
be root-owned, protected and free of symbolic links. A sticky temporary parent
is allowed for disposable roots; a writable leaf is refused.

One shell systemctl helper selects scope and checks the system manager's exact
loaded `FragmentPath` before changing a root service. One unit writer replaces
separate client/server/updater generation. A single C# controller replaces
launcher/engine user-systemd assumptions, validates unit ownership and recorded
root home, and applies the same loaded-unit check to root launch/stop/restart.
Its small Linux statx interop checks UID/mode because .NET exposes file modes
but no ownership UID. Existing user updater metadata remains readable.

One private `install-context.json` beside the existing application marker holds
account UID, root authorization, home, roots, scope, unit directory and discovery
environment. This is needed even when a foreground install has no updater.
Update configuration adds only `systemd-system` and optional `accountHome` to
its existing record. The retained lifecycle helper resolves its own context;
a separately downloaded script uses `--install-root` for relocated installs.
Other accounts and conflicting path/scope overrides fail. In particular,
`--no-systemd` cannot bypass stopping an installed service during uninstall.
The service PATH stays recorded while installer tools use the caller's PATH.

Development refresh snapshots context and the retained installer with the
existing release, helper, units and trust/configuration transaction. Repair also
restores the updater recovery unit. Uninstall removes owned registration and
updater configuration while retaining credentials, data, edits and conservative
unrecognized helper files. Data retention and device revocation stay separate.
Signing, transport, pairing, update locks, schema compatibility and rollback
continue to use their existing policies.

Canonical installation, development, onboarding, deployment and operations
text was edited in place. Historical handoffs retain their original policies
and branch relationships. No additional discovery implementation was needed:
a disposable Linux root process confirmed current-user discovery respects HOME
and Claude/OpenCode environment overrides.

## Delegation and review

Two gpt-6.1-sol workers at low reasoning effort owned disjoint installer/test
and updater/test files. A third low-effort worker reviewed the diff read-only.
The coordinator owned integration, canonical guidance, maintenance state and
acceptance. Independent review caught unsafe root path ancestry and persisted
PATH drift. Coordinator review caught default-target ordering and a foreground
flag bypass of recorded service scope. These were corrected with regression
coverage. No worker changed shared contracts, migrations or generated output.

## Acceptance and limits

Pinned Node 24.18.0, pnpm 11.9.0 and .NET SDK 10.0.112 were used.
Coordinator local acceptance passed locked restore, full build, 114 web tests,
388 portable .NET tests including 10 updater cases, the complete Linux installer
suite, development guards, three package tests and ten formatting-hook cases.
Lint, formatting, generated API drift and synthetic event-schema checks passed.
Root production fixtures used an embedded synthetic release pin over disposable
HTTPS. Unit syntax/order was checked with offline `systemd-analyze verify`.
No native systemd registration was needed for those checks.

The first concurrent web run failed an unrelated editor's asynchronous textbox
lookup; the full rerun with two workers passed all 114 cases. An overlapping
build/process run timed out awaiting the replaced agent's live PID after the
healthy journal. The sequential process rerun passed real replacement, offline health/reconnect,
failed-start rollback, tampered artifact refusal, queued cancellation, killed
helper recovery at restarting and rolling-back, OS executable refusal,
incompatible-state rejection and interrupted transfer. Identity, local-only
content and pending edits survived. These use process lifecycle, so they prove
shared updater behavior without claiming native root service acceptance. Tests were not weakened to hide these failures.

Against the exact main base, handwritten production changes add 294 net lines
and regression tests add 286. Production diff adds 459 and deletes 165 lines.
The added code records the installation even without updater metadata, proves
root path/unit ownership, and selects the existing user/system lifecycle. The
shared unit writer and scoped controllers delete superseded copies. There is no
second root installer/updater pipeline or discovery implementation. Documentation
and generated output are excluded from these code counts; generated output has
no diff.

CI is intentionally skipped at the owner's explicit request because the CI
budget is exhausted. Commits carry `[skip ci]`; no workflow was dispatched.
Portable checks do not establish Windows native behavior or real Linux boot,
logout, lingering, reboot or successful system-service update recovery. No
prepared disposable systemd VM was used. No host service was started or
reloaded. No personal skills, real enrollment, release publication or PR merge
occurred.

## Fixture incident

During worker acceptance, an opted-root foreground fixture selected the system
unit directory before disabling systemd. It wrote a synthetic
`/etc/systemd/system/skillhold-agent.service` pointing exclusively at that
fixture's `/tmp` executable/config/data, and changed `/etc/systemd/system` to
mode 700. The worker verified the exact marker and fixture ExecStart before
removing the file and restored the directory to 755. The coordinator confirmed
755 and absence of both Skillhold units. No updater unit, live manager command,
service start or daemon reload occurred. The original directory mode was not
recorded, so 755 is a conventional restoration, not proven original state.

The installer now selects the system directory only for system scope. The
fixture exports a disposable fallback for system directories, then verifies
root foreground defaults stay under its temporary HOME and never create that
fallback. Final acceptance used the corrected, frozen source.

## Review follow-up

The 2026-10-14 review fixes start from PR head
`71e0600cfedb5a25bc6501f58902f8416c53c460`, still directly based on
`369f9b048888ba78481b746c68820f48524604f3` with no pending parent.
gpt-6.1-sol workers at low reasoning effort used separate T3 worktrees for
installer, updater and follow-up changes. Each finding has its own commit or commits,
all carrying `[skip ci]`. The coordinator cherry-picked and reviewed their work.

- Effective root unit validation is in `1999ca4` and `9791ad9`. Both controllers
  inspect loaded account, executable, environment and fragment settings, and
  reject drop-ins. Installer operations preflight both present companion units.
  `15119b5` and `a5e45cd` correct parsing for real systemctl output, including
  omitted empty environment-file properties and literal percent expansion.
  `3280d70` decodes the installer's effective environment with systemd's
  double-quoted escape rules; fixtures cover spaces, quotes, backslashes,
  dollar signs, backticks and Unicode discovery values without evaluation.
- Incomplete first-registration fallback is in `a939376`; `ca781da` makes its
  verification requirement explicit. Older contexts remain conservatively
  registered, and enrolled or active installations cannot switch to foreground
  operation. `b734ccb` preflights a fresh install before writing state, so an
  unavailable-manager failure can retry with `--no-systemd` while the manager
  remains unavailable. Existing partial installations still need affirmative
  inactivity and disabled-startup evidence. Missing manager replies do not
  prove service inactivity.
- Interrupted context writes are corrected in `5be7d06` with private unique
  temporary files, cleanup on failure and atomic replacement.
- Empty optional discovery overrides are omitted in `1f31866`; PATH remains
  required, and reload keeps the same default behavior.
- Updater directive parsing and named policy checks are in `41f0685`.
- Named context transport and one discovery environment allowlist are in
  `4070982`. Context values remain data and are never evaluated as shell code.

Coordinator checks passed all 394 portable .NET tests, including 16 updater
cases, the complete installer suite with offline unit verification, development
installer guards, shell syntax, workspace lint, formatting and diff checks. A
separate read-only gpt-6.1-sol-low review of `71e0600..3280d70` found no remaining
findings. The working tree has no generated-output changes. Review
checked mock serialization against
[upstream systemd v255](https://github.com/systemd/systemd/blob/v255/src/systemctl/systemctl-show.c)
and caught omitted empty properties before publication. Native systemd
operation remains unverified. No CI was dispatched or rerun.
The coordinator confirmed the host system unit directory remains mode 755 and
neither Skillhold system unit exists there. No host service operation occurred.

## Partial-install review follow-up

The two additional findings on 2026-10-14 start from the exact reviewed PR head
`bd720c4ec0d2b93866028cac68a309a5507a9526`. At the start of this pass,
`maintenance/root-companion-fallback-fixes`, its parent local branch
`maintenance/root-companion`, and the remote PR head all matched that commit.
The PR still targets `main` at
`369f9b048888ba78481b746c68820f48524604f3`, which is also the merge base.
There is no pending parent or stack. The fixes preserve the existing history.

- P1, [shared system-unit directory fallback](https://github.com/Wiktor102/skills-sync/pull/21#discussion_r4268884191),
  is fixed in `7bb922abb519f051dcf51d19858bdf0388e5f862`. After the existing
  enrollment and inactive/disabled companion checks accept fallback, unit output
  moves to `<installRoot>/foreground-units`. The original shared directory,
  both inactive registrations and updater configuration remain untouched.
  Signed HTTPS root regressions check directory mode 755, exact unit and unrelated
  file contents, private foreground permissions, retained pending data and helper
  repair. They also verify both manager probes and absence of lifecycle mutations.
- P2, [pre-created empty application roots](https://github.com/Wiktor102/skills-sync/pull/21#discussion_r4268884203),
  is fixed in `75bed6429a3a14c4924ce2dbff61aa6d10b679b6`. Fresh preflight checks
  ownership/context metadata and requires an absent or genuinely empty directory.
  Existing context, enrollment and companion-unit checks remain conservative.
  Signed HTTPS user/root regressions prove that unavailable-manager preflight
  writes no application, configuration, data or unit state and permits foreground
  retry while that manager remains unavailable. Hidden files in nonempty unowned
  roots are preserved and the roots are refused.

Two gpt-6.1-sol workers at low reasoning effort owned one issue and its tests
each in separate worktrees. The coordinator integrated P1 by fast-forward and
P2 from worker commit `496a6019c5175641eb2e333b6548fbfc03e0a1a5`, preserving
both independent test blocks at their shared insertion point. Both regressions
failed against the starting installer in worker checks. The coordinator reviewed
the combined diff; a separate read-only low-reasoning review found no remaining
correctness findings. No migrations, shared contracts or generated files changed.

Coordinator local acceptance passed pinned `pnpm restore`, the full
`sh tests/install/test-install.sh` suite including offline unit verification,
`sh tests/install/test-development-guards.sh`, shell syntax and diff checks,
workspace lint, repository formatting and `pnpm api:check`. All 16 updater tests
passed with `dotnet test tests/Skillhold.Runtime.Tests/Skillhold.Runtime.Tests.csproj
--configuration Release --no-restore --filter FullyQualifiedName~UpdaterTests`.
Each issue commit includes its tests and `[skip ci]`; mandatory hooks remain
enabled. Maintenance evidence is recorded in a documentation follow-up.

All tests fenced units into disposable directories and used mocked manager
calls. This pass performed no host service operation and did not write to the
host system-unit directory or personal skills. Real systemd boot, logout,
lingering and native service update recovery remain unverified, as do the
existing Windows and physical-machine gates. CI was not dispatched or rerun.
No new PR, merge or release publication occurred. Stage 10 remains planned.
