# Repository guide

Start with the requested outcome. For ordinary maintenance, inspect the current code, the affected user flow, and the relevant PR.

When asked for an opinion, give one. Explain what happens from the user’s perspective, suggest the flow you would choose, and raise any decision that would change it. When asked for a preview, show it where requested and respect any approval point. When asked to update a PR, push the change, bring its description up to date, and resolve review threads whose findings you verified and fixed.

## CI limitations

When pushing a commit think if any CI checks are needed. Do not run checks at all for docs changes or anything other that doesn't have a test. If only a few tests are needed please cancel the rest of them. The same applies after merging the PR. We are limited on CI budget so always double consider how important is an action and if a local test could be done instead.

## Bug fixes

For bug fixes, trace the existing execution path and correct the behavior where it goes wrong. Reuse the code already responsible for that behavior. Add a helper, state, fallback, or second path only when the existing code cannot meet a concrete requirement. Before finishing, review the diff and remove anything the fix does not need.

## UI work

For UI work, follow Skillhold’s existing patterns. Make the primary action and current state clear through layout and wording. Check the affected flow in the browser and put requested screenshots inline in the conversation and PR where the decision is being made.

## PR workflow and docs

Put routine implementation notes in the PR (use relevant skill). Update user documentation when someone’s steps change.

Create a handoff only for a stage transition or when explicitly requested. Keep it to decisions, evidence, and remaining work that the next person would otherwise have to reconstruct. They should rather anwser why instead of how.

## CI limitations

Choose and run only those checks that exercise the change. GitHub Actions minutes matter here. Account for automatic runs on push and merge, and honor requests to skip, cancel, or rerun particular jobs. Say exactly what you verified and what remains uncertain.

## Working with stages

For a numbered implementation stage, read the shared brief, the stage prompt, and the previous handoff. Delegate a substantive part of the work (prefer gpt sol medium/low for more important changes and luna xhigh for tightly scoped work). Give each worker a distinct area of ownership or a separate worktree. Assign one owner to migrations and shared contracts, and run migrations sequentially. The coordinating agent reviews the combined diff and runs the stage acceptance checks.

When the stage changes state, update `docs/implementation/PROGRESS.md` and `docs/implementation/handoffs/NN.md`. Record the exact base, why consequential decisions were made, what the checks established, and what remains open.

## Development

Use the toolchain pinned in `.node-version`, `package.json`, and `global.json`. Run `pnpm restore` after checkout and `pnpm dev` to start the app. Choose the narrowest relevant check from the root `package.json`. Keep the staged-formatting hook enabled.

## Tests

Name tests after what they check. Do not put stage numbers in test names, messages or fixtures.

GitHub Actions may be out of minutes, so do not count on CI to catch a failure. Run the checks that cover your change and list them in the PR.

| Changed                        | Run                                                                                                                 |
| ------------------------------ | ------------------------------------------------------------------------------------------------------------------- |
| Dashboard                      | `pnpm test:web`                                                                                                     |
| Server, sync or agent adapters | `pnpm test:dotnet`                                                                                                  |
| `scripts/`                     | `pnpm test:scripts` and `python3 -m unittest discover -s scripts/tests -p 'test_*.py'`                              |
| `install/`                     | `python3 tests/install/test-package.py`; on a disposable Linux machine also `sudo sh tests/install/test-install.sh` |

The checks in `tests/end-to-end` start a real server with temporary data. Run `pnpm build` first.

| Check                                     | What it covers                                                  | In a workflow         |
| ----------------------------------------- | --------------------------------------------------------------- | --------------------- |
| `two-device-sync-check.py`                | Sync, conflicts, rename, delete and restore between two devices | Yes                   |
| `server-backup-restore-check.py`          | Backing up a server and restoring it on a new one               | Yes                   |
| `client-update-check.py`                  | Updating the Linux client and rolling back a failed update      | Yes                   |
| `package-install-check.py`                | Installing and pairing from signed packages                     | Yes                   |
| `development-install-check.py`            | Installing from a development server, then syncing              | Yes                   |
| `editor-browser-check.mjs`                | Unsaved drafts, keyboard use, contrast and signing in again     | Yes                   |
| `development-downloads-browser-check.mjs` | Development downloads in "Add device", and none in production   | Yes                   |
| `device-updates-browser-check.mjs`        | Choosing, queueing and cancelling a device update               | No                    |
| `windows-download-browser-check.mjs`      | Downloading the Windows installer from "Add device"             | No                    |
| `skill-library-browser-check.mjs`         | Finding, creating and editing skills in the Library             | No, needs two devices |
| `sharing-conversion-browser-check.mjs`    | Sharing a personal skill without changing its files             | No, needs two devices |
| `stopped-sharing-browser-check.mjs`       | Stopping sharing while keeping your own copy                    | No, needs two devices |
| `deleted-skill-browser-check.mjs`         | Deleting a skill while devices have unsynced edits              | No, needs two devices |
| `personal-skill-check.py`                 | A personal skill stays on its device until it is shared         | No, needs two devices |

Run the checks marked "No" when you change that behavior, and all of them before a release.

Browser checks need Playwright installed outside the repo. Set `PLAYWRIGHT_MODULE` to its `index.mjs`, and `CHROMIUM_PATH` if it cannot find a browser. Set `EVIDENCE_DIR` to a temporary folder, or the screenshots land in `docs/`.

For a check that needs two devices, start `python3 tests/end-to-end/two-device-fixture.py` on Linux and leave it running. It prints its temporary folder; pass that folder to the check as the only argument. Start a new fixture for each check, one at a time, because it always uses ports 5155 and 5175.

## Boundaries

- `packages/contracts` owns shared contracts and OpenAPI. After a transport change, run `pnpm api:refresh`. The web app consumes `packages/api-client`.
- Keep sync logic portable in `packages/sync-core`. Target-agent adapters depend inward on it. Keep OS lifecycle code outside `apps/agent` and Windows-only projects in Windows CI.
- Keep HTTP endpoints and composition in `apps/server`. Map persistence records to contracts at the persistence boundary.
- Keep credentials, skill contents, and local-only contents out of logs. Use synthetic IDs, content, and hostnames in fixtures.
