# Node security maintenance handoff

Date: 2026-10-23. Branch `chore/update-node-security-20261023`, in its
T3-provisioned worktree. The exact base is `main` at
`0341fd18515c1397ced2ed4832a246532844c37d`, confirmed against fetched
`origin/main` before implementation. This maintenance targets `main` directly
and has no pending parent PR or stack. No equivalent open PR existed when work
started. Stage 10A and all native and production acceptance gates retain their
previous state.

## Runtime and tooling decisions

Node changes from 24.18.0 to exact 26.12.1. The official
[release index](https://nodejs.org/dist/index.json) was checked on 2026-10-23 and
listed 26.12.1, released 2026-10-21, as the newest release. This is the stable
Current release, not LTS. The [security announcement](https://nodejs.org/en/blog/vulnerability/october-2026-security-releases)
and [release notes](https://nodejs.org/en/blog/release/v26.12.1) describe fixes
including high-severity DNS input validation, TLS hostname validation and Brotli
decoder memory corruption vulnerabilities.

`.node-version`, the exact package engine, current onboarding and operations
documentation agree. Both release workflows now read `.node-version`, like the
other Node workflows. Historical test and handoff records retain the runtime
versions actually used. Dependencies, lockfiles and generated contracts are
unchanged; pnpm stays at 11.9.0 and .NET SDK at 10.0.112.

Runtime inspection found that pnpm 11 ignored the non-authentication settings in
`.npmrc`. Following the [pnpm 11 migration guidance](https://pnpm.io/blog/releases/11.0),
the existing engine-strict, save-exact and shared-workspace-lockfile settings
move to `pnpm-workspace.yaml` with their camelCase names. The empty obsolete
`.npmrc` is removed. Strict engine enforcement now takes effect. Onboarding
installs exact pnpm through npm because [Node no longer bundles Corepack starting
with version 25](https://nodejs.org/download/release/v25.8.0/docs/api/corepack.html).

Node 26 exposes native web-storage globals. The existing Vitest/jsdom setup
retained Node's storage globals alongside jsdom's `Storage` constructor, so the
storage-unavailable regression could not intercept `Storage.prototype.getItem`.
Vitest worker `execArgv` now
uses `--no-experimental-webstorage` so jsdom supplies a consistent browser realm.
The flag applies only to tests. Production builds, development runtime flags,
test assertions, dependency versions and engine checks retain their behavior.

Node 26.12.1 was installed alongside the VM's existing runtimes using NVM, with
the official archive checksum verified. pnpm 11.9.0 was installed only under
that runtime. Validation prepended its bin directory to each command's PATH.
The NVM default alias remained `lts/*`, resolving to 24.22.1. No physical host,
production service, deployment or release publication was changed.

## Delegation and review

Bounded `gpt-6.1-sol` workers at low reasoning handled the active pins/CI/docs,
the discovered pnpm configuration/Corepack onboarding compatibility changes and
web test tooling compatibility. Workers used disjoint ownership from the
coordinator in the shared worktree and made no commits. The coordinator checked official release evidence,
installed the isolated runtime, reviewed the combined diff and ran acceptance.
There are no migrations, shared contract changes or new product behavior.

## Validation

Validation uses Linux x64, Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.112.
Results:

- Node runtime, `.node-version` and `package.json` engine match exactly.
- `pnpm config get engineStrict`, `saveExact` and `sharedWorkspaceLockfile` each
  return `true`.
- Running pnpm 11.9.0 install under Node 24.22.1 rejects the runtime with
  `ERR_PNPM_UNSUPPORTED_ENGINE`, expecting 26.12.1, before installing.
- `pnpm restore` passes with the frozen pnpm lockfile and locked .NET restore.
  Husky is installed and `core.hooksPath` is `.husky/_`.
- `pnpm build` passes API generation, the TypeScript/Vite production build and
  the portable .NET build. The .NET build reports zero warnings and errors.
- `pnpm lint`, `pnpm api:check`, `pnpm contracts:check` and `pnpm format:check`
  pass. Contract validation covers three serialized synthetic event records.
- `node --test scripts/tests/dev-packages.test.mjs scripts/tests/windows-development-sequence.test.mjs`
  passes all 11 tests. Invalid signing/manifest fixtures emit expected rejection
  messages.
- `pnpm test:format-hook` passes all 10 real-commit integration tests, including
  partial staging, formatter failure rollback and real SDK formatting.
- A loopback Vite development server serves the app and transforms
  `/src/main.tsx` successfully on Node 26.12.1, then closes.
- All workflow YAML parses with unique keys; all six Node setup steps read
  `.node-version` and pnpm action setup pins remain 11.9.0.
- Final `pnpm test:web` passes all 136 tests across 26 files. The initial run
  passed 134 and failed two: a setup-screen wait timed out under concurrent
  checks, and the storage-unavailable case exposed the realm mismatch above.
  The worker confirmed the mismatch with a temporary probe, removed the probe
  and passed all 17 existing tests in the two affected files after the fix.
  The setup timeout did not recur; its original cause is unconfirmed. No test
  assertion or timeout was changed.

- `pnpm test:dotnet` first ended with SIGTERM before reporting a runtime-suite
  result; the tray suite had passed all 47 tests. A logged full solution rerun
  using `dotnet test Skillhold.sln --configuration Release --no-restore --no-build
--logger 'console;verbosity=normal'` passed all 47 tray tests and 518 of 521
  runtime tests. Three runtime cases failed with canceled HTTP requests during
  `Fixture.CreateAsync` account setup, before the folder/sync assertions.
- A serial focused rerun passed all seven cases of
  `PortableNameCollisionComparesWholeFolderWithoutAlternateInstallations` and
  `EqualFolderOnNewDeviceJoinsWithoutRewritingThenPublishesExternalEdits`,
  including all three failures. The command was
  `dotnet test tests/Skillhold.Runtime.Tests/Skillhold.Runtime.Tests.csproj
--configuration Release --no-restore --no-build
--filter 'FullyQualifiedName~PortableNameCollisionComparesWholeFolderWithoutAlternateInstallations|FullyQualifiedName~EqualFolderOnNewDeviceJoinsWithoutRewritingThenPublishesExternalEdits'
--logger 'console;verbosity=normal' -- xUnit.ParallelizeTestCollections=false`.
  No .NET source, test assertion or timeout was changed. The default full .NET
  run did not pass cleanly; the cause of its fixture cancellations remains
  unconfirmed.

Vite reports SignalR annotation and bundle-size warnings during the successful
production build. Lockfiles and generated API/OpenAPI output have no diff.
Final lint, full formatting and diff checks pass after the Vitest configuration
change. The ordinary commit uses the installed Husky formatting hook.

Windows execution, interactive browser acceptance and production deployment are
outside this maintenance validation. Existing native and production gates remain
open.
