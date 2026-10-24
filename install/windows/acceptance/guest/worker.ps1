[CmdletBinding()]
param([string]$Root = 'C:\SkillholdAcceptance', [switch]$Once)
. (Join-Path $PSScriptRoot 'common.ps1')
$queue = Join-Path $Root 'queue'
$results = Join-Path $Root 'results'
$null = New-Item -ItemType Directory -Path $queue, $results -Force
# Global namespace prevents a second session of this dedicated user owning the desktop.
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$mutex = [Threading.Mutex]::new($false, ('Global\SkillholdAcceptance-' + $sid))
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { return }
    do {
        # Claims survive worker death. Never repeat an interrupted UI action.
        foreach ($file in @(Get-ChildItem -LiteralPath $queue -File | Where-Object { $_.Name -match '\.(json|claimed)$' } | Sort-Object Name)) {
            $claim = $file.FullName
            $resumed = $file.Extension -eq '.claimed'
            if (-not $resumed) {
                $claim = $file.FullName + '.claimed'
                try { [IO.File]::Move($file.FullName, $claim) } catch { continue }
            }
            try { $request = Read-GuestRequest $claim } catch {
                # Do not echo malformed content or manufacture a protocol runId.
                [IO.File]::Move($claim, ($claim + '.rejected'))
                continue
            }
            $directory = Join-Path $results $request.runId
            $final = Join-Path $directory 'result.json'
            if (Test-Path -LiteralPath $final) { Remove-Item -LiteralPath $claim; continue }
            $started = [DateTime]::UtcNow.ToString('o')
            $null = New-Item -ItemType Directory -Path $directory -Force
            $checkpoint = Join-Path $directory 'started.json'
            if ($resumed -or (Test-Path -LiteralPath $checkpoint)) {
                $result = New-GuestResult $request 'UNVERIFIED' 'Worker interrupted after claim; use a new runId to retry.' $started
            } else {
                Write-AtomicJson $checkpoint @{ startedUtc = $started; runId = $request.runId }
                $output = Join-Path $directory 'child.json'
                $outcome = Invoke-BoundedGuestChild (Join-Path $PSScriptRoot 'native-smoke.ps1') $output $request.runId $request.timeoutSeconds
                if ($outcome -eq 'timeout') {
                    $result = New-GuestResult $request 'FAIL' 'UIA child exceeded timeout and was terminated.' $started
                } elseif ($outcome -ne 'exited' -or -not (Test-Path -LiteralPath $output)) {
                    $result = New-GuestResult $request 'UNVERIFIED' 'UIA child did not produce evidence.' $started
                } else {
                    try {
                        $observation = [IO.File]::ReadAllText($output) | ConvertFrom-Json
                        if ($observation.status -cnotin @('PASS', 'FAIL', 'NEEDS_HUMAN') -or $observation.reason -isnot [string] -or $observation.reason.Length -gt 500) { throw 'Invalid child result.' }
                        $result = New-GuestResult $request $observation.status $observation.reason $started @($observation.checks)
                        $result.evidence = @($observation.evidence | Where-Object { $_ -ceq 'synthetic-window.png' })
                    } catch { $result = New-GuestResult $request 'UNVERIFIED' 'Invalid UIA child evidence.' $started }
                }
            }
            Write-AtomicJson $final $result
            Remove-Item -LiteralPath $claim
        }
        if (-not $Once) { Start-Sleep -Seconds 2 }
    } while (-not $Once)
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
