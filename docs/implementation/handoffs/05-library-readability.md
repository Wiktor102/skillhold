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
