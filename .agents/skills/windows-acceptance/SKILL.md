---
name: windows-acceptance
description: Run or inspect Skillhold's existing Windows acceptance VM native UIA smoke, collect evidence, and handle authorized recovery. Use for this repository's Windows acceptance environment, not general VM setup or full product acceptance.
---

# Windows acceptance

Use the existing scripts under `install/windows/acceptance`; do not copy an executable bundle into this skill. The established queue implements only `native-smoke`. A separate explicitly authorized product runner is described in [PAIRING.md](../../../install/windows/acceptance/PAIRING.md). Its first native attempt is UNVERIFIED; its existence does not establish product acceptance. Loading this skill grants no product-suite authorization. Product installation, enrollment and full-suite testing require explicit user scope.

## Do: routine smoke

Run all commands from `F:\2026\skillhold` in an elevated Windows PowerShell 5.1 host console. Human sign-in as guest `agent` and an unlocked desktop are prerequisites. Keep exactly one desktop owner, with no overlapping human input, agents or retries.

Verify live VM identity, state and checkpoints before proceeding. Historical PASS evidence is not current health:

- VM `Skillhold-PR24-W11`, GUID `3d705911-139f-44e1-909c-94f9786ec130`.
- `clean-windows`, ID `804c28a6-572d-4c96-8867-2870a9fa5c22`.
- `automation-ready-product-absent`, ID `582dc067-af37-49d2-8af6-ec9f8773d0fb`.

```powershell
Set-Location F:\2026\skillhold
.\install\windows\acceptance\vm.ps1 -Action Inventory
.\install\windows\acceptance\vm.ps1 -Action Start
vmconnect.exe localhost Skillhold-PR24-W11
```

Have the human sign in locally as `agent`. PowerShell Direct transports files; it cannot supply an interactive desktop. The existing per-user Interactive worker starts at logon. Then run:

```powershell
.\install\windows\acceptance\operator.ps1 -Phase Smoke
# Save the printed run ID. On collection timeout, collect that same run:
.\install\windows\acceptance\operator.ps1 -Phase Resume -RunId <original-guid>
```

Let the human enter credentials privately in the local credential dialog. Never request credentials in chat, authenticate as the human, paste credentials, enable credential-entry transcripts or configure auto-logon. Close the dedicated console afterward to release retained authentication.

## Do: collect and report honestly

- Use bounded waits. Worker polling is two seconds; child deadline is 20 seconds; host collection defaults to 30 seconds with up to 10 seconds for dispatch. Human sign-in and authentication remain separate gates.
- A collection timeout means Resume with the original ID, never repeat Smoke. Resume never repeats the original action. For an interrupted claim or locked desktop, resolve the gate before deliberately submitting a fresh GUID. After interruption, wait 125 seconds from detecting it, or confirm the old child has exited through the documented inspection. Do not overlap runs.
- Preserve JSON evidence under `F:\2026\skillhold\.artifacts\windows-acceptance`. `runs\<guid>\request.json` binds VM/request hash, `result.json` retains validated guest bytes, `hashes.json` hashes evidence, and `transport-*.json` retains collection failures.
- Report PASS only for observed implemented assertions; FAIL for failed assertions/deadline; UNVERIFIED for incomplete evidence, interruption or transport failure; NEEDS_HUMAN for a stated human gate. Native smoke proves only transport and guest desktop UIA.
- Take no screenshots on success or polling. Failure capture is limited to the smoke's own synthetic window. Never capture unrelated desktop content, credentials or real skills.

## Don't: expand or rebuild the environment

- Do not reboot the host or change security, trust or firewall settings. Do not use real skills or production enrollment.
- Preserve clean baselines without SDKs, developer runtimes or product installs. Do not create duplicate VMs, delete VMs or force power-off.
- Never rerun `finish-setup.ps1` or the initial provisioning flow against this completed setup.
- `install/windows/msix/test-native.ps1` installs, uninstalls and cleans; it is not a health check. `test-desktop.ps1` accepts arbitrary nonempty human answers. Treat those as reviewed human claims, never automatic proof.

## Only when requested: reset or advanced work

Reset only when requested or authorized, after exporting pending evidence and normally shutting down the guest, closing Direct sessions and verifying the VM is off. Restore explicitly discards guest changes:

Resume each known pending run and verify its host `result.json` and `hashes.json` before reset. If evidence cannot be collected, report the blocker before discarding it. Shut down with the guest's Start > Power > Shut down, close its dedicated host console, then use a new elevated console for inventory and restore. Do not force shutdown.

```powershell
.\install\windows\acceptance\vm.ps1 -Action Restore -CheckpointName automation-ready-product-absent -DiscardGuestChanges
```

Use `clean-windows` only for a deliberate authorized clean-baseline trial. Read [environment.md](references/environment.md) only for advanced recovery, runner upgrades, server/fixture work or historical evidence/hashes. Its setup status and past results are historical; recheck live state. Those modes still require their own user scope.
