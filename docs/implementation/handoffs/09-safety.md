# Recovery and compatibility safety fixes

This branch starts at `17e450a3a34d762c088aa2070bc2b6fe0833ccda` and targets `main`.
It contains recovery ownership guards, one new-revision portable path policy with
legacy readers, OpenAPI export without runtime storage work, and retained watcher
fault diagnostics. Data-loss, interrupted recovery, Unicode/long-path compatibility,
export isolation and normal/faulted watcher tests stay with these behavior fixes.

The shared server test factory supports export tests. The dependent cleanup PR
replaces previous configuration wrappers and corrects their test-only pool cleanup.
This safety layer has no code-reduction target. The cleanup layer is measured
against this exact parent, excluding generated files and documentation from its
handwritten-code totals. No migrations or HTTP schemas change.

Three gpt-6.1-sol-low workers implemented and reviewed the original safety changes.
The coordinator extracted their approved file state from `59fe730` without
rewriting worker branches. Coordinator portable build, formatting and all 380 portable .NET tests passed.
The build includes schema export; the export regression creates no configured
runtime storage. The exact parent head is recorded in the dependent cleanup
handoff and PR base. Native Windows lifecycle and real user-systemd gates remain open.
