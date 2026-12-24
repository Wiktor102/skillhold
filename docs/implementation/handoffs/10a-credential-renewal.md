# Device credential renewal and recovery

Issue [#32](https://github.com/Wiktor102/skills-sync/issues/32). Base `origin/main` at
`bdbf6bd5dd75dfa4be8a9eaee2f7ec68ca28f01e`, with no pending parent PR. This
maintenance change leaves the Stage 10A and Stage 11 acceptance gates open.

The background service learns its renewal window from the existing heartbeat
response and stages a new random credential in its protected enrollment file.
The next heartbeat supplies the verifier to the same authority transaction used
by the explicit rotate endpoint. The agent can retry with the original credential
before a commit or authenticate with the staged credential after a commit. It
switches HTTP requests and rebuilds the advisory hub connection after persisting
the replacement. Old companions can continue to send standard heartbeats.

For an expired enrollment, `pair --recover` uses the existing owner-approved
pairing challenge. Migration 009 records its target device. Claiming recovery
requires an expired credential and an unrevoked device. The device ID, local sync
state and outbox carry through recovery. The same staged credential also covers
an interrupted recovery claim.

The dashboard shows the expiry and identifies the target of a recovery request.
Windows Status reads expiry and authorization from the existing CLI status output.
Recovery is a CLI action on both platforms. Automatic renewal requires the
updated server and companion.

Portable validation covers interruptions before and after rotation commits, the
original credential expiring before restart, owner-approved recovery with an
existing queued edit, and rejection of recovery for healthy and revoked
enrollments. Native Windows UI and MSIX recovery were not exercised.
