# Implementation guide

Start with [current status](PROGRESS.md): what works, what nobody has checked yet and
what comes next.

Two larger pieces remain. [Docker hosting](prompts/11-docker-hosting.md) is in
[PR #55](https://github.com/Wiktor102/skills-sync/pull/55). [Release publishing](prompts/12-release-publishing.md)
has not started. The [launch messages](LAUNCH-PROMPTS.md) start an agent on either one.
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

Prompts and handoffs for finished work are available through the commit named in
PROGRESS.md. A recorded assertion is not proof; inspect the code and evidence.
