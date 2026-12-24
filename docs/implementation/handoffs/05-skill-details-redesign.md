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

## Phone title card correction

Follow-up on PR #41 from published head
`2d9a266384adef04413ac6803452e217b29d7adc`, whose merge base with
`origin/main` is `35639319da4f6b999cdb4264781b435c9394de11`. Work stays on
`t3/redesign-skill-details`; upper stack branches were not changed.

The mistaken phone Computers compaction from `7a533dc` is undone. The
responsive Computers CSS now matches that commit's parent, restoring the
original row labels and spacing and the aligned Actions control. The Stop
sharing menu change remains in place.

The phone title card uses tighter padding and gaps and a smaller readable title.
With only Actions, the title and control share a row. When Start sharing is
present, the long title gets the full row and the buttons sit together below it.
The existing 40 px button targets and desktop layout stay unchanged.

The 320 px and 390 px screenshots show both shared and stopped states with long
titles. They render the current production CSS classes with synthetic card
content, without the live React or API flow. Measured card heights were 142/164
px at 320 px and 121/142 px at 390 px for shared/stopped; desktop stayed at
101 px. Evidence: [320 px](../evidence/skill-details-redesign/title-card-mobile-320.png),
[390 px](../evidence/skill-details-redesign/title-card-mobile-390.png). The
focused SkillPage tests passed (27 tests across 2 files), as did the web build,
lint, and Prettier checks. The production build emitted its existing vendor
annotation and large-chunk warnings. No stage state changed.

### Sharing action icons

The shared skill header, computer rows, and local skill page use the same
ellipsis icon for their Actions dropdowns. Stop sharing uses a broken-link
icon. Chromium used synthetic API responses to check both shared-skill
dropdowns at 1280 px and 320 px, Escape dismissal, and horizontal overflow.
The screenshots are in `docs/implementation/evidence/skill-details-redesign`.
The follow-up is on PR #41 above `44db4ff`, with #38 and #44 based on their
respective parent PRs.

### Stable editor actions

The shared editor keeps one action row above the files: the Unsaved draft
pill hides with `visibility` when clean, and Save/Discard stay mounted and
disabled instead of mounting on the first edit, so the editor no longer
shifts down. Save keeps a minimum inline size across the Saving state.
The Discard confirmation and read-only behavior are unchanged. The fix is
commit `dc42fec` on PR #41 above `74b0d0b`; #38 and #44 were rebased onto
their parents afterwards with no content conflicts.
