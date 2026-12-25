# Implementation guide

Start with [current status](PROGRESS.md). Stages 00 through 10A are merged,
including the Windows companion UI in [PR #24](https://github.com/Wiktor102/skills-sync/pull/24).
Native and production acceptance still have open checks.

Stage 11 Docker hosting is in [PR #55](https://github.com/Wiktor102/skills-sync/pull/55).
Stage 12 release publishing has not started. Use the [launch messages](LAUNCH-PROMPTS.md)
and the [Stage 11](prompts/11-docker-hosting.md) or
[Stage 12](prompts/12-release-publishing.md) prompt for remaining work.
Read the shared brief, current status, review checklist and relevant guides first.
Verify the actual base and intervening changes before starting.

- [Shared brief](SHARED-BRIEF.md): scope, boundaries and stage workflow.
- [Review checklist](REVIEW-CHECKLIST.md): acceptance requirements.
- [ADRs](adr/): architectural decisions and their reasons.
- [Versioning](versioning.md): product and package version rules.
- [Adapter capabilities](adapter-capabilities.md): discovery and reload limits.
- [Fixture conventions](fixture-conventions.md): safe test data.
- [Handoff template](handoffs/TEMPLATE.md): use when a stage changes state.
- [Development](../development.md), [deployment](../agent-deployment.md) and
  [operations](../../operations/runbook.md): current procedures.
- [Linux installation](stage06-linux.md), [Windows notifications](stage06-windows.md),
  [client updates](stage07-updates.md) and [Windows acceptance](stage10a-windows.md):
  installation, recovery and runnable native checks.
- [Browser fixture results](stage05-browser-results.md): repeatable fixture instructions
  and historical browser evidence.

Completed-stage prompts and handoffs are available through the commit named in
PROGRESS.md. A recorded assertion is not proof; inspect the code and evidence.
