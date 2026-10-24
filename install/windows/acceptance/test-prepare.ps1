# Actual helper functions with local mocks only. No VM/auth/desktop operations.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'prepare.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'prepare.ps1 did not parse.' }
foreach ($name in @('Assert-PrepareVM', 'Assert-PrepareCredential', 'Get-PrepareDecision', 'Save-PrepareStatus', 'Stop-PrepareGuest', 'Save-PrepareCheckpoint')) {
    $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name }, $true)
    if ($null -eq $node) { throw ('Missing helper: ' + $name) }
    . ([scriptblock]::Create($node.Extent.Text))
}
function Assert-Rejected([scriptblock]$Action) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    if (-not $rejected) { throw 'Unsafe input was accepted.' }
}
$vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
$evidenceRoot = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-prepare-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $evidenceRoot
$observations = New-Object 'Collections.Generic.List[object]'
$decision = 'not-inspected'
$receipts = @()
try {
    $receipts += (Save-PrepareStatus 'NEEDS_HUMAN' 'synthetic' 'empty-list' | ConvertFrom-Json)
    $observations.Add(@{ synthetic = $true })
    $receipts += (Save-PrepareStatus 'NEEDS_HUMAN' 'synthetic' 'populated-list' | ConvertFrom-Json)
    if ($receipts[0].observations.Count -ne 0 -or $receipts[1].observations.Count -ne 1 -or
        -not $receipts[1].observations[0].synthetic) { throw 'Prepare observations did not survive JSON serialization.' }
} finally {
    foreach ($receipt in $receipts) {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($receipt.reportPath)) -ine [IO.Path]::GetFullPath($evidenceRoot)) { throw 'Unsafe fixture path.' }
        Remove-Item -LiteralPath $receipt.reportPath -Force
    }
    Remove-Item -LiteralPath $evidenceRoot
}
$vmFixture = [pscustomobject]@{ Name = 'Skillhold-PR24-W11'; Id = $vmId; State = 'Running' }
Assert-PrepareVM $vmFixture
Assert-Rejected { Assert-PrepareVM ([pscustomobject]@{ Name = 'other'; Id = $vmId }) }
Assert-Rejected { Assert-PrepareVM ([pscustomobject]@{ Name = 'Skillhold-PR24-W11'; Id = [guid]::Empty }) }
Assert-Rejected { Assert-PrepareCredential $null }
Assert-Rejected { Assert-PrepareCredential ([Management.Automation.PSCredential]::new('synthetic', [Security.SecureString]::new())) }
$password = [Security.SecureString]::new()
$password.AppendChar('x')
Assert-PrepareCredential ([Management.Automation.PSCredential]::new('synthetic', $password))
$password.Dispose()
if ((Get-PrepareDecision @()) -cne 'capture-clean' -or
    (Get-PrepareDecision @([pscustomobject]@{ Name = 'clean-windows' })) -cne 'preserve-clean-continue' -or
    (Get-PrepareDecision @([pscustomobject]@{ Name = 'clean-windows' }, [pscustomobject]@{ Name = 'automation-ready-product-absent' })) -cne 'preserve-ready-stop') { throw 'Checkpoint preservation decision failed.' }
$script:stops = 0; $script:receives = 0; $script:fixtureMode = 'timeout'
function Get-VM { param($Id) if ($Id -ne $vmId) { throw 'Wrong VM requested.' }; return $vmFixture }
function Stop-VM {
    [CmdletBinding()]
    param($VM, [switch]$AsJob, [switch]$Confirm)
    Assert-PrepareVM $VM
    if (-not $AsJob -or $Confirm) { throw 'Shutdown must use an asynchronous graceful request.' }
    $script:stops++
    [pscustomobject]@{ State = 'Completed' }
}
function Wait-Job {
    param($Job, $Timeout)
    if ($Timeout -ne 40) { throw 'Shutdown deadline changed.' }
    if ($script:fixtureMode -eq 'timeout') { return $null }
    $vmFixture.State = 'Off'
    return $Job
}
function Receive-Job { param($Job) $script:receives++ }
# Unknown cmdlet parameters, including Force/TurnOff, are rejected by this mock.
Assert-Rejected { Stop-PrepareGuest }
if ($script:stops -ne 1 -or $script:receives -ne 0) { throw 'Timed out shutdown continued.' }
$script:fixtureMode = 'success'
Stop-PrepareGuest
if ($script:stops -ne 2 -or $script:receives -ne 1) { throw 'Graceful shutdown failed.' }
Stop-PrepareGuest
if ($script:stops -ne 2) { throw 'Off VM was stopped again.' }
# A failed baseline must reject before any shutdown/checkpoint work.
$vmFixture.State = 'Running'
Assert-Rejected { Save-PrepareCheckpoint 'clean-windows' ([pscustomobject]@{ status = 'UNVERIFIED'; baselineReady = $false; phase = 'clean-windows' }) }
if ($script:stops -ne 2) { throw 'Failed baseline changed VM state.' }
# A concurrently created checkpoint is preserved after graceful shutdown.
function Get-VMSnapshot { param($VM) [pscustomobject]@{ Name = 'clean-windows' } }
Assert-Rejected { Save-PrepareCheckpoint 'clean-windows' ([pscustomobject]@{ status = 'PASS'; baselineReady = $true; phase = 'clean-windows' }) }
if ($script:stops -ne 3) { throw 'Checkpoint guard did not use graceful shutdown.' }
Write-Output 'PASS: parser, fixed VM/credential guards, checkpoint decisions, bounded shutdown and checkpoint preservation. No Hyper-V/auth/UI operations.'
