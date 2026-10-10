# ADR-0010: Unresolved platform checks

- Status: Open checks recorded for the foundation stage
- Date: 2026-09-21

## Context

The foundation can define boundaries before every host and UI is available, but a written decision is not proof that an OS behavior works. This record keeps unverified claims visible instead of turning them into silent support promises.

## Checks still required

| Area                                                               | Current evidence                                                                                                 | Required evidence                                                                             | Owner or stage       |
| ------------------------------------------------------------------ | ---------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------- | -------------------- |
| Linux portable .NET restore, build, and tests                      | Passed locally on Ubuntu 24.04 x64 with SDK 10.0.112 on 2026-09-21                                               | Repeat in hosted CI after a remote is configured                                              | Stage 00 PR          |
| Linux frontend install, API drift, lint, tests, and build          | Passed locally with Node 24.18.0 and pnpm 11.9.0 on 2026-09-21                                                   | Repeat in hosted CI after a remote is configured                                              | Stage 00 PR          |
| Windows portable .NET restore, build, and tests                    | Not run here                                                                                                     | Run the same solution on `windows-latest` and record the result                               | Main agent, stage 00 |
| Windows tray                                                       | No tray project is present in this slice                                                                         | Add a separate project and build job only when it exists; verify its platform APIs on Windows | Stage 06             |
| Windows Task Scheduler lifecycle                                   | Not tested                                                                                                       | Verify enrollment, restart, login, logout limits, and recovery with a normal user             | Stage 06             |
| Linux user systemd and authorized lingering                        | Not tested                                                                                                       | Exercise a real systemd-capable host and record when elevation is needed                      | Stage 06             |
| Symlink, junction, copy, case, Unicode, and reserved-path behavior | Not tested against both filesystems                                                                              | Run fixture-based deployment tests on Linux and Windows                                       | Stages 03 and 04     |
| SQLite and filesystem crash recovery                               | Not tested                                                                                                       | Inject termination at every journal transition on both supported OS families                  | Stages 02 and 03     |
| Native Windows notifications and quiet settings                    | No tray is present                                                                                               | Verify interactive toast delivery, grouping, activation, and recovery                         | Stage 06             |
| Release signing, hosted installers, and update rollback            | No production trust setup                                                                                        | Use disposable fixture keys in tests, then document real signing and hosting prerequisites    | Stages 06 and 07     |
| Browser accessibility and narrow layout                            | T3 browser checked live data, routes, focus outline, and 375px overflow; recording ID is in the stage 00 handoff | Run a full automated accessibility and contrast audit when stage 05 completes the dashboard   | Stage 05             |

## Decision

Until the checks above have evidence, documentation must use "not tested", "not present", or "unverified". CI job definitions may reserve a check, but a green workflow that skips an absent project is not evidence for that project. The main stage handoff may update this table with commands, runner names, and dates after the checks run.

## Consequences

- Release and platform claims remain limited to the environments actually exercised.
- A later handoff has a concrete checklist instead of a vague "platform support pending" note.
- The Windows tray stays isolated from portable Linux builds until its project and native dependencies exist.
