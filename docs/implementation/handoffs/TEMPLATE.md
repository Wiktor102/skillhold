# Stage NN handoff template

Keep handoffs scannable: current truth at the top, history below. PROGRESS.md
holds only the stage's current status plus a link here; this file holds the
detail. Never paste secrets, credentials or real hostnames.

## Current status

One paragraph: merged or draft, exact base/head SHAs, PR link, and what is
still open. Dated checkpoint language below is historical once the PR merges —
say so here rather than rewriting history.

Durable decisions: ADRs, contracts, trust and scope choices with links.
Validation target and anything explicitly out of scope, with the owner decision
and date.

Current evidence: what was actually verified, with exact provenance (build, OS,
fixture versions, evidence paths). Link the full logs, don't paste them.

Open checks and how to verify them: each open gate plus the concrete next step
(fixture, VM flow, command) that would close it. Reference issue numbers for
separately tracked defects.

## Implemented behavior

Durable product behavior this stage adds or preserves. No run transcripts.

## Boundaries and limits

Pins, scope exclusions, and what was deliberately not verified.

## Checkpoint runs (historical)

One short subsection per verification run: starting head, what passed, what
stayed open, where the evidence lives. Condense once superseded; keep SHAs,
verdicts and evidence pointers.
