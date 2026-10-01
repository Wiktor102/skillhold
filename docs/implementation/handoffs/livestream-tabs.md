# Livestream tabs feature handoff

Date: 2026-10-01. Branch `feature/livestream-tabs` starts from `main` at `0a5ae0c`, the Stage 03 merge. This is a standalone web feature; Stage 04 remains unstarted.

The signed-in layout shows a tabbed iframe above page content when at least one stream has an HTTPS embed URL. The owner manages up to 12 platform labels and URLs in Settings. A blank URL preserves an entry but hides its tab; when every URL is blank, the viewer is absent. Browsers read the server's SQLite settings on load, every 15 seconds while visible, and on window focus. Saving updates the current browser's shared query cache immediately. A revision check rejects stale saves instead of replacing another tab's changes.

The new `/api/settings/streams` GET and PUT routes require an owner session. PUT also requires the session CSRF token. The server rejects non-HTTPS URLs, URL credentials, duplicate stream IDs, oversized values and stale revisions. The C# transport records generate the OpenAPI and TypeScript schema. No settings are copied into device skill caches because the viewer runs in the web console.

A `gpt-5.6-luna` worker at max reasoning owned the web files. The coordinator owned the migration, shared contract, server route, generated client, integration test, combined review and acceptance checks. The worker committed the web slice as `2b9f6a4` without touching shared contracts or migrations.

Linux checks passed with Node 24.18.0, pnpm 11.9.0 and .NET SDK 10.0.112: `pnpm api:refresh`, `pnpm build` with zero warnings, `pnpm test:web` with 12 tests, `pnpm test:dotnet` with 146 tests, `pnpm lint`, `pnpm format:check`, `pnpm contracts:check`, `pnpm api:check` and `git diff --check`. The integration test covers owner access, CSRF, invalid URLs, stale revisions, persistence and blank URLs. A web behavior test covers showing the viewer after a save and hiding it after the URL is cleared.

The T3 preview opened but its Electron renderer failed before loading the page, so visual browser inspection remains unverified. Stream hosts may block framing or require provider-specific embed URLs; the Settings form asks for an HTTPS embed URL. Windows CI and physical device behavior were not exercised for this web-only feature.
