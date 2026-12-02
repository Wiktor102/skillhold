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

## Built-in disclosure

This follow-up starts at PR #51 head `92eb0fae5133cad0ea0391ea86093d2f1d95cc87`.
Checking **Show built-in skills** opens the Built-in group in the default type
view. Users can still collapse it. Direct links with `?builtins=1` open the group.

Chromium at 390px verified the checkbox, manual collapse, re-enabling the filter,
and the direct link against the disposable server and a synthetic Codex built-in.
All 234 web tests passed, along with type checking, lint, and formatting.
