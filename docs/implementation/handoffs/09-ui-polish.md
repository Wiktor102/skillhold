# Dashboard UI polish

Date: 2026-10-18. Existing [PR #15](https://github.com/Wiktor102/skills-sync/pull/15)
remains on `t3/ui-header-library-cleanup`, directly targeting `main` with no
pending parent or stack. The previous remote head was
`7e9aaa40908d4478cbf189ff6a4eee2ad2e0782f`. Its four commits were rebased onto
exact `main` head `08c1101f8a0e7bd4ead92dcbdb94406765ec948b`, which includes
automatic sharing PR #22. The rebase completed without conflicts. Local backup
`backup/ui-polish-before-20261018` retains the original branch.

The original static disk brand, removed footer, thin control borders and DEV
badge beside connection status remain. The polish now covers the newer Library,
computer inventory, shared/local skill details, sharing menus and retention
dialog, plus Activity, Conflicts, Settings and sign-in. Generic descriptions and
duplicated owner/scope labels are removed. Library search and dropdowns use one
aligned row with accessible names instead of visible redundant captions. Mobile
controls stack at full width. Device metadata uses ordinary sentence case.

Shared/local/computer action menus open beneath their triggers without shifting
the surrounding controls. Menu links and buttons share spacing and borders.
Retention-dialog actions align and wrap on narrow screens. Local metadata groups
each definition with its value. Previously unstyled buttons receive the existing
button tokens. Settings links to the current computer/update workflow instead of
describing the retired selection/promotion workflow.

The shared editor shows its saved/draft state once. Local editor buttons retain
the shared button typography and align Save to the right on desktop. Update
guidance keeps the offline queue explanation and shows one availability reason.
Activity keeps target/revision identifiers under delivery details, with reported
status visible. Repeated Settings update navigation is removed.

Safety instructions, state feedback, sharing semantics, local privacy, drafts,
deletion and offline behavior are unchanged. No contracts, generated API files,
migrations, installers or synchronization code changed.

Live orchestration confirmed `codex` / `gpt-6.1-sol` with `reasoningEffort=low`.
One substantive worker owned only `apps/web/src`; the coordinator owned the
rebase, combined review, final filter/metadata adjustments, acceptance,
screenshots and PR updates. Unrelated untracked `install.sh` and
`release-public-key.pem` were left untouched.

## Validation and evidence

Coordinator acceptance passed all 133 web tests, then the nine Skill Page,
seven Client Updates and one Activity test after the final copy/layout adjustments. `pnpm
build:web`, `pnpm lint`, Prettier checks for all web sources and changed documents,
and `git diff --check` passed. The server and portable agent builds passed with
zero warnings/errors to supply the current real-process fixture. The initial
attempt to disable OpenAPI generation was rejected by the project; the normal
server build passed and left the committed OpenAPI unchanged. Vite retains its
existing SignalR annotation and large-chunk advisories. No .NET test suite was
run for this web-only change.

The existing `skill-library-browser-check.mjs` passed against a fresh
`stage05-fixture.py` server with two disposable foreground companions. It verified
private supporting-file edits, read-only built-ins, automatic delivery, local
exceptions, keyboard save, remote-arrival draft preservation, retention and
computer inventory with no page errors. Its intermediate evidence is outside
Git under `/tmp/ui-polish-workflow`.

A separate capture pass used that real fixture and synthetic shared skills. It
checked accessible filter names and desktop alignment, page overflow at 1440 and
390 pixels, retention-dialog internal overflow, menus, and narrow layouts in
dark/light media settings. Refreshed committed screenshots are under
`docs/implementation/evidence/ui-cleanup`: Library, shared/local details, Devices,
sharing dialog and action menus at both widths, plus desktop Activity, Settings
and Conflicts. Dialog captures use the viewport; other captures show the full
page. Screenshots were visually reviewed. The coordinator made the final
filter/metadata, duplicate feedback, update guidance and local Save adjustments.

T3 `preview_open` returned: "This host blocks the sandbox T3's browser runs in
(AppArmor on Ubuntu 23.10+)." The documented standalone Playwright fallback was
used without changing host configuration. All content, credentials and device
homes came from isolated temporary fixtures. No real skill contents are shown.

CI is intentionally skipped at the owner's request. Existing native Windows,
physical-machine and production deployment gates remain open. Stage 10 has not
started. No merge, release, real-device enrollment or personal skill-folder
change is part of this work.

## PR #15 rebase, 2026-10-25

The existing `t3/ui-header-library-cleanup` branch was rebased from exact remote
head `6b1a034927dcd59dffd65fba84ee194913a8da0a` onto fetched `main` at
`e89d8a4ad8ec74965abbba508457e0248b614f1d`, including Stage 10 native Windows
installation and the Node security update. PR #15 still targets `main` directly,
with no pending parent or stack. Local backup
`backup/ui-polish-before-20261025` retains the original head. The five replayed
commits end at `ee331a4`; this documentation follow-up records acceptance.

Only `PROGRESS.md` conflicted. Resolution preserves main's merged Stage 10,
planned Stage 10A, Node maintenance and existing acceptance gates, plus this
branch's dashboard polish entry. The first four replayed commits are unchanged
in `git range-diff`; the fifth differs only in the progress-document resolution.
No additional product changes were needed. Main's native MSIX downloads,
graphical pairing/trust guidance, package-model update eligibility and manual
repair/rollback guidance remain alongside the UI polish and Linux onboarding.

An independent read-only `codex` / `gpt-6.1-sol` review with
`reasoningEffort=low` compared the original PR, newer main web changes and merged
source at `ee331a4`. It found no actionable issues or lost Windows behavior.
The coordinator resolved the documentation conflict, inspected the combined diff
and range-diff, and ran acceptance. No worker edited files.

Coordinator validation passed on Linux x64 using Node 26.12.1, pnpm 11.9.0 and
.NET SDK 10.0.112:

- `pnpm restore`, retaining the enabled Husky hook.
- `pnpm build`, including API generation, TypeScript/Vite and the portable .NET
  solution. The .NET build reported zero warnings and errors.
- `pnpm test:web`: all 136 tests across 26 files.
- `pnpm lint`, `pnpm format:check`, `pnpm api:check` and `git diff --check`.
- Generated API/OpenAPI files and lockfiles remain unchanged.

Vite retains its existing SignalR annotation and large-chunk advisories. No new
browser capture, .NET test run or native Windows acceptance is claimed for this
rebase. The screenshots above retain their original capture date. Stage states
and native/production gates remain unchanged. Unrelated untracked `install.sh`
and `release-public-key.pem` were left untouched. The push uses an explicit
force-with-lease against the original remote head above.

## Device card follow-up, 2026-10-25

This follow-up starts at exact PR #15 head
`ea8a01c0fea0c4546ef6fe10588e1eba198b998d` on
`t3/ui-header-library-cleanup`, directly targeting `main` at
`e89d8a4ad8ec74965abbba508457e0248b614f1d`. There is no pending parent or
stack. PR #24 changes the Windows companion and does not introduce this web
layout. Stage states and native/production acceptance gates are unchanged.

The requested models ran through T3 delegation with disjoint file ownership in
the shared checkout. Codex `gpt-6-luna`, `reasoningEffort=xhigh`, flattened the
metadata in DevicesPage and its CSS. Codex `gpt-6.1-sol`,
`reasoningEffort=low`, owned DeviceDeployments, the new DeviceStatus component,
their CSS and focused component tests. The coordinator integrated the header,
updated existing tests, inspected the combined diff, ran acceptance, captured
browser evidence and committed with the obligatory formatting hook enabled.

- `4be3a6c` groups agent version, enrollment, last seen and protocol, removes
  the connection disclosure and inset metadata backgrounds, and keeps capabilities
  nearby. Pairings use the same flat layout. Last seen remains the heartbeat
  timestamp; it is not relabeled as proof of synchronization.
- `48bbb69` collapses both skill sections by default, counts the rows actually
  displayed after filtering and supplies compact empty states. The header pill
  is the single device connectivity status. Its hover/focus/click popover contains
  inventory time, reported delivery problems, pending reports and retry guidance.
  Escape and outside interaction dismiss it; keyboard navigation and narrow
  viewport placement work. The existing heartbeat, degraded/error and revocation
  rules remain authoritative independently of inventory loading/failure.

`available` is emitted after a successful scan in
`packages/agent-adapters/LocalSkillInventory.cs`, then serialized by
`apps/agent/DeploymentCoordinator.cs`. The device row now says
"Present in last inventory". It does not claim that delivery succeeded, that a
coding agent loaded the skill or that the device is currently reachable.
Typography, capability/count pill styling and skill-row structure retain the
existing design. No contracts, generated files, sync logic or migrations changed.

Coordinator checks passed with Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.112:
all 142 web tests across 27 files, `pnpm build:web`, `pnpm lint`, Prettier for
changed web sources and `git diff --check`. The first suite run exposed four
old assertions for removed Ready/attention paragraphs; those tests now exercise
the collapsed sections, preserved exception links and absence of duplicate
status. The complete suite then passed. Vite retains its existing SignalR
annotation and chunk-size advisories. No .NET tests were needed for this web-only
follow-up.

T3 collaborative preview worked for this pass. The existing isolated
`stage05-fixture.py` harness ran a real server and two foreground companions,
using only temporary synthetic skill folders. Checks covered collapsed defaults,
shared empty state, local metadata/link display, hover and focus popovers,
Escape dismissal, keyboard disclosure activation and no page/popover horizontal
overflow at 1280 and 390 CSS pixels. Light and dark appearances were inspected;
the saved captures use browser-emulated dark appearance. Evidence under
`docs/implementation/evidence/ui-cleanup`:

- `devices-cards-desktop.png`: flat metadata and collapsed skill sections.
- `device-status-desktop.png` and `device-status-mobile.png`: compact status details.
- `device-skills-mobile.png`: slim empty state and reported local skill.

CI remains intentionally skipped with `[skip ci]`. This pass did not rerun the
full historical editor/sharing workflow or native platform acceptance. No merge,
release, real-device enrollment or personal skill-folder change occurred.

## Local skill header menu, 2026-10-25

This follow-up starts at local head
`502de6c1622ec96a0c02441ebe5310994cc8d866` on PR #15, directly targeting
`main`, with merge base `e89d8a4ad8ec74965abbba508457e0248b614f1d`.
There is no pending parent or stack. Existing Devices work was left untouched.

The local skill's three-dot control now sits beside its title. Its dropdown is
positioned outside document flow, with uniform rows, a divider and red deletion
text. Outside pointer interaction, Escape, action selection and keyboard focus
leaving the control close it. Escape returns focus to the trigger. Ordinary Tab
navigation reaches links and buttons. Existing action availability and deletion
confirmation remain. Read from computer retains its content position and size.

A delegated `codex` / `gpt-6.1-sol` worker with `reasoningEffort=low` owned the
local page, menu component, styles and interaction test. The coordinator reviewed
the combined diff and ran acceptance with Node 26.12.1 and pnpm 11.9.0.
All 142 web tests across 27 files, production web build, workspace lint,
changed-file Prettier and `git diff --check` passed. The worker independently
passed all 10 local page tests. Existing Vite chunk-size and SignalR annotation
advisories remain.

T3 collaborative browser checks used a mounted local page with synthetic query
cache data, without signing in or reading skill contents. At 1280 and 390 CSS
pixels, Read from computer had identical bounding rectangles before and after
menu toggles; the open dropdown stayed within the viewport with no horizontal
overflow. Narrow layout was visually inspected. This checks rendering and menu
geometry, not authenticated command execution. No contracts, migrations or
synchronization behavior changed. No stage state or native acceptance gate changed.
