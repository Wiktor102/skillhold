# Shared development state across worktrees

Date: 2026-10-25. Branch `t3/share-dev-data-across-worktrees` starts directly
from `main` at `e89d8a4ad8ec74965abbba508457e0248b614f1d`, also the fetched
`origin/main`. No pending parent or stack. This is development-tooling maintenance;
implementation stage states and native acceptance gates do not change.

`pnpm dev` and `pnpm dev:packages` resolve `skillhold-dev/` beneath Git's common
directory. Server data, bootstrap credentials and signing keys persist across
linked worktrees. Packages and build fingerprints remain checkout-local.
Independent clones stay separate. Existing authority/library environment
path overrides remain supported. There are no profiles, new locks, automatic
legacy-database selection or database migrations. Stop the previous server before
switching; older branches may not understand newer database migrations.

The coordinator owns launcher/package integration, docs, local state adoption,
combined review and acceptance. The delegated GPT-6.1-Sol low worker owns the
path helper and synthetic Git/worktree regression tests. The initial provider hit a
quota. A second attempt with the same model and low effort encountered a file
permission prompt and was stopped to avoid rewriting the existing helper/tests.
The coordinator reviewed the retained implementation and ran its checks.

Local preparation adopted today's paired worktree's complete data, bootstrap
secret and signing material into the shared directory, with byte verification
and SQLite integrity checking. Five existing development directories retain
their original state in ignored `.dev/previous-state-20261025/`; their legacy
`data`, `bootstrap-secret` and `trust` paths now link to shared state. No branch,
tracked worktree files, credentials or skill contents were deleted or printed.
After merging and rebasing, the new launcher reads that same shared state.

Coordinator validation used Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.112:

- `pnpm restore`, `pnpm lint`, full `pnpm format:check`, Python compilation
  and `git diff --check` passed. The enabled Husky hook formats the commit.
- All 13 focused Node tests passed, covering worktree/clone path resolution,
  package validation, source identity, ports and Windows sequence reservations.
- `pnpm dev:packages` built and verified Linux companions using the adopted
  signing key. The packaged public key matches shared trust exactly.
- `pnpm build:dotnet` passed with zero warnings/errors.
- The existing Stage 09 process harness passed LAN proxy downloads, signature
  verification, approved pairing, complete two-client sync and preservation of
  the offline outbox/enrollment through reinstall and reconnect. Its later
  lifecycle-stop assertion failed because it expected the exact older
  `user systemd is unavailable` diagnostic. This is outside the changed paths;
  the complete harness is not reported as passing.
- All 21 existing worktrees resolve the same shared state directory. Adopted
  database, bootstrap credential and private signing key remain byte-identical
  to the selected worktree's archived originals.

Native Windows and physical-device acceptance were not run. No production or
native acceptance gates are closed. Local preparation changes ignored state
only; it is not included in the PR and needs no post-merge replay on this host.
