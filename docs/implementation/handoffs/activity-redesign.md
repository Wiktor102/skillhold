# Activity page redesign

Date: 2026-11-28. Branch `t3/redesign-activity-page`, based on `main` at
`35639319da4f6b999cdb4264781b435c9394de11` (PR #49). The branch began at
`9b9d5310ef8794db6c4ff61ee85e070656994088` and was fast-forwarded to the updated
main head before filing. This is a standalone dashboard improvement; stage state
and acceptance gates do not change.

The Activity page now presents changes as compact date-grouped rows with time,
skill, event and source. Revision IDs stay collapsed until requested. The former
"Current delivery" section is now "Delivery status," grouped by device with
connectivity at the device level and applied state beside each skill. Target and
revision metadata remain available in a details disclosure. The layout uses the
existing page, typography and color tokens and stacks cleanly on narrow screens.

No API, contract, migration or synchronization behavior changed.

## Validation and evidence

- `pnpm build:web` passed. Existing Rollup annotation and large-chunk warnings
  remain.
- `pnpm lint`, Prettier checks for the changed web files and `git diff --check`
  passed.
- `pnpm --filter @skillhold/web exec vitest run src/pages/ActivityPage.test.tsx`
  passed (1 test).
- The full `pnpm test:web` run was started alongside the build and lint. Several
  unrelated time-sensitive tests failed while the host was under load; the run
  was stopped before completion. The full suite is not claimed as passing.
- A fresh browser session used the disposable Stage 05 server and two synthetic
  devices. Four synthetic shared skills appeared in the timeline, and delivery
  reached Applied on both devices. The dark desktop capture fits the timeline and
  delivery rows in one 1280x800 viewport. At 390px, the document had no horizontal
  overflow. The fresh browser capture had no console errors. The fixture was
  stopped and its temporary data removed.

Screenshots:

- [Desktop](../evidence/activity-redesign/activity-desktop.png)
- [Mobile](../evidence/activity-redesign/activity-mobile.png)

## Shared compact lists, 2026-11-29

The Activity follow-up on PR #50 starts at
`3a74fd5c09f943278aa602e965e60111625318fe`. Its parent PR is
[#52](https://github.com/Wiktor102/skills-sync/pull/52) at
`0a3b7911da7f307b1436ca62b5a225abf34191aa`, based on `main` at
`35639319da4f6b999cdb4264781b435c9394de11`.

Date and delivery groups use the same React layout as Library. Event and delivery
labels align at the right. Revision and delivery disclosures sit below the skill
name where their contents have more room on phones. The existing queries and
delivery status logic stay in Activity.

A GPT-6.2 Sol worker at low reasoning effort migrated the Activity view. The
coordinator integrated the component and verified the combined stack in Chromium
with a disposable server and two synthetic agents. The focused Activity test and
typecheck passed. The refreshed captures show the stacked layout. Keyboard checks
opened both disclosures at 320px with no horizontal overflow or page errors.
