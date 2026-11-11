# Reusable Windows acceptance environment

Setup for [PR #24](https://github.com/Wiktor102/skills-sync/pull/24) is validated.
The synthetic guest UIA smoke passed, both checkpoints exist, and the VM is off.
No Skillhold package, test certificate, enrollment or full product acceptance was
run. One agent owns the guest desktop at a time.

## Actual environment

| Item                | Value                                                                           |
| ------------------- | ------------------------------------------------------------------------------- |
| VM                  | `Skillhold-PR24-W11`                                                            |
| VM GUID             | `3d705911-139f-44e1-909c-94f9786ec130`                                          |
| Disk/configuration  | `D:\SkillholdAcceptance\VMs\Skillhold-PR24-W11`, `os.vhdx`                      |
| Hardware            | Gen2, 4 vCPU, fixed 8 GiB RAM, 80 GiB dynamic disk, Secure Boot, vTPM           |
| Guest               | Windows 11 Enterprise Evaluation build 26300; Windows PowerShell 5.1.26100.9444 |
| Test account        | `agent`; human enters its nonempty password privately                           |
| Network             | Existing `Default Switch`; no host firewall or trust changes                    |
| Guest scripts       | `C:\SkillholdAcceptance\guest`                                                  |
| Guest queue/results | `C:\SkillholdAcceptance\queue`, `C:\SkillholdAcceptance\results`                |
| Host evidence       | `F:\2026\skillhold\.artifacts\windows-acceptance`                               |
| Clean checkpoint    | `clean-windows`, ID `804c28a6-572d-4c96-8867-2870a9fa5c22`                      |
| Ready checkpoint    | `automation-ready-product-absent`, ID `582dc067-af37-49d2-8af6-ec9f8773d0fb`    |

The operator confirmed Microsoft evaluation media and eligible use. ISO
`D:\Skillhold-PR24-disposable-20261020\windows11-eval.iso` is 8,225,329,152 bytes,
SHA256 `BC3F24086EBADC94489066B5AD78089E2CF5C3491E90E790BB81A2B199C10E38`.
Evaluation expiry remains a guest installation property.

Prepared from `t3/implement-stage-10a` at
`f565091c85822802e84cdb79328f8ce23e530706`, directly based on `main` at
`0341fd18515c1397ced2ed4832a246532844c37d`. No pending parent or stack.
Existing work, VM artifacts and failed-run evidence were preserved. This
preparation commit contains the runner, skill and documentation; machine evidence
remains local and ignored. No host reboot or product changes were performed.

## Routine launch, smoke and resume

Use an elevated **Windows PowerShell 5.1** host console. Start the existing VM:

```powershell
Set-Location F:\2026\skillhold
.\install\windows\acceptance\vm.ps1 -Action Start
vmconnect.exe localhost Skillhold-PR24-W11
```

Sign in manually as `agent` and leave the guest desktop unlocked. The existing
per-user `SkillholdAcceptance-<guest SID>` task starts the limited Interactive
worker at logon. No stored task password or automatic sign-in is configured.
PowerShell Direct transports files; it does not create an interactive desktop.
Host computer-use cannot directly inspect guest controls.

In the host console, run one smoke. Enter guest credentials only in the local
credential dialog. The helper can reuse an existing authenticated Direct session.

```powershell
.\install\windows\acceptance\operator.ps1 -Phase Smoke
# If host collection times out, use the original printed GUID:
.\install\windows\acceptance\operator.ps1 -Phase Resume -RunId <original-guid>
```

Save the printed run ID. Resume collects that run without resubmitting it.
A completed result never reruns. After an interrupted claim or a locked-desktop
result, resolve the stated gate and deliberately submit a new smoke GUID.
Close the dedicated host console when finished to release retained authentication.
Never paste credentials or enable transcripts around credential entry.

For direct module use with a caller-owned session:

```powershell
Import-Module .\install\windows\acceptance\host.psm1 -Force
$guestCredential = Get-Credential -Message 'Dedicated acceptance guest account only'
$s = New-PSSession -VMName Skillhold-PR24-W11 -Credential $guestCredential
$smoke = Invoke-SkillholdScenario -Session $s
$smoke | ConvertTo-Json -Compress
Resume-SkillholdScenario -Session $s -RunId $smoke.runId | ConvertTo-Json -Compress
Remove-PSSession $s
```

The worker polls every two seconds. The smoke child has a 20-second deadline,
with bounded termination and a 125-second orphan watchdog. Host collection
defaults to 30 seconds; dispatch can add 10 seconds. Authentication and human
sign-in are separate operator gates. An unfinished remoting job remains
caller-owned rather than blocking cancellation. Do not overlap desktop agents,
human input or smoke retries; after interruption, allow the watchdog to expire.

## Reset and recovery

Export pending evidence before reset. Shut down Windows normally inside the
guest and close its Direct session. Restore requires an off VM and explicitly
discards guest changes after the selected checkpoint:

```powershell
.\install\windows\acceptance\vm.ps1 -Action Restore -CheckpointName automation-ready-product-absent -DiscardGuestChanges
.\install\windows\acceptance\vm.ps1 -Action Start
vmconnect.exe localhost Skillhold-PR24-W11
```

Sign in manually, reconnect transport and use a new smoke GUID. Host evidence
survives reset, while later guest files may not. Use `clean-windows` instead
only for a deliberate clean-baseline trial. Both checkpoints preserve an OS
without developer SDKs/dotnet or Skillhold state. The clean checkpoint includes
the initial inert script staging, before worker registration.

For missing results, `inspect.ps1 -RunId <guid>` reads task/worker/queue metadata
without restarting or resubmitting. If the expected worker is absent,
`start-worker.ps1 -RunId <guid>` can register/start the limited Interactive task
from an authenticated host session after verifying bundle hashes and the
signed-in desktop owner's SID. The manual alternative **inside the guest** is:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File C:\SkillholdAcceptance\guest\bootstrap.ps1 -DedicatedGuest
```

For a new VM, use `vm.ps1 -Action Inventory` first. Creation refuses existing
VMs/paths and requires legitimate ISO/license confirmation. `prepare.ps1` is
initial provisioning, not the routine launch command. Never rerun
`finish-setup.ps1` against this completed setup. Reviewed bundle changes use
`upgrade-runner.ps1 -PreviousRunId <failed-run> -BeforeManifestPath <frozen-manifest>`;
it archives all six old bundle files and preserves prior evidence. Differing
existing staging is otherwise rejected without changing its ACLs or bytes.
No helper forces power-off, deletes a VM, changes host trust or enables auto-logon.

## Verified result and evidence format

Actual smoke `0ca9eaef-2a92-414f-8f5d-f186aacbbc23` passed on
2026-10-24 at 20:26:44 UTC. The UIA child ran MTA in unlocked guest session 2,
found its own Win32 dialog by PID/HWND, and read the exact synthetic sentence
from its owned native `Static` child. Windows reported `ControlType.Pane`;
acceptance also requires exact UIA Name, nonzero distinct child HWND and verified
PID/dialog root/class. A separate STA thread owns the dialog. No success
screenshot was taken. This proves the transport and guest desktop UIA path,
not any product behavior.

Relevant files under the host evidence root:

- `runs\0ca9eaef-2a92-414f-8f5d-f186aacbbc23\result.json`, SHA256
  `A3751CE423176AD9001B76D3889F19B8479873579F0A5A19C0D8C9736F9EA36C`.
- `baselines\3d705911-139f-44e1-909c-94f9786ec130\automation-ready-product-absent-a93c0d7a-529a-44ea-95dc-267318afb02b.json`,
  SHA256 `45B8E187028983012CAA7FD4EE0A317DD34026AA9159C33C312E20B603551FEC`.
- `clean-checkpoint.json` binds the clean baseline hash
  `0B9429693DBEA745D2BB427A605462C3E3920EC0100C37B5C245BBC847CD536B`.
- `finish-checkpoint-15eb2266-8037-4447-85c7-8f051b15a1ab.json` records checkpoint
  creation PASS. The original final wrapper reported UNVERIFIED during its
  confirmation step; preserve it. `ready-verification-20261024.json` independently
  confirms both actual Hyper-V snapshot IDs and off state without mutation.
- `environment-validated-20261024.json` records final status and current script
  hashes. Earlier FAIL runs and archived guest bundles remain intact.

Requests allow only `schemaVersion`, `runId`, `scenario`, `timeoutSeconds`.
Only `native-smoke` is implemented in this established queue. Future queue scenarios need explicit allowlists,
assertions and deadlines; queue JSON cannot execute arbitrary scripts. Result
JSON contains status, reason, UTC times, named checks/observations and relative
evidence names. Statuses mean:

| Status      | Meaning                                                         |
| ----------- | --------------------------------------------------------------- |
| PASS        | Implemented automatic assertions observed their required values |
| FAIL        | Assertion failure or child deadline exceeded                    |
| UNVERIFIED  | Incomplete evidence, interrupted work or transport failure      |
| NEEDS_HUMAN | Stated sign-in/unlock or other human gate                       |

Host `runs\<guid>\request.json` binds VM/request hash before dispatch.
`result.json` preserves validated guest bytes; `hashes.json` hashes evidence.
Separate `transport-*.json` observations preserve timeouts even after later
collection succeeds. PNG transfer is allowlisted and bounded. Only failure
captures the owned synthetic window; ordinary polling and success take no image.
Future visual assertions need their own explicit capture policy. No credentials,
real skill contents or unrelated desktop screenshots belong in reports.

## Server fixtures and remaining acceptance

`start-synthetic-server.ps1` starts a new empty Development server state under
`.artifacts\windows-acceptance\servers`, with a private bootstrap-secret file,
isolated database/store/catalog and controlled endpoint configuration. It
rejects inherited overrides and accepts only loopback or a local Hyper-V NIC
address. It adds no firewall rule and enrolls no account, device or skills.

```powershell
.\install\windows\acceptance\start-synthetic-server.ps1 -DotnetPath C:\Users\wikto\AppData\Local\Skillhold\Toolchains\dotnet\dotnet.exe
# Ctrl+C stops it; each invocation creates separate empty state.
```

Host-only `/api/bootstrap` and `/` probes returned HTTP 200 on
`127.0.0.1:51660`; that listener was stopped. Guest connectivity remains
UNVERIFIED. For later pairing, choose `-ListenAddress <host-Hyper-V-IPv4>` and
probe from the guest with a five-second deadline. Any firewall/trust change
requires specific operator involvement. Production HTTPS and enrollment need
separate disposable fixtures.

The clean image has preinstalled Windows App Runtime 1.3, CBS 1.6/CBS 2 and
Runtime 2 version 2.5.1.0. It cannot prove dependency behavior with these absent.
Preserve it; obtain another legitimate image for that trial. No developer
runtime was added. Win10 build 19041 media/license and its baseline remain missing.

Retained `F:\2026\sh24rem-1023\accepted-product-1.7.0.8.msix` is 174,668,831 bytes,
SHA256 `A1E94BD999FC6AC2EE708C7ED62EA5C71E9441AE17F58D4D1A6B799695A3124B`.
Historical metadata identifies `Skillhold.Development` 1.7.0.8, source
`937dd421848d557f91f00a312e823dc4b9b10358`, signer expiry 2026-10-25 16:03:57 UTC.
Its hash was checked; current signing suitability was not established. No install
or certificate import occurred. Development packages lack production remote
updates; updater trials need signed compatible A/B packages, increasing versions,
matching identity/publisher and release manifests. An `enrolled-version-a`
checkpoint remains a prerequisite requiring actual synthetic enrollment fixtures;
setup deliberately refuses to create it.

Real pairing approve/cancel/deny/expire/retry/policy, both startup states across
logout/in and Explorer restart, warm/cold toast clicks/grouping/quiet/catch-up,
clean Win10/Win11 installs, both windows' keyboard/Narrator/theme/contrast/scaling,
physical mixed DPI and interrupted updates retaining actual offline edits/outbox
remain product acceptance work. Human login/elevation, Narrator listening and
physical monitor observations remain manual gates. `msix/test-native.ps1`
installs/uninstalls/cleans; never use it as a setup health check. Its external
sentinel cannot prove enrolled outbox preservation. `test-desktop.ps1` accepts
arbitrary nonempty human answers as passed except UNVERIFIED; those are reviewed
human claims, not automatic verdicts.

## Pairing follow-up, 2026-10-25

The separate [pairing product runner](../../../../install/windows/acceptance/PAIRING.md)
was added under explicit user scope. It does not change the smoke queue or its
protocol. Fresh native smoke `7eb7f063-2cc9-4781-87d1-32139fb52839` passed. The
live VM's parent snapshot is the documented automation-ready checkpoint; its
absence baseline passed and guest Development bootstrap connectivity returned
HTTP 200.

The retained Development MSIX `1.7.0.8`, source `937dd421848d557f91f00a312e823dc4b9b10358`,
was installed in the disposable guest. Its public certificate was trusted only
there. Deployment collection timed out; independent recovery later verified the
registered package and staging hashes without reinstalling. Clean checkpoints
were preserved. No host trust, security policy or clock was changed.

Native run `9ba3d39d-9f4c-474e-a08e-252ae6df89c3` is UNVERIFIED. It launched
tray PID 9312 in session 2 but did not discover the pairing controls. A separate
redacted raw-view diagnostic found the actual setup window and expected control
IDs. Neither run completed tray cleanup; no startup-error finding is established.
The observed native enrollment and scoped-agent counts are zero. Startup defaults
in the incomplete result are not observations of Windows startup state.

An independent real-server control waited for its actual ten-minute advertised
deadline. Status was HTTP 200/pending before it and status/claim were HTTP 401
after it. A real Production server refused host HTTP with 400 `https_required`.
These are server observations, not passed native UI cases. No owner approval,
denial, successful enrollment or first applied revision/hash was exercised. A
second physical device was unavailable. All those gates, the separate 15-minute
UI timeout, user/policy startup states and reproducible native API failures remain
open.

Evidence is under `.artifacts/windows-acceptance/pairing/e795ec47-7758-4891-8b8d-eba9c06dbfca`.
Original failures, native result, separate diagnostic and their hashes are
preserved. The pending-run marker must be resolved before another native case or
reset. Recheck current tray/process and operator state rather than treating this
dated account as live health.
