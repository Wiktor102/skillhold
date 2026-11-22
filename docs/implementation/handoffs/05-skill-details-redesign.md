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
