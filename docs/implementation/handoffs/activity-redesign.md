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

## History and Delivery tabs, 2026-12-02

[PR #50](https://github.com/Wiktor102/skills-sync/pull/50) advances from its
published Activity head `2b43542b5843ce1fb2b70a588f6c3c4a8d3fe965` in Stack #53.
Its base is [PR #52](https://github.com/Wiktor102/skills-sync/pull/52) at
`638e82b13c11eb2f8acda5c32285a8e94d64d45f`. Downstream
[PR #51](https://github.com/Wiktor102/skills-sync/pull/51) was checked at
`92eb0fae5133cad0ea0391ea86093d2f1d95cc87`.

History opens at `/activity`, and Delivery opens at `/activity?view=delivery`.
Delivery puts computers with actionable reports first and keeps ordinary
pending reports in the original order. Shared skill rows lead to the affected
computer in Skill Details, where the existing version choices are available.
Target, desired and applied revisions, and the delivery code are in Details.
The Activity queries, Refresh button, and error handling are shared by both tabs.

GPT-6.2 Sol at low reasoning implemented the Skill Details destination and its
focus regression test. The coordinator reviewed that change, implemented the
Activity tabs and recovery links, and ran the checks below.

- Chromium 158 used the disposable Stage 05 server and two paired Linux agents.
  A same-name skill in Fixture A's temporary personal root produced
  `conflict/versions_differ` while Fixture B reported Applied. Delivery showed
  Fixture A first even though the Devices API returned it second.
- Verified the default and direct URLs, browser reload, Back and Forward,
  Activity Refresh requests, and keyboard navigation. Enter opened Revision
  and Space opened Details. At 320px and 390px the page had no horizontal
  overflow. The tabs, disclosures, and recovery link were at least 44px tall
  at narrow widths.
- The recovery link scrolled to and focused Fixture A's Skill Details row at
  desktop and mobile widths. Reloading the skill URL focused the same row.
  Choosing **Keep this computer's version** on mobile preserved the local
  file byte for byte. The agent reported Local, and Activity removed the
  recovery link and restored the original computer order. The browser reported
  no page errors during the verified flows.
- All 236 web tests passed on the Activity branch, along with `pnpm build:web`,
  `pnpm lint`, `pnpm api:check`, and changed-file Prettier and diff checks.
  The web build retained its existing Rollup annotation and chunk size warnings.
- The changes applied cleanly to the published Library head in a detached
  worktree. Type checking and all 236 combined web tests passed. In Chromium,
  the Devices **View skills** shortcut opened the selected computer in Library,
  kept that filter on reload, and the Activity link opened History.
- Before this update, GitHub Actions on PR #50 had reported a billing or spending
  limit. The checked PR #51 head had one failing Portable .NET Windows job.
  This follow-up validates the dashboard with synthetic Linux agents.

| View     | Desktop                                                                | Mobile                                                               |
| -------- | ---------------------------------------------------------------------- | -------------------------------------------------------------------- |
| History  | [History desktop](../evidence/activity-redesign/history-desktop.png)   | [History mobile](../evidence/activity-redesign/history-mobile.png)   |
| Delivery | [Delivery desktop](../evidence/activity-redesign/delivery-desktop.png) | [Delivery mobile](../evidence/activity-redesign/delivery-mobile.png) |
