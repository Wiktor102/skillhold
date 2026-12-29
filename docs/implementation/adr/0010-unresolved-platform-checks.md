# ADR-0010: Evidence required for platform claims

- Status: Accepted; current checks are in the [release checklist](../../../operations/release-checklist.md)
- Date: 2026-09-21

## Context

A workflow definition or portable test cannot establish native OS behavior.
The original foundation checklist has been superseded by later implementation
and acceptance evidence.

## Decision

Only claim a platform check passed when its evidence identifies the environment,
command or procedure, build and result. Mark unavailable checks unverified.
A green workflow that skips a project does not establish that project's behavior.
Keep native Windows projects isolated from portable Linux builds.

## Consequences

Record release requirements in the [release checklist](../../../operations/release-checklist.md) and runnable procedures in the platform guides. Attach results to the relevant PR or release.
