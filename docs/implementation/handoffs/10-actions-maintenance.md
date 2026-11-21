# GitHub Actions runtime maintenance

Base: latest fetched origin/main at 8bbc4101815cddedbde33a2a5edeecb3307f4e06.
Branch maintenance/actions-node24 starts directly from that commit. No commits
from t3/implement-stage-10a or PR #24 are included. Parent worktree is untouched.
No implementation stage or acceptance gate changes.

Official GitHub release APIs and tagged action.yml manifests checked on 2026-11-11:

- https://github.com/actions/checkout/releases/tag/v7.0.1
- https://github.com/actions/setup-node/releases/tag/v7.1.0
- https://github.com/actions/setup-dotnet/releases/tag/v6.1.0
- https://github.com/actions/setup-python/releases/tag/v7.1.0
- https://github.com/actions/upload-artifact/releases/tag/v7.0.2
- https://github.com/pnpm/action-setup/releases/tag/v6.1.1

All six manifests specify node24. Workflows retain the existing major-tag policy.
Node 24 actions require runner 2.327.1 or later; these jobs use GitHub-hosted latest
images. Checkout's credential storage changed, and v7 restricts fork checkout on
pull_request_target/workflow_run; these workflows use neither trigger nor container
Git authentication. setup-node removed always-auth and dummy authentication tokens;
neither is used. Explicit pnpm caching remains. setup-python removed pip-install,
which is unused; Python 3.12 remains supported. setup-dotnet's ESM migration leaves
our SDK input intact. upload-artifact retains zipped uploads by default. pnpm v6
supports pnpm 11 and retains version/run_install inputs. No duplicate pnpm cache is
enabled. Project Node 26.12.1 and pnpm 11.9.0 pins are unchanged.

Validation: frozen dependency installation with hooks enabled passed using Node's
system CA support after the initial registry certificate failure. Workflow formatting,
and git diff whitespace checks passed. Actionlint download did not complete, so static workflow lint remains unverified.
Final diff reviewed for action-reference-only workflow changes. No product tests,
native acceptance, signing or release workflows were executed. Hosted checks and
independent review remain pending at PR creation.
