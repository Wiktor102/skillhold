# Linked skill roots

Branch `t3/fix-skill-root-link` starts at `origin/main` commit
`a217d4d4a5f4f5a405f162f925f54af850a7ae4c`. This is a maintenance PR against
`main`. PR #24's head, `0191cbd06de38628373d1440600df94016d3db51`, is outside
the branch history.

The scanner resolves a linked skill directory once and reads its target. It uses
the original directory name and records paths relative to the target root.
Dangling links and links inside the skill tree are rejected. Inventory discovery
still deduplicates by physical path and prefers a directly discovered directory
when both paths are present. Explicit reads and promotion can use a linked
discovery. Edit and delete still require a direct path and reject a link before
recording an operation for recovery.

Managed inventory entries, retained local state, shared working trees and owned
deployments retain strict root checks. ZIP ingestion continues to reject symlink
entries. There are no transport or storage format changes.

A `gpt-6.1-sol` worker at low reasoning implemented the initial scanner change
and scanner fixtures. The coordinating agent implemented the inventory changes,
reviewed the combined diff and added coverage for Windows junctions in the
portable test suite. The junction fixture runs on Windows CI.

Linux acceptance used Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.112. All 123
focused .NET tests passed across the scanner, inventory, archive, owned deployment
and local sync durability suites. All 184 web tests passed. `pnpm lint`,
`pnpm format:check`, `pnpm api:check`, `pnpm contracts:check` and `git diff --check`
passed. The Windows junction fixture was not run locally.
