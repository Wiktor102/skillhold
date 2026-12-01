# Library readability follow-up

2026-11-28. The branch `t3/library-readability-redesign` started at `main` commit
`9b9d5310ef8794db6c4ff61ee85e070656994088` and fast-forwarded to its PR base,
`35639319da4f6b999cdb4264781b435c9394de11`. This is a standalone follow-up to
the dashboard and editor work.

GPT-6 Luna at extra-high reasoning owns the main implementation. GPT-6.2 Sol
reviews the combined diff, runs acceptance and files the PR.

## Decisions

- The Library is the skill index. It opens with Shared expanded and Local
  collapsed. Type and Computer grouping use the same entries, sorted by skill
  name. A shared skill appears once even when its delivery is reported by
  several computers.
- Independently managed local skills keep their own links and owning computer.
  The built-in toggle includes system and plugin-owned skills for inspection.
- Devices retains pairing, updates and computer status. Shared skill details
  retain per-computer delivery and recovery actions.

An active shared skill's original folder is still available under its delivery
details. The Library lists the original independently after sharing ends.
Delivery problems appear on the canonical Library entry, including stopped
sharing that still needs recovery.

## Evidence

The screenshots use the real development server and two paired foreground
agents with synthetic skill names and content.

- [Default type grouping](../evidence/library-readability/library-by-type.png)
- [Computer grouping with built-ins enabled](../evidence/library-readability/library-by-computer.png)
- [Mobile search across same-name local skills](../evidence/library-readability/library-search-mobile.png)

The complete web suite passed all 180 tests with one worker. The Release .NET
build, 48 focused inventory and discovery tests, and all 111 tray tests passed.
The full portable runtime test run ended before it reported a result.

The production web build, lint, web formatting and generated API checks passed.
The browser walkthrough passed against two paired agents, including read-only
built-ins, local editing, shared delivery attention and collision resolution,
draft preservation, stop-sharing retention, and the Devices layout. Separate
desktop and narrow browser checks verified grouping, keyboard expansion, search
and built-in visibility.

## Shared compact lists, 2026-11-29

The Library follow-up starts at `06e6ef2bf70f813fa80bb7cac7124eccd1e7919e`.
PR #51 now builds on Activity PR #50 at
`2d07611b377839f2f8be39b3bf991b91f094063f`, which builds on the shared list PR
[#52](https://github.com/Wiktor102/skills-sync/pull/52) at
`0a3b7911da7f307b1436ca62b5a225abf34191aa`. Both original PR heads remain in
the branch history.

Library supplies its own counts, rows and disclosure state to the shared list.
Rows still link to skill details. Searching opens matching groups and restores the
previous disclosure state when cleared.

A GPT-6.2 Sol worker at low reasoning effort migrated the Library view. The
coordinator verified desktop list alignment across the two tabs, keyboard
disclosure, mobile search for same-name skills, computer grouping and built-in
visibility in Chromium with a disposable server and two synthetic agents. The
refreshed captures show the stacked layout. This is a dashboard follow-up with no
implementation stage changes.

## Devices shortcut review, 2026-12-01

This follow-up starts from published PR #51 head
`f369f31414edcc5e9235ac9b2aae9b40f1863184`. Its published base in Stack #53 is
Activity PR #50 at `2b43542b5843ce1fb2b70a588f6c3c4a8d3fe965`, above shared
compact lists PR #52 at `638e82b13c11eb2f8acda5c32285a8e94d64d45f`.

**View skills** on an enrolled computer opens its expanded group in Library.
The computer filter shows that device's local inventory. Choose **All computers**
to return to the full Library, including the Shared group. The URL stores
grouping, device ID, search, built-in visibility and the live or deleted filter.
A stale device link prompts for another selection. A plain Library URL opens
the default type grouping.

A GPT-6.2 Sol worker implemented the Devices link and its tests. The
coordinator implemented Library navigation and verified the combined change.
Chromium used a disposable server and two paired Linux fixture agents. Both
card links opened the right group. Direct navigation, reload, browser Back and
the skill page's Library link preserved the selection and filters. A stale
device link recovered through **All computers**. A search with no matches
showed the computer-specific empty state. Editing the search kept an open
create draft intact, and leaving Library still prompted for confirmation.
The shortcut also worked at 390 px, and the filtered view fit at 320 px.

All 233 web tests passed, including same-name computers, offline cards and
revoked cards. The production web build, web lint and changed-file Prettier
check passed. Release builds supplied the server and agents for the browser
check.

- [Devices card links](../evidence/library-readability/devices-view-skills.png)
- [Selected computer on desktop](../evidence/library-readability/library-selected-computer.png)
- [Restored filters at 390 px](../evidence/library-readability/library-selected-computer-narrow.png)
