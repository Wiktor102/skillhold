# Skill details redesign

Standalone dashboard work on `t3/redesign-skill-details`, started from
`9d4cd992f041a513334f4a0cb77dcfca815ade63`. HEAD and the merge base with
`origin/main` matched that commit at the start. The changes are in the existing
worktree. No implementation stage changed state.

The shared skill page puts sharing status and controls in the header and
computer delivery above the editor. Refresh still reloads the skill metadata.
Computer connection uses the existing deployment-report freshness threshold.
Missing reports or unavailable metadata show Unknown while the delivery column
describes the last known skill state.

Rename uses the same revision save as file edits, including the original base
revision and draft on retries. The dialog indicates when saving the name also
saves a file draft. When the server is unavailable, the name can be kept in the
browser draft. The existing stop-sharing confirmation still records the
retention choice. Starting from a stopped skill opens a linked computer copy
and uses the existing promotion flow for that copy.

The editor's Save and Discard controls appear with an unsaved draft.

## Checks

- `pnpm test` passed 188 web, 512 runtime and 111 tray tests. Windows skipped
  33 Unix-only runtime cases. The four focused web suites passed all 34 tests
  after the final computer-row markup change.
- The web build, typecheck, lint, formatting and `git diff --check` passed.
- Updated the existing browser scripts to use the new action and disclosure
  labels. Their JavaScript syntax checks passed.
- A focused Chromium run used an isolated server and two foreground Windows
  companions with disposable homes. It covered first publication, row
  disclosure, per-computer retention, rename, ZIP export, history, the
  stop-sharing confirmation, keep-all, and re-sharing from a computer copy.
  Keyboard checks covered opening and dismissing Actions and restoring focus.
  The menu fit at 390 and 320 pixels without horizontal page overflow.
- The final viewport captures show the [shared desktop view](../evidence/skill-details-redesign/shared-desktop.png),
  the [stopped skill at 390 pixels](../evidence/skill-details-redesign/unshared-mobile.png)
  and [Actions at 320 pixels](../evidence/skill-details-redesign/narrow-actions.png).
  Chromium confirmed the desktop sidebar stays pinned during document scroll.

## Computer row follow-up

The follow-up starts at `ef50e5b` on the existing PR branch. Its merge base
with `origin/main` is `5a837a337020fac3604c1f8628019677a01f3987`.

The row Actions button opens the computer's commands directly. The folder
icon shows the reported directories on hover, keyboard focus, or tap. Both
popovers leave the rows in place. Last-seen time appears under connection,
and delivery codes remain available from the corresponding status.

Chromium used a disposable server and synthetic computer reports to check
hover, pointer movement into the folder popover, keyboard dismissal, row
geometry and touch at 320 px. The captures show the [desktop folder popover](../evidence/skill-details-redesign/computer-folders-desktop.png)
and [narrow row Actions](../evidence/skill-details-redesign/computer-actions-narrow.png).
The web build, lint and tests passed. No stage state changed.

## Phone row compaction

Follow-up on PR #41 from published head
`021104202b1c2fd3bac5360c9c0194db9ec09801`, whose merge base with
`origin/main` is `9b9d5310ef8794db6c4ff61ee85e070656994088`. The change stays on
the same branch and does not rebase it.

At phone widths, row Actions becomes a three-dot control with a 44 by 44 px
target and its existing per-computer accessible name. Connection and delivery
labels sit beside their values when they fit, with word wrapping kept for narrow
fields. Desktop rules and the existing status, delivery error, recovery, folder
path, and keyboard markup stay intact.

The focused SkillDelivery test passed (6 tests), and Prettier passed on the CSS.
Browser checks at 320, 390, and 1280 px used synthetic rows with the current
component CSS. `pnpm dev` prepared missing development companions after an
initial package validation failure, then started its API and web servers. The
viewport capture used a separate web-only Vite server with injected synthetic
rows. At 320 px the Actions control measured 44 by 44 px, and three rows
including a long name, offline/attention state, and pending delivery fit
without horizontal overflow. The 390 px and desktop views kept the labels and
row actions clear. The visual check did not exercise the React interactions or
live API. All 11 GitHub checks on published head `45977a4` failed before
starting because the account's payments or spending limit needs attention, so
the PR has no remote CI result for this follow-up. No stage state changed.

## Stop sharing menu placement

Follow-up on PR #41 from published head
`617f1ad332ab9720936817687925358649829ca2`, whose merge base with
`origin/main` remains `9b9d5310ef8794db6c4ff61ee85e070656994088`. The change
stays on the same branch and does not rebase it.

Stop sharing moves into the skill Actions menu, directly above Delete shared
skill. Both use the existing danger color; the adjacent items share one
separator. Stop sharing keeps the existing `canChangeSharing` disabled check
and `StopSharingDialog`. The Actions menu returns focus to its trigger before
the dialog opens, so the dialog's native focus restoration returns focus there
when it closes. Start sharing remains in the header while sharing is stopped.

The SkillPage and StopSharingDialog tests pass (28 tests across 3 files), and
the full web suite passes all 188 tests. The web build, lint, and Prettier checks
pass. The production build reports the existing vendor annotation and large
chunk warnings. The menu-order test, dialog opening/cancel focus check,
dirty-draft disabled check, and stopped-state header assertion cover the
requested behavior. No stage state changed.
