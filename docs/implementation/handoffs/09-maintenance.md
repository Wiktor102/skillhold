# Cleanup after the safety fixes

Date: 2026-10-13. PR #18 remains on `t3/general-code-quality`, now based on
`maintenance/safety` at exact parent head
`60370cba881bbd961daa783bf43227b1bd14fe69`. That parent starts at Stage 09 merge
`17e450a3a34d762c088aa2070bc2b6fe0833ccda`. Recovery ownership, portable paths,
legacy compatibility, schema-export isolation and watcher fault diagnostics,
with their data-loss tests, belong to the [safety handoff](09-safety.md).
The reviewed combined head `59fe730` is retained locally as
`backup/pr18-before-scope-split`; the cleanup history is rebuilt on its parent.
Neither PR implements Stage 10 or changes a migration or generated HTTP schema.

## Completed consolidation

Nine configuration-only server factory subclasses are gone. Four subclasses
remain because they inject a clock, logger, crash point or deletion barrier.
The shared fixture supplies root/library/environment settings before startup
binding. Default roots belong to the factory; caller roots survive restarts and
have one caller cleanup owner. Test-only database readers use `Pooling=False`.
After host shutdown the factory clears its exact server pool. Global pool clears
and the global serial collection are gone. A regression deletes one root after
an alternate database read while another host remains active; this runs on
Windows as well as Linux.

Activity subscribes to library, devices, activity feeds and deployment queries
directly. It has no aggregate resource cache or invalidation choreography.
Settings consumes bootstrap and watcher results directly. Dashboard recovery
refreshes server version/DEV and the owner session. One mutable-query predicate
preserves pinned snapshots, calculated hashes and setup/session cache rules;
resource-category lists and pending-category bookkeeping are gone.

One authenticated JSON POST helper replaces its copies in deployment, update,
library and conflict loaders, preserving operation labels, CSRF and parsers.
Void pairing requests and authentication requests retain their different rules.
One authority connection helper replaces three open/configuration algorithms,
including failure disposal. One identity upsert replaces both SQL copies while
preserving timestamp evaluation and the distinct guarded deletion operations.
Eight existing CSS rules replace all 23 matching copies through composition;
property values, local variants and responsive/theme overrides remain unchanged.
Unused KnownAgentTargets and earlier unused contracts/wrappers are removed.
The editor keeps one save shortcut and stable extensions. Import theories retain
all casing, provider, occupied-root, binary and lifecycle cases.

Event checking compiles four schemas and validates three representative synthetic
C# record serializations. Ajv checks required properties and sample values.
Redundant property/enum coverage tracking is gone. This check does not execute
server emitters or prove coverage of emitted kinds; current contract docs say so.

## Review and acceptance

Three gpt-6.1-sol-low workers handled fixture/pool correction, direct resource
views/transport, and persistence extraction in disjoint files. The coordinator
owned scope separation, shared contract removals, CSS, DTO checking, integration
and acceptance. A fourth read-only worker found no further regressions in the
combined cleanup. Every extracted implementation replaces its old copies.

Against the safety parent, handwritten code/configuration including tests and
CSS removes 343 net lines; production code removes 147. Counts use Git numstat
for source/project/config extensions, excluding documentation, generated API/
OpenAPI, event schema documents and lockfiles. Safety additions are reported in
the parent PR rather than offset by documentation deletion. These totals include
new regression tests and shared helper files.

Coordinator checks passed 114 web tests, 383 portable .NET tests, build, lint,
formatting, API drift and record-serialization checks. Real isolated-server
browser acceptance covered dirty drafts, offline/reconnect, reauthentication,
conflict/reload and dark/light editor contrast. Additional browser checks covered
Activity refresh and Activity/Devices/Settings/Conflicts styles at desktop/narrow
widths. T3 preview failed with the host AppArmor sandbox error, so the documented
Playwright workflow was used. No test assertions were removed to reach the
code-reduction target.

Linux cannot verify Windows file-handle release. Portable Windows CI runs the
cleanup regression and the seven previously failing cases. Real Windows native
lifecycle and real user-systemd/physical-machine gates remain open. No public
release, PR merge, deployment or personal skill-folder change occurred.
Draft persistence and installer authoring remain unchanged; they are outside
these two completed review scopes, rather than partially extracted helpers.
