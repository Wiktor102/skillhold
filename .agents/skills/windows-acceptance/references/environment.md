# Windows acceptance VM recovery

Use the [Windows acceptance skill](../SKILL.md) for routine launch, smoke,
collection and reset. Verify the VM and checkpoint IDs against live inventory.
The [current status](../../../../docs/implementation/PROGRESS.md) records open
acceptance checks. Historical setup evidence is in `docs/implementation/handoffs/10a.md`
at commit `f5e6d7e8cd1097ca667e95b81cb661808fa4346e`. The reusable environment
passed its unlocked Windows 11 readiness run with product absent, but App Runtime
packages were already present. A dependency-absent image and signed A/B fixtures
with enrolled state are still needed. Local reports remain under ignored
`.artifacts/windows-acceptance`, including `ready-verification-20261024.json`.

## Recover the guest worker

Keep the authenticated host session open. From the host checkout,
`inspect.ps1 -RunId <guid>` in `install/windows/acceptance` reads
task, worker and queue state. If the worker task is absent,
`start-worker.ps1 -RunId <guid>` checks the bundle hashes and the signed-in
guest owner's SID before starting the limited Interactive task and collecting
the original run. The guest must already be signed in and unlocked. If
collection times out, use the skill's Resume command with the same run ID.

The manual registration command runs **inside the guest**:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File C:\SkillholdAcceptance\guest\bootstrap.ps1 -DedicatedGuest
```

For an authorized runner upgrade, use
`upgrade-runner.ps1 -PreviousRunId <failed-run> -BeforeManifestPath <frozen-manifest>`.
It archives the six old bundle files and preserves prior evidence. See the
[guest runner README](../../../../install/windows/acceptance/guest/README.md)
for the queue protocol and setup details.

## Optional isolated server

From the host checkout, build the Release server separately, then run:

```powershell
.\install\windows\acceptance\start-synthetic-server.ps1 -DotnetPath <path-to-dotnet.exe>
```

Each launch creates empty server state under
`.artifacts/windows-acceptance/servers` with a local bootstrap-secret file.
The listener defaults to loopback. For guest access, pass the host Hyper-V
adapter address as `-ListenAddress` and verify connectivity from the guest.
The launcher adds no firewall rule. Stop it with Ctrl+C or set
`-StopAfterSeconds`.
