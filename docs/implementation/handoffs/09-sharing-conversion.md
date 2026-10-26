# Sharing an existing personal skill

Date: 2026-10-26. This is a behavior correction after PR #22.

## Base and ownership

Branch `t3/fix-skill-sharing-conversion` uses its T3-bound worktree at
`/var/lib/t3code/worktrees/skills-sync/t3-fix-skill-sharing-conversion`.
Initial HEAD, fetched `origin/main` and merge base all matched exact commit
`c5f5e5c57a18a0131d0ae64cda14f9d868b0eca0`, the merge of PR #26. The working
tree was clean and no PR existed for this branch. This change targets `main`
directly, without a pending parent or stack. PR #15 and its branch are untouched.

The product decisions come from
[Managed Skill States and Checkboxes](t3-thread://v1/648016c2-36dd-433f-b1c7-c651fef73f6f)
and the accepted brief in
[the implementation thread](t3-thread://v1/mcp:42b426ba-8464-4399-929a-299fb2f1b4d0).
Sharing continues the discovered skill's identity. Only `HOME/.agents/skills`
receives automatic delivery; other personal roots retain independent originals.

The required GPT-6.1-Sol worker used provider `codex` with
`reasoningEffort=low`, confirmed through live orchestration capabilities. It
owned companion reconciliation and backend regression tests. The coordinator
owned React navigation, the failed-pull recovery regression, process/browser
acceptance, this handoff, combined diff review and final checks. No contracts,
migrations or generated types changed.

## Behavior and evidence

Clean owned folders are already excluded from filesystem discovery, but the
durable inventory retains their old discovery metadata and marks it missing.
Reporting that metadata as a separate personal skill makes an adopted folder
look like two independent skills. A pre-fix assertion reproduced this stale
missing entry. Equal-folder adoption itself already worked. Inventory reporting
now omits entries at the exact paths of verified clean owned folders. Dirty folders remain discoverable
and actionable. This does not delete files or merge unrelated identities.

Create upload receipts establish server publication. They no longer acknowledge
local application before the recoverable cache pull has run. Pull and deployment
adoption retain their own acknowledgement paths.

The browser waits for the returned identity to be published, then replaces the
local route with its shared detail route. While publication is queued, local
mutation controls are disabled. Failed commands retain their operation for retry.

New runtime coverage exercises the discovered `.agents/skills` folder through the
actual local-command relay, publication, in-place adoption, operation replay,
restart, a later paired computer and continued filesystem edits. It also checks
that edits after the frozen promotion snapshot remain a visible conflict with
both versions intact. Existing whole-folder equality, local exceptions,
retention, privacy and recovery tests remain authoritative.

A further real-server regression interrupts the first download after the Create
has been accepted and its outbox row retired. It verifies zero application
acknowledgements before materialization, then restarts, pulls and adopts the
unchanged original. There is one Create request and one eventual application
acknowledgement. Replaying the original share command returns its saved receipt.

The new `tests/end-to-end/sharing-conversion-browser-check.mjs` runs against
`stage05-fixture.py`. It clicks the actual sharing action, checks the stable
identity and shared-route navigation, verifies complete matching folders and
unchanged modification times on both computers, replays the operation, restarts
the source companion and checks filesystem and web-editor propagation. It uses
only the harness's disposable homes and isolated server state.

## Validation and limits

Coordinator acceptance used Node `26.12.1`, pnpm `11.9.0` and .NET SDK
`10.0.112`, with mandatory Husky hooks enabled:

- Locked `pnpm restore` passed and installed Husky.
- `pnpm build` passed, including API generation and portable .NET compilation
  with zero warnings/errors. Existing Vite chunk-size and SignalR annotation
  warnings remain.
- `pnpm test:dotnet` passed all 523 runtime and 47 portable tray tests. After
  adding the final failed-pull regression and optional transport-injection test
  helper, its focused Release run passed separately. It is one additional test,
  not a second full-suite run.
- `pnpm --filter @skillhold/web exec vitest run --maxWorkers=1` passed all
  138 web tests. Earlier concurrent runs hit existing asynchronous wait limits
  in unrelated tests. A first serialized attempt still timed out in setup;
  all eight App tests then passed independently and the final complete serialized
  run passed without test or timeout changes.
- `pnpm lint`, `pnpm api:check` and `pnpm contracts:check` passed. Contract
  validation checks three synthetic serialized event records; activity has no
  current C# producer and remains a schema-only check.
- Full `pnpm format:check`, scoped C# whitespace formatting for the final test
  additions, script syntax and `git diff --check` passed. Contracts and generated
  files have no diff.
- `sharing-conversion-browser-check.mjs` passed against the real isolated server
  and two foreground companions. Its Library screenshot was inspected and no
  browser errors occurred. The fixture and browser were stopped after acceptance.

The delegated worker's 68 sharing/inventory tests also passed, with the two new
conversion regressions rerun before handoff. The coordinator inspected the
complete production, test and documentation diff against the exact main base.

No real personal skill contents, companion credentials or shared development
database were inspected. The screenshot alone does not establish a second
physical folder or the cause of a persistent `revision_pending`, which was not
reproduced. Synthetic acceptance establishes the tested transition and recovery behavior, not the
uninspected computer's history.

Native Windows filesystem/lifecycle behavior, physical multi-computer operation,
Linux systemd lifecycle and running coding-agent reload remain unverified.
Portable acceptance closes no existing native or production gate. No merge,
release or real-companion installation is performed.

## PR and CI

[PR #27](https://github.com/Wiktor102/skills-sync/pull/27) is ready for review
against `main`, with implementation head
`67d6013d404d4f84b9f877982d385c2fc2e4e9d8`, whose exact parent is the main base
above. Its ordinary Husky hook successfully formatted five repository/web files
and four C# files. This documentation follow-up records publication and CI.

GitHub reported failures before any CI steps ran. The portable Linux .NET and
frontend check annotations both state that recent account payments failed or
the spending limit needs to be increased. Cloud CI is unverified; these are not
test failures from executed jobs. Local acceptance remains the evidence above.
