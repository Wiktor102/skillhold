# Messages for fresh coordinating agents

## Stage 11

Implement docs/implementation/prompts/11-docker-hosting.md after Stage 10A. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md, the current native acceptance guides and the backup/restore policy in operations/runbook.md. Use `gpt-6.1-sol-low` workers and coordinator review/acceptance. Package only the API and dashboard in a non-root server image; native companions remain on their computers. Deliver Compose setup, persistent storage, controlled bootstrap, health checks, HTTPS guidance and tested upgrade/backup/restore. Finish the stage PR/handoffs/11.md. Do not push images or deploy to real hosts.

## Stage 12

Implement docs/implementation/prompts/12-release-publishing.md. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md, the current installation/update guides, the Stage 11 handoff when available and the open release checks in PROGRESS.md. Use `gpt-6.1-sol-low` workers and coordinator trust/version review. Deliver one pnpm command initiating cross-platform CI, signed native companions on GitHub Releases, the server image on GHCR and production dashboard download/update integration. Validate with dry runs and disposable artifacts, reject duplicate versions, and keep signing secrets external. Finish the stage PR/handoffs/12.md. Actual prerelease/stable publication, deployment and real-device updates require explicit authorization.
