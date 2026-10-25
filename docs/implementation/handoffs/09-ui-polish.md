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
