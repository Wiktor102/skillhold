# Stage 05: complete dashboard and Markdown editing

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/04.md. Verify dependency commits and use existing visual tokens.

## Outcome

A working minimal dark web app covers the complete library/edit/deployment workflow using real APIs. No decorative mock dashboard.

## Work

- Library: search/filter, shared vs machine-local scope, meaningful state indicators, import/create, inspect supporting files, edit, rename, history/restore and distinct disable/remove/delete actions.
- Skill editor: CodeMirror 6, Markdown highlighting, explicit Save, keyboard shortcut, optional rendered preview with react-markdown/remark-gfm/Shiki, useful syntax handling for supporting text files. Binary files are inspect/download assets, not corrupted through a text editor.
- Preserve drafts and detect stale base revisions. A remote update shows a concise change notice and resolution path; it never replaces unsaved text. Block accidental navigation loss sensibly.
- Conflict UI: inspect both variants, show changed supporting files and resolve keep canonical/use incoming/keep both using version-checked API operations.
- Devices: pairing approval, heartbeat/offline state, client version, per-target skill checkboxes, desired/applied revisions and errors. Show coupled target constraints truthfully.
- Machine-local read/edit is explicit and online-only with clear owner. Promotion to shared is explicit.
- Activity: concise grouped changes with source device, relevant target status and details. Saved and deployed states remain distinct.
- Settings: account/session functions and relevant target/device configuration. Keep implementation-only fields out of default views.
- SignalR events update/invalidate TanStack Query caches. Reconnect refetches; do not overwrite dirty editor state or create conflicting query/router data systems.
- Update controls are implemented in stage 07. Until then, show version only or an honestly unavailable capability; no working-looking fake button.
- Lazy-load editor/preview/highlighter as useful; avoid global state and unnecessary polling/rendering.

## Visual requirements

Minimal, modern, dark, compact and legible. Custom CSS/CSS Modules. No title eyebrows, hero section, gradients/glow decoration, filler explanatory paragraphs, ornamental statistics, or huge empty cards. Use rows and focused panels, short labels, contextual help and actionable errors. Preserve stage 00 foundations, refining inconsistencies only.

Keyboard navigation, accessible checkboxes/dialogs, labeled icon actions, visible focus, contrast, reduced motion and narrow layout are required.

## Delegation

Workers own library/editor, devices/local-only selection, and activity/conflict/accessibility flows. Coordinator fixes routes/API ownership before delegation, integrates, reviews React practices and inspects browser evidence. An independent worker tests real workflows.

## Acceptance

Playwright against the real server: sign in, create/import, edit supporting text, preview, save, observe two-client deployment, select different targets, edit a local-only skill, promote, induce conflict and resolve, restore history, disconnect/reconnect and revoke a device.

Check unsaved draft preservation on remote changes and expired auth, failure/offline/loading/empty states, keyboard use and narrow viewport. Capture actual screenshots and inspect them. No mocked success in acceptance evidence.

## Finish

PR/handoffs/05.md include screenshots, browser test results, verified API flows and any honest remaining platform limits.
