# Stage 05: complete dashboard and Markdown editing

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/04.md. Verify dependency commits and use existing visual tokens.

## Outcome

A working minimal dark web app covers the complete library/edit/deployment workflow using real APIs. No decorative mock dashboard.

## Work

- Library: search/filter, shared and computer-local scope, meaningful state indicators, automatic personal discovery and create, inspect supporting files, edit, rename, history/restore and distinct sharing, stop-sharing retention and delete actions.
- Skill editor: CodeMirror 6, Markdown highlighting, explicit Save, keyboard shortcut, optional rendered preview with react-markdown/remark-gfm/Shiki, useful syntax handling for supporting text files. Binary files are inspect/download assets, not corrupted through a text editor.
- Preserve drafts and detect stale base revisions. A remote update shows a concise change notice and resolution path; it never replaces unsaved text. Block accidental navigation loss sensibly.
- Conflict UI: inspect both variants, show changed supporting files and resolve keep canonical/use incoming/keep both using version-checked API operations.
- Computers: pairing approval, heartbeat/offline state, client version, automatic shared delivery status, desired/applied revisions and errors. No enable checkboxes. A contextual menu offers rare keep-local exceptions, use shared and use local everywhere with explicit collision resolution.
- Machine-local read/edit is explicit and online-only with clear owner. Sharing is explicit and preserves identity. Built-ins show their owning location and allow explicit read only, with no edit, share or delete actions. Personal skills need no import step.
- Stop-sharing explicitly offers keep on every computer or keep on one chosen computer. Show durable pending intent for offline computers and actionable dirty-removal refusal. Preserve local exceptions; keep delete separate.
- Activity: concise grouped changes with source device, relevant computer status and details. Saved and deployed states remain distinct.
- Settings: account/session functions and relevant computer configuration. Keep implementation-only fields out of default views.
- SignalR events update/invalidate TanStack Query caches. Reconnect refetches; do not overwrite dirty editor state or create conflicting query/router data systems.
- Update controls are implemented in stage 07. Until then, show version only or an honestly unavailable capability; no working-looking fake button.
- Lazy-load editor/preview/highlighter as useful; avoid global state and unnecessary polling/rendering.

## Visual requirements

Minimal, modern, dark, compact and legible. Custom CSS/CSS Modules. No title eyebrows, hero section, gradients/glow decoration, filler explanatory paragraphs, ornamental statistics, or huge empty cards. Use rows and focused panels, short labels, contextual help and actionable errors. Preserve stage 00 foundations, refining inconsistencies only.

Keyboard navigation, accessible controls/dialogs, labeled icon actions, visible focus, contrast, reduced motion and narrow layout are required.

## Delegation

Workers own library/editor, computers/personal scope actions, and activity/conflict/accessibility flows. Coordinator fixes routes/API ownership before delegation, integrates, reviews React practices and inspects browser evidence. An independent worker tests real workflows.

## Acceptance

Playwright against the real server: sign in, discover personal skills without import, create shared content, edit supporting text, preview, save and observe automatic two-computer delivery. Read/edit an online personal skill, share it with the same identity, inspect read-only built-ins, resolve complete-folder collisions and keep a same-name local exception. Test stop-sharing keep-all/keep-one with an offline computer, dirty-removal refusal, separate deletion, history restoration, reconnect and device revocation.

Check unsaved draft preservation on remote changes and expired auth, failure/offline/loading/empty states, keyboard use and narrow viewport. Capture actual screenshots and inspect them. No mocked success in acceptance evidence.

## Finish

PR/handoffs/05.md include screenshots, browser test results, verified API flows and any honest remaining platform limits.
