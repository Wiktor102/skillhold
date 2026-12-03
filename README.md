# Skillhold

Skillhold is a single-user, self-hosted service for keeping personal coding-agent skills consistent across devices. The dashboard manages shared skills, machine-local skills, complete-folder editing, conflicts, paired computers and signed client updates. Background clients synchronize and deploy personal skills to Codex, Claude Code, Cursor, OpenCode, and more.

## Getting started

1. Set up your server using the [first rollout procedure](operations/runbook.md#first-rollout).
2. Open **Devices** in the dashboard and follow the pairing instructions for each computer you want to connect.
3. Share a skill from the dashboard. Skillhold syncs its folder to `.agents/skills` in your home directory on every paired computer. Other personal skills stay local.

See [sharing skills](docs/agent-deployment.md) for skill locations and conflict choices and [server configuration](docs/server-configuration.md) for storage and HTTPS settings.

[Local development guide](docs/development.md)
