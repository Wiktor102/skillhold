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

## Library card hierarchy, 2026-10-25

This bounded follow-up starts at local head
`687c0ae50811e26c350d0db63fb106586d08b9f8` on PR #15, directly targeting
`main`, with merge base `e89d8a4ad8ec74965abbba508457e0248b614f1d`.
There is no pending parent or stack. The user subsequently requested committing
this follow-up together with automatic local skill loading.

At the user's request, delegated Codex `gpt-6-luna` with
`reasoningEffort=xhigh` owned only LibraryPage, its stylesheet and existing
tests. Skill names now stand alone as the prominent titles. Existing scope,
built-in source/agent and computer labels sit beneath in smaller muted body
type. Names and metadata wrap independently. Routes, filters, descriptions and
status meanings are preserved. The coordinator reviewed the entire follow-up
diff; no contracts, generated files or synchronization code changed.

Coordinator acceptance with Node 26.12.1 and pnpm 11.9.0 passed all 142 web
tests across 27 files, `pnpm build:web`, workspace lint, changed-file Prettier
and `git diff --check`. Existing Vite annotation and chunk-size advisories
remain. A standalone Playwright mounting attempt did not initialize because
of test-harness module interop; desktop/mobile browser verification is not
claimed. No .NET tests were needed for this presentation-only change. No stage
state or native/production acceptance gate changed.

## Automatic local skill read, 2026-10-25

This follow-up starts at exact local head
`e822afee0cdb60d07d2655557126d11557082c95` on PR #15, directly targeting
`main`, with merge base `e89d8a4ad8ec74965abbba508457e0248b614f1d`.
There is no pending parent or stack. Existing uncommitted Library card changes
are included alongside this follow-up in the user-requested commit. Neither
follow-up is pushed by this commit-only request.

The user explicitly approved treating navigation to a local skill as the request
to read it. This supersedes the separate read-button interpretation in the
shared brief. The page automatically requests its files once the owning computer
is online and the session has a CSRF token. Offline or revoked computers cannot
be read. Loading and errors remain visible; failed requests can retry with the
same operation ID. A deliberate reload remains available after loading, and is
disabled while a draft is dirty. Metadata polling never re-reads the files.

Each computer/skill route has its own editor session. Changing routes clears the
previous editor, and late responses from that session cannot populate the new
one. Reads still use the owning computer's existing command endpoint; no
canonical-library storage, sharing, contracts or migrations changed.

A delegated Codex `gpt-6.1-sol` worker with `reasoningEffort=low` owned only the
local page and its behavior tests. The coordinator reviewed the combined diff,
updated the two browser workflows to rely on automatic loading, and ran acceptance.
Stage states and native/production acceptance gates remain unchanged.

Coordinator validation used Node 26.12.1 and pnpm 11.9.0. Production web build,
workspace lint, changed-file Prettier, browser-script syntax and `git diff --check`
passed. The full web suite passed 146 tests and failed one existing unrelated
SkillFilesEditor overlapping-upload test, which still searches directly for the
Executable checkbox after the preceding editor change moved it into File options.
All 15 local-page tests passed. The build retains the existing SignalR annotation
and chunk-size advisories. Browser workflows were updated and syntax checked,
but were not executed; no new browser or native acceptance is claimed.

## Consistent skill detail layout, 2026-10-25

This follow-up starts at exact local head
`d1b9806e2fc1d8b789313ce5a2c710f5194fcc01` on
`t3/ui-header-library-cleanup`, the branch for
[PR #15](https://github.com/Wiktor102/skills-sync/pull/15). It targets `main`
directly with no pending parent or stack. The local `origin/main` and merge base
at implementation time are both `c5f5e5c57a18a0131d0ae64cda14f9d868b0eca0`.
The user requested implementation and a local commit; this follow-up is not pushed.

Local skill details now use the shared page's existing CSS through CSS Modules
composition. Both use the same width, breadcrumb, boxed header, saved/draft pill
and name/save row above the file editor. Read/reload belongs to the header.
Computer status and source location are collapsed below the editor, alongside
the existing accessible sharing/deletion menu. Ownership stays visible under
the title. The saved pill appears only after a successful read. Success and
waiting feedback also use the shared page's styles.

The existing automatic reads, local relay endpoints, retry operation IDs,
offline/revoked/session guards, read-only skills, draft/discard behavior and
sharing rules remain. Shared details keep their existing appearance. No
contracts, generated output, migrations or synchronization code changed.

A delegated Codex `gpt-6.1-sol` worker with `reasoningEffort=low` owned the local
page, stylesheet and existing behavior tests in the shared checkout. The
coordinator reviewed the combined diff, adjusted feedback and footer wrapping,
and ran acceptance. An existing upload test still assumed that Executable and
Remove file were always visible; its interactions now open and close File
options while retaining the overlapping-upload preservation assertions.

Coordinator validation used Node 26.12.1 and pnpm 11.9.0. All 147 web tests
across 27 files passed, together with the production web build, workspace lint,
changed-file Prettier and `git diff --check`. Vite retains its existing SignalR
annotation and large-chunk advisories. No .NET tests were needed for this UI change.

Standalone Playwright exercised the real server and two disposable foreground
companions through `stage05-fixture.py`, using synthetic content only. It checked
matching shared/local header geometry and input height, Save above the editor,
draft status, disabled dirty reload, confirmed discard and explicit reread,
and a supporting-file save that changed only the owning computer. At 1440 and
390 CSS pixels, menus stayed inside the viewport, Escape returned focus and
light/dark pages had no horizontal overflow or page errors. Desktop, mobile and
menu screenshots were visually inspected under
`/tmp/local-skill-layout-evidence`. Existing inventory-revision feedback remains
visible when the reported inventory revision differs from the loaded revision.
These checks do not establish native or production acceptance. No stage state changed.

## Delivery waiting states and locations, 2026-10-26

This follow-up starts at exact local head
`f520df14923446f12b2e07c7b536a3d2417981f6` on
`t3/ui-header-library-cleanup`, the branch for
[PR #15](https://github.com/Wiktor102/skills-sync/pull/15). Its current merge base
with `origin/main` is `c5f5e5c57a18a0131d0ae64cda14f9d868b0eca0`.
The sharing conversion investigation is assigned to a separate GPT-6.1-Sol xhigh
thread on `t3/fix-skill-sharing-conversion`, starting from `origin/main` in its
own T3 worktree. The owner will review and merge that PR before PR #15 is
rebased. This follow-up does not change the current base or synchronization.

Normal delivery observations with status `pending` and reason `revision_pending`
or `publishing_local_version` no longer show Needs attention. A shared predicate
keeps skill delivery, computer inventory, computer status counts and Library row
filtering consistent. Conflicts, failures, local invalid/conflicted entries and
unknown delivery errors remain actionable. Diagnostic codes stay available in
collapsed details, and normal pending delivery remains visible.

Location details label the reported parent as Shared skills directory and
reported individual paths as Original skill folder or Skill folder on this
computer. They retain the actual reported spelling and original edit link.
The UI does not construct or claim an observed skill path from a canonical name.

A delegated GPT-6.1-Sol low worker owned the web predicate, four consumers and
regression tests. The coordinator reviewed the combined diff and owns this
handoff and acceptance. No contracts, generated files, migrations, server or
companion behavior changed. Stage state and native/production gates remain open.

Standalone Chromium mounted the actual bundled React components with synthetic
query-cache data at 1280 and 390 CSS pixels. Both normal wait reasons stayed
pending across skill delivery, computer inventory and the status popover, while
the Library retained one shared row. Unknown errors and failed/conflicted
observations remained actionable. The reported paths and collapsed codes were
checked, and light/dark screenshots were visually inspected with no horizontal
overflow or page errors. Evidence is under
`/tmp/skillhold-delivery-ui-evidence`. This rendering check uses no live account,
real skill content, server mutation or companion; it does not validate sharing
completion or native behavior.

Coordinator acceptance used Node 26.12.1 and pnpm 11.9.0. The full web run
passed 164 of 167 tests, including every affected regression file. Three unchanged
tests failed while waiting for the lazy editor, conflict variants and bootstrap
DEV link. A single-worker retry of the editor and conflict files passed eight
tests and failed those two cases again, with a test timeout and an unresolved
loading state. Their implementation and test files have no diff from the starting
head. The cause is unconfirmed; no test timeout or assertion was relaxed, and a
clean full-suite result is not claimed. The worker's earlier focused run passed
all 38 affected tests, typecheck, lint and formatting. The production web build
passed with its existing SignalR annotation and chunk-size advisories.
Coordinator workspace lint, changed-file Prettier and `git diff --check` also
passed. CI remains intentionally skipped for this UI PR. No .NET suite was run
for this presentation change.

## Connection loss follow-up, 2026-11-11

This local follow-up starts at exact head
`e0c23e76736681adfe8961daa916fede4cd306ca` on
`t3/ui-header-library-cleanup`, the branch for
[PR #15](https://github.com/Wiktor102/skills-sync/pull/15). It targets `main`
directly, with no pending parent or stack. The local `origin/main` and merge base
are `8bbc4101815cddedbde33a2a5edeecb3307f4e06`. This follow-up belongs to the existing PR #15 branch. No implementation stage
or native/production gate changes state.

A browser-to-server outage now has one subdued connection banner and a real
Retry now control. Cached Library rows, computer inventory and skill details
remain visible after failed refreshes. Repeated transport errors in page
sections and session checks are suppressed. Device labels show the last known
heartbeat while disconnected. Server-dependent controls are disabled; navigation
and draft editing remain available. Existing local command operation IDs and
uncertain-result retry controls remain intact.

Transport failures and browser offline events feed a shared connection context.
A session probe retries every five seconds while unavailable, with one probe in
flight. Returning online or choosing Retry now also rechecks the session. Recovery
refreshes mutable queries and failed initial snapshots, retaining successfully
cached immutable revisions and snapshot hashes. Concurrent socket and HTTP
recovery do not cancel each other's requests. Older responses cannot override
newer failures. Recovery requires a session response so metadata requests cannot
repeatedly trigger each other during a partial outage. A brief restored message
clears automatically. Socket-only interruption has separate live-update wording
and keeps working HTTP controls available.

HTTP errors and invalid responses remain specific errors. An actual signed-out
session or HTTP 401 still locks the retained editor and opens reauthentication;
a later transport failure does not unlock it. Availability does not replace the
session's CSRF token or imply authentication. Read/reload and mutations require
connectivity, while metadata recovery does not reread already loaded local files,
replace unsaved buffers or replay mutations.

One delegated Codex `gpt-6.1-sol` worker with `reasoningEffort=low` owned the
request notification, initial provider, App integration and banner. The
coordinator refined recovery ordering and provider lifetime, integrated the
pages and controls, split context exports for Fast Refresh, added regression
coverage, reviewed the combined diff and ran acceptance. The delegation made no
commits or remote changes. Existing local-page fixtures were corrected to use
the current Skill name label, loaded revision and returned sharing identity.
No contracts, generated files, migrations, server or companion logic changed.

Cached data remains the current browser query cache; this does not implement a
persistent offline library or promise that a page can load after an offline
reload. No new browser recording, screenshot, real-server outage exercise or
native acceptance is claimed. The behavior checks exercise the real React
routes, request layer and query cache with synthetic transport responses.

Coordinator acceptance passed using Node 26.12.1 and pnpm 11.9.0:

- All 184 web tests across 30 files, including real route/request/query-cache
  outage, cached Library/Devices, local draft, HTTP-only loss, socket-only loss,
  real session expiry, automatic/manual recovery, cancelled requests and
  out-of-order response regressions.
- The final 13 App reconnect and layout tests after keeping the retry label
  stable for accessible status announcements.
- Production `pnpm build:web`, workspace `pnpm lint`, full
  `pnpm format:check` and `git diff --check`. Changed files were formatted again
  after final edits. Vite retains its existing chunk-size advisory.

One acceptance attempt timed out during the first lazy editor import while
running alongside the build. Its initial-load wait now permits five seconds;
recovery and draft assertions are unchanged. The final complete suite passed.
No .NET tests were needed for these web-only changes.

## Compact skill file explorer, 2026-11-20

[PR #33](https://github.com/Wiktor102/skills-sync/pull/33) started at
`a217d4d4a5f4f5a405f162f925f54af850a7ae4c` and was rebased onto
`d3b70400fb584addfb889ad5407fd399391b485b` on main. The Stage 08 browser test
keeps the base branch's offline Refresh assertion and selects files in the tree.
A GPT-6.1-Sol worker at low reasoning effort owned the UI. The coordinator capped
indentation, polished the orange selection and verified the combined changes.

The explorer replaces the dropdown and starts on `SKILL.md` with folders closed.
Add, rename and upload reveal the affected file. Chromium verified keyboard
disclosure and selection, both themes, and a nested save at 390 px. Equal-size
captures show the synthetic skill [before](../evidence/file-explorer/before.png)
and [after](../evidence/file-explorer/after.png).

All 185 web tests, the web build, lint, formatting and the Stage 08 browser
suite passed. The stopped-sharing, skill-library and sharing-conversion
scripts reached their editor checks and later timed out waiting for a Devices
link, a Ready status and a shared Library row, respectively.

## Sidebar icons

The `t3/sidebar-option-icons` branch targets `main` directly from
`5a837a337020fac3604c1f8628019677a01f3987`. Inline SVGs add icons to the four
navigation links and Sign out. The icons inherit the control text color.
At 480 CSS pixels and below, the navigation icons sit above their labels.

All 186 web tests, the production web build, lint and changed-file formatting
passed. Chromium verified the active link, keyboard navigation and Sign out at
1280, 390 and 320 CSS pixels using synthetic API responses. The
[dark sidebar screenshot](../evidence/sidebar-icons/sidebar-dark.png) shows
the production web build with those fixtures. This presentation change leaves
the implementation stage status unchanged.

## Inline SKILL.md frontmatter editor, 2026-11-21

Branch `t3/inline-skill-frontmatter-editor` targets `main` directly with no
pending parent or stack in [PR #38](https://github.com/Wiktor102/skills-sync/pull/38).
No implementation stage changes state; native and production acceptance gates
remain open.

An earlier revision on this branch rendered the details as a separate React
panel above a body-only code pane. Review feedback rejected that presentation
as a separate form, so the branch now edits frontmatter inline in the single
shared Markdown document: the same left edge, typography, baseline spacing,
scrolling and editing canvas as the body. A one-short-description skill is
exactly four editor line heights (`---`, `name`, `description`, `---`).

`SKILL.md` files gain a CodeMirror extension
(`apps/web/src/editor/skillFrontmatter.ts`) with no extra panel, duplicate
editor, toolbar or permanent help: subtle key/delimiter tinting, a small `+`
affordance on the closing delimiter that opens a blank line with key
completion, Tab through value starts into the body (Shift-Tab back), click at
character, and type-to-complete keys (`key: ` applied so values start after
colon and space, harness-specific notes on `allowed-tools`/`compatibility`,
nested `author`/`version` inside a metadata map). Only the caret and the open
completion take emphasis. Because the document is never rewritten, comments,
order, unknown keys, nested blocks, invalid in-progress drafts and the body
survive every edit; `apps/web/src/editor/frontmatter.ts` keeps only the
split, suggestions and key validation behind it. The preview pane again shows
the full file, and the earlier `skill-library`/`stage08` script adjustments
were reverted: single-document editing preserves the existing workflows, and
both scripts are byte-identical to `main`.

Coordinator validation used Node 26.12.1 and pnpm 11.9.0: all 214 web tests
across 32 files (19 new extension tests lock mapping, Tab stops, completion
targets, option building, decoration order and the `+` insertion against the
mockup offsets), the production web build, workspace lint, full
`format:check`, `api:check` and `git diff --check` pass. No contracts,
generated files, migrations, server or companion code changed, so no .NET
suite was run.

Standalone Chromium drove the real Vite build with synthetic fixtures only
and no page errors: the four-line block matches the body line height and
computed `line-height`, click-to-character edits, Tab through values into the
body and back, `+` plus typed-prefix insertion, nested metadata completion,
save/reload round-trip and zero horizontal overflow at 390 CSS pixels.
Evidence under `docs/implementation/evidence/skill-frontmatter`: the full
editor at rest (`frontmatter-editor.png`), the open completion
(`frontmatter-complete.png`) and the narrow page (`frontmatter-narrow.png`).

## Review follow-ups on PR #38, 2026-11-21

The owner reviewed the inline revision (read-only comment plus two
unresolved threads, both confined to `frontmatter.ts`) and both are
addressed on the same branch.

Block-scalar truncation: `findFrontmatterClose` now tracks literal/folded
block scalars (`|`, `>`, chomping and indent variants, trailing comments)
and skips delimiters until indentation returns to the header level, so an
inner `---` stays content. Blank lines never end the scalar. The shared
finder backs `splitFrontmatter`, the extension map and completion targeting
alike; quoted multiline scalars remain out of scope by design. New tests pin
the reviewer's exact truncation example plus chomping, `...`, dedent
resume, blanks-in-scalar and the unindented close.

Skill-name validation: `validateSkillName` enforces the Agent Skills slug
rules (lowercase/digits/hyphens, 1-64 chars, no edge or double hyphens,
quote-aware) and the extension surfaces failures as a soft inline warning
on the name value — amber tint with dotted underline and the rule as a
tooltip — without blocking edits. Other keys keep the charset check. The
parent-directory match is deliberately out of scope: the editor owns file
content, not the directory the skill was discovered in; that check belongs
where name and directory meet (creation/sharing), noted as a follow-up.

Coordinator validation used Node 26.12.1 and pnpm 11.9.0: full web suite
(57 editor tests), production build, workspace lint, full `format:check`,
`api:check` and `git diff --check` pass; no .NET changes, so no .NET suite.
Standalone Chromium re-verified the full flow plus the warning state
(deliberate invalid slug flags with its message, editing otherwise
unaffected) with no page errors, and the PR keeps resting, focus,
completion, warning and narrow captures.
The temporary harness page and its check script were removed; only the
screenshots remain. The full server/companion harness was not executed
here.

## Discoverability pass, same branch and PR

Review feedback liked the integrated revision but found the affordances
invisible at rest: the bare `+` read as typed text and values only looked
interactive on hover. The same CodeMirror extension now carries resting cues
with no change to the document text, editing model or line rhythm. A real
`+ field` pill button with outline, readable label and keyboard focus sits on
the closing delimiter; editable values get a low-contrast rounded tint that
hugs the text and deepens on hover and on caret focus (with a fine
underline); keys stay plain YAML and the delimiters stay quiet, with a short
inset accent spanning exactly the managed lines so the Skillhold-owned block
reads apart from the Markdown body. The `+` button joins the Tab order
(values, affordance, body, and back), keeping caret placement and raw source
untouched; read-only files keep cues but no button.

Two implementation defects surfaced while verifying and are now locked by
tests: decoration ranges must be added in ascending order (a sorted-span
helper plus a unit test), and the global 2.5rem button height plus
CodeMirror's line-end break had to be neutralized so the closing line keeps
its 19px line height (the four-line measurement guards it).

Coordinator validation used Node 26.12.1 and pnpm 11.9.0: full web suite,
production build, workspace lint, full `format:check`, `api:check` and
`git diff --check` pass. Standalone Chromium against the real Vite build,
synthetic fixtures only, verified resting discoverability from a plain
screenshot first, then hover strengthening by computed tint, keyboard focus
of the affordance, Tab traversal values-button-body in both directions,
click-at-character edits, prefix and nested completion, save/reload and the
390px narrow layout with no page errors. Evidence under
`docs/implementation/evidence/skill-frontmatter`: the full editor at rest
(`frontmatter-editor.png`), keyboard focus on the affordance
(`frontmatter-focus.png`), the open completion (`frontmatter-complete.png`)
and the narrow page (`frontmatter-narrow.png`).

## Review follow-ups on PR #38, 2026-11-21

The owner reviewed the inline revision (read-only comment plus two
unresolved threads, both confined to `frontmatter.ts`) and both are
addressed on the same branch.

Block-scalar truncation: `findFrontmatterClose` now tracks literal/folded
block scalars (`|`, `>`, chomping and indent variants, trailing comments)
and skips delimiters until indentation returns to the header level, so an
inner `---` stays content. Blank lines never end the scalar. The shared
finder backs `splitFrontmatter`, the extension map and completion targeting
alike; quoted multiline scalars remain out of scope by design. New tests pin
the reviewer's exact truncation example plus chomping, `...`, dedent
resume, blanks-in-scalar and the unindented close.

Skill-name validation: `validateSkillName` enforces the Agent Skills slug
rules (lowercase/digits/hyphens, 1-64 chars, no edge or double hyphens,
quote-aware) and the extension surfaces failures as a soft inline warning
on the name value — amber tint with dotted underline and the rule as a
tooltip — without blocking edits. Other keys keep the charset check. The
parent-directory match is deliberately out of scope: the editor owns file
content, not the directory the skill was discovered in; that check belongs
where name and directory meet (creation/sharing), noted as a follow-up.

Coordinator validation used Node 26.12.1 and pnpm 11.9.0: full web suite
(57 editor tests), production build, workspace lint, full `format:check`,
`api:check` and `git diff --check` pass; no .NET changes, so no .NET suite.
Standalone Chromium re-verified the full flow plus the warning state
(deliberate invalid slug flags with its message, editing otherwise
unaffected) with no page errors, and the PR keeps resting, focus,
completion, warning and narrow captures.

## SKILL.md preview follow-up on PR #38

The follow-up starts at `b0d71b0c1a44ecaefe72019ee6409157ed8accc0` on the
existing PR branch. The PR targets `t3/redesign-skill-details` at
`b21d749ff15ddfbdc1844aeff446ebd2d39098f6`, which is also the merge base.

Preview now renders the body of a skill with closed front matter, using the
same block boundaries as the editor. An unclosed block shows a prompt to close
it in the editor. Preview uses the unsaved draft, and supporting Markdown
continues to render as before.

All 232 web tests, the web build and workspace lint passed. A focused Chromium
check at 390 px with synthetic files verified the body-only preview, the
unclosed-block message, switching back to the unsaved draft, and rendering a
supporting Markdown file. No implementation stage changed state.

## PR #38 rebase, 2026-11-27

Rebased the eight editor PR commits from the previous redesign branch onto
`t3/redesign-skill-details` at `b06b7947c8fd7de94245e9616f06e1072170ecc0`.
The previous PR head was `4f31a7885eb9c0e5ed13857819c052b2f12bb194`, based on
the old redesign tip `37db560722ed0869e58fb9dd4ce324ef40c8f78f`.

The handoff was the only conflict. It keeps the base branch's sidebar icons
entry and the PR's editor notes. The PR patch outside this handoff is identical
before and after the rebase.

With Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.404, `pnpm restore`,
`pnpm build` and `git diff --check` passed. The build covered API generation,
the production web bundle and the portable .NET solution. Generated files
matched the committed versions.

Lint and all 232 web tests passed. The web suite used
`pnpm test:web --maxWorkers=1` after parallel runs timed out on UI queries.
Validation covered the Linux workspace build and web tests.

## Compact skill file controls, 2026-11-22

The Files row puts a small add menu above the file tree. Text-file creation
and rename share a file path dialog. Rename is in File options for supporting
files. The upload actions use the existing file and folder pickers.

Branch `t3/compact-skill-file-controls` starts at PR #38 head
`70026b76dde0d363404cb9c190b3004232379669`. Its GitHub base is
`t3/inline-skill-frontmatter-editor`. No implementation stage changed state.

Chromium against an isolated server verified keyboard focus and dismissal,
nested creation and rename, duplicate path errors, multiple file uploads,
nested folder uploads, read-only controls, and the 320-pixel layout. The
saved server revision preserved the uploaded paths, binary bytes, and
executable flag. Preview, download, and removal also passed. Local web build,
lint, typecheck, and 38 focused tests passed. GitHub Actions was skipped.

The same synthetic skill appears in the [before screenshot](../evidence/skill-file-controls/before.png),
[after screenshot](../evidence/skill-file-controls/after.png), and
[open add menu screenshot](../evidence/skill-file-controls/add-menu.png).

PR [#44](https://github.com/Wiktor102/skills-sync/pull/44) was rebased from
`79b7be6accdacdfd6bb194290e83025ecbe76154` onto PR #38 head
`b0d71b0c1a44ecaefe72019ee6409157ed8accc0`. Only the compact file-controls
commit was replayed. The shared popover keeps hover and keyboard behavior
for computer details and passes compact styling to the Add files button.
The full web and portable .NET build, lint, generated API check, and all 232
web tests passed. Browser and native acceptance were outside this
rebase check. The commit retains its original `[skip ci]` marker.

PR #44 was rebased again from `9b233807978538eed8d548bb12492b6e33b934c8`
onto PR #38 head `188fb6536598a3e36b5321ac6004c7fe87b259e3`. The editor
retains the base branch's body-only SKILL.md preview and this branch's file
menu and dialogs. The local web and portable .NET build and all 13
SkillFilesEditor tests passed. GitHub Actions was skipped.

## PR #44 rebase, 2026-11-27

Rebased the two file-control commits onto PR #38 head
`d3f1891d61911d394c4e02736fa34ef83f0346d6` on
`t3/inline-skill-frontmatter-editor`. The previous published PR head was
`f340e439108c3fd87bc42c68e583cb492dea5cc4`. The local commits matched the
published patches. The handoff was the only conflict, and both PRs' entries
were kept. The file-control code and screenshots match the published patches.

`pnpm restore`, `pnpm build`, `pnpm api:check`, `pnpm lint`,
`pnpm test:web --maxWorkers=1` and `git diff --check` passed with Node 26.12.1,
pnpm 11.9.0 and .NET SDK 10.0.404. The build covered API generation, the web
bundle and the portable .NET solution. All 233 web tests passed. Browser and
native Windows checks were outside this rebase. No implementation stage
changed state.

## Skill details stack rebase, 2026-11-28

Rebased the three published branches in order. Their GitHub base branches
remain the same.

| PR  | Previous published head                    | New base                                   |
| --- | ------------------------------------------ | ------------------------------------------ |
| #41 | `1a2c3cdec4958768d3fcf56977b94e476ff62e3d` | `9b9d5310ef8794db6c4ff61ee85e070656994088` |
| #38 | `f026482378c0919f575954513d221e8f9f529073` | `021104202b1c2fd3bac5360c9c0194db9ec09801` |
| #44 | `504eff6f7c2674f113c6a3098a9c14cd2826b677` | `643df6b8be3b4f9e0f9b494406f8ca7ddf2d2298` |

The sole conflict was in `tests/end-to-end/stage08-process-check.py`.
Main's PR #48 already uses the same fixed path and waits for deployment
acknowledgement before reading the target. Kept main's version and dropped
the superseded `8493616` commit from PR #38. Range diffs matched all 21 other
patches. No implementation stage changed state.

The Linux workspace passed restore, the web and portable .NET build, API
drift checks, lint and the Prettier check. All 233 web tests passed with one
worker after two timeouts in the initial run alongside the build. The Stage 08
process check passed on Linux with two current-build clients. Browser and native
Windows checks were outside this rebase.

## Stack 43 follow-up rebase, 2026-11-29

Rebased the three layers in order without conflicts. Each PR keeps its
existing base branch.

| PR  | Previous published head                    | Rebased onto                               |
| --- | ------------------------------------------ | ------------------------------------------ |
| #41 | `18a811f54f1e3b7098f8044aabf9b2232d11e2fb` | `35639319da4f6b999cdb4264781b435c9394de11` |
| #38 | `ccda849ea6207acbb547e86171a6b90b5c57b93e` | `2d9a266384adef04413ac6803452e217b29d7adc` |
| #44 | `68d41546566929fc4236d25a9975bf935aef733b` | `ab46a607facec0d4d4054d1f21e846fdfed37049` |

Range diffs matched all 27 published patches. PR #41 also updates the
existing library browser check to open Actions before stopping sharing
and wait for both computer inventories on Devices.

All 234 web tests passed on the serial rerun after the initial Preview
loading timeout. The web build, portable .NET build, lint, Prettier and
generated API checks passed. The library browser check passed with Chromium
against a disposable server and two current-build companions. It covered editing,
delivery, conflict handling, stop-sharing retention and both computer
inventories. Native Windows acceptance was outside this rebase.

## Stack 43 rebase after the phone title card correction

PR #41 kept its published head `44db4ff76857b559534f139e849e59499b8094c5`
on `main` at `35639319da4f6b999cdb4264781b435c9394de11`.

| PR  | Previous published head                    | Rebased onto                               |
| --- | ------------------------------------------ | ------------------------------------------ |
| #38 | `ab46a607facec0d4d4054d1f21e846fdfed37049` | `44db4ff76857b559534f139e849e59499b8094c5` |
| #44 | `4c15e934e3a1f8097df514eba5344ee617b605d5` | `e04319c4894c96c5dc1e976d82c26f647f4d1aee` |

Both layers rebased without conflicts. Range diffs matched all 16
published patches. The correction changes only the phone title card and
restores the earlier Computers styles. The first web run passed 233 of
234 tests. The setup screen timed out in that run and all nine App tests
passed on an isolated rerun. The viewport evidence is in the
[Skill Details handoff](05-skill-details-redesign.md#phone-title-card-correction).
