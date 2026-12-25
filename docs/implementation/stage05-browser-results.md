# Stage 05 independent workflow checks

Date: 2026-10-03. Linux x64, Node 24.18.0, pnpm 11.9.0 and .NET SDK 10.0.112.

The scripts named below have moved: `stage05-fixture.py` is now `two-device-fixture.py`, `stage05-client.mjs` is `two-device-client.mjs` and `stage05-local-check.py` is `personal-skill-check.py`. `stage05-browser-check.mjs` was removed.

The repeatable fixture is `tests/end-to-end/stage05-fixture.py`. Build the server and agent Release assemblies first, then run the fixture. It starts a real ASP.NET server on 5155, two real foreground clients and Vite on 5175. Every authority database, canonical store, credential, configuration, home, local inventory and discovery destination is under an owner-only temporary root. No real personal skill directory is scanned or changed. `--resume FIXTURE_ROOT --keep` restarts the same authority and enrolled clients after rebuilding, preserving all prior workflow data. From the repository root, use `node tests/end-to-end/stage05-client.mjs FIXTURE_ROOT A|B stop|start|restart` to control one client independently for disconnect/reconnect checks. Runtime auth stays in an owner-only `runtime.json`; its contents are not evidence artifacts.

The T3 browser lives outside the VM. The coordinator used the already permitted Vite port 5173 with the same API proxy because 5175 is blocked by the existing firewall. No firewall change was made. Independent browser interactions used separate collaborative tabs, `tab_2` and, after closing a blocked native dialog, `tab_5`.

## Verified behavior

- A real API-created shared skill contained `SKILL.md`, supporting text with CRLF and a five-byte binary asset. Device A deployed a copy to its Codex discovery root; Device B deployed a copy to its Claude Code root. All three files matched their source bytes on both clients. Desired state became an applied observation with the canonical revision.
- A browser opened that real skill and inspected the binary asset. The UI reported its byte length and offered Download; it rendered no text editor for the binary.
- The supporting-text editor accepted a dirty draft. A separate real API publication changed the canonical revision. The browser displayed the newer-revision notice and retained the complete dirty buffer. It offered explicit discard/reload and saving the stale draft as a conflict.
- Saving the stale draft produced the inline confirmation that its version was preserved as a conflict.
- After both real clients converged on the updated canonical revision, their owned copies received competing external supporting-file edits. The server preserved a second conflict for this skill, in addition to the stale editor draft, while retaining the copied versions.
- At a 390 by 844 viewport, the editor had no horizontal page overflow. The screenshot below shows the visible revision notice, dirty state, Save and supporting-file controls. It was captured from the actual T3 browser and visually inspected.
- Real local-command APIs imported the unmanaged synthetic Cursor skill, read all three files, edited its supporting text, preserved its original bytes and verified its managed identity did not appear in Device B's local inventory. Explicit promotion created a new shared identity; its edited text and exact binary bytes were subsequently verified in Device B's shared working tree. Run `tests/end-to-end/stage05-local-check.py FIXTURE_ROOT` to repeat this check.

- In the final browser UI, Device B's unmanaged fixture was explicitly imported, read, edited and saved on its owner. Promotion produced the queued confirmation. Its edited supporting text then reached Device A's real shared working tree, while the binary and unmanaged original remained unchanged.
- The final machine-local page also fit a 390 by 844 viewport with no horizontal page overflow. CodeMirror accepted a keyboard Control-End action.

![Narrow editor with a preserved stale draft](evidence/stage05/worker-narrow-draft.png)

![Final narrow machine-local page after promotion](evidence/stage05/worker-local-narrow.png)

## Findings and limits

Initial Codex discovery correctly reported unavailable until its isolated `.codex` configuration directory existed. The fixture now creates this directory before startup.

An initial in-progress Vite module failed while the coordinator was replacing the draft guard. After the module was corrected, the real editor loaded. The old native navigation confirmation interrupted the shared T3 automation host; the coordinator replaced this guard with an accessible application dialog. A new worker browser tab subsequently completed the local workflow. Coordinator acceptance verifies the final route dialog and cross-tab session invalidation.

The import route briefly displayed an absent-inventory message until the next real device report arrived; it recovered automatically. The coordinator was notified of this transient state. The worker also reported the inconsistent initial device-summary Offline label alongside a fresh Online deployment inventory. After the heartbeat fix and restart, both clients stayed online beyond 100 seconds. API heartbeat ages were below 30 seconds, inventory reports remained current, and the actual browser showed Online in both the device summaries and deployment inventory.

The fixture was resumed against the completed build without changing its authority, enrolled identities, canonical library, local copies or outboxes. Server and web restarted successfully. Both real clients exposed a restart bug in durable snapshot reading: an empty supporting file was rejected because its empty base64 string was treated as missing. The coordinator assigned a product fix and regression. After rebuilding the Release agent, both clients restarted successfully with the exact prior snapshots, outboxes and deployment registry. No fixture data repair was needed. A fresh browser import on the resumed client reached its managed page without the old absent-inventory message.

The independent worker did not claim native coding-agent reload, physical multi-machine operation, Windows UI behavior or native notifications. Coordinator browser results cover the remaining Stage 05 acceptance flows and final integrated build.

## Coordinator acceptance

The final real browser checks signed in, created `browser-workflow`, uploaded a synthetic ZIP as `browser-zip`, inspected its five-byte binary without a text editor, edited supporting text and saved with Ctrl-S. Markdown preview rendered Python with Shiki tokens. History restore loaded an earlier complete revision. The accessible dirty-navigation dialog kept the editor open when cancelled.

An external real logout invalidated an authenticated editor session while its draft was dirty. The application showed reauthentication with the unchanged buffer; signing in restored the same draft, which then saved successfully. A concurrent tab refreshed its domain queries after session renewal. Consecutive real session reads returned the same CSRF token.

The coordinator resolved the copied-edit conflict with Use incoming and the stale editor conflict with Keep both. A further stale publication was inspected and resolved with Keep canonical. The conflict list subsequently reported no unresolved conflicts, and the new shared identity from Keep both appeared in the library.

UI target selection deployed the imported skill to Codex on A and Claude Code on B. Text, CRLF and binary bytes matched on both clients. Unchecking B's selection removed its owned target directory while A's deployment and B's shared cache remained. Re-enabling returned an applied observation. While B was stopped, A received a new saved revision and B retained its prior bytes. Restarting B delivered all three updated files byte-for-byte and restored Online status.

Shared deletion created a tombstone and retained history; restoring a historical revision returned a live skill. Settings showed version and session expiry with no fake update button. Revoking B disabled its selections, made its real credential return HTTP 401 and caused the foreground process to exit. At 390×844, the device page had no horizontal overflow. Final headless browser runs reported no uncaught JavaScript errors.

T3's browser host disconnected during the last checks and `preview_open` explicitly reported unavailable. The remaining flows used headless Playwright against the same real Vite/server/authority. An initial Playwright checkbox assertion checked the controlled input before the real response; the harness was changed to click then await the applied observation. A revocation assertion initially used a nonexistent endpoint (404); checking the protected `/api/devices/me` endpoint verified 401. Neither failure was counted as product success.

`stage05-browser-check.mjs FIXTURE_ROOT` continues the seeded browser workflow and revokes B. It requires a separately installed Playwright (`PLAYWRIGHT_MODULE` can point to its `index.mjs`). `--verify-revoked` repeats the final preview/settings/revoked-state/layout checks after the destructive fixture action has completed. It does not touch real skill folders. The fixture root and credentials are never committed.

![Shared Markdown preview](evidence/stage05/editor-preview.png)

![Expired session with retained editor](evidence/stage05/expired-session-draft.png)

![Final revoked device](evidence/stage05/device-revoked.png)

![Narrow device page](evidence/stage05/devices-narrow.png)
