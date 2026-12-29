# Skillhold

Skillhold is a single-user, self-hosted service for keeping personal coding-agent skills consistent across devices. The dashboard manages shared skills, machine-local skills, complete-folder editing, conflicts, paired computers and signed client updates. Background clients synchronize and deploy personal skills to Codex, Claude Code, Cursor, OpenCode, and more.

## Getting started

1. Set up your server with [Docker Compose](operations/docker-hosting.md) or the [native installer](operations/runbook.md#first-rollout).
2. In **Library**, create a skill or import a ZIP. You can edit and manage shared skills in the dashboard before pairing a computer.
3. For local editing or coding-agent access, open **Devices > Add device**. Choose Windows or Linux, install Skillhold and select **Codes match** only after comparing the codes on both devices. Repeat for each device you use, including the server host. Edit the installed folder in `~/.agents/skills`. You can also share existing local skills from a paired computer.

See [sharing skills](docs/agent-deployment.md) for skill locations and conflict choices and [server configuration](docs/server-configuration.md) for storage and HTTPS settings.

[Development log](docs/DEVLOG.md) · [Local development guide](docs/development.md) · [Publishing and verifying releases](operations/releasing.md)

## License

Copyright 2026 Wiktor Golicz. Skillhold is source-available under the [Elastic License 2.0](LICENSE). You can use it, change it and share it, including at work. You cannot offer it to others as a hosted or managed service.

The fonts in `apps/landing/fonts` have their own licenses, stored beside them.
