# Safe on the host: no forms, UIA, task registration or interactive desktop calls.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-guest-tests-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
try {
    foreach ($script in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1') {
        $tokens = $null; $errors = $null
        $null = [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$errors)
        if ($errors.Count) { throw ('Parse failed: ' + $script.Name) }
    }
    $id = [guid]::NewGuid().ToString('D')
    $valid = @{ schemaVersion = 1; runId = $id; scenario = 'native-smoke'; timeoutSeconds = 20 }
    $path = Join-Path $root 'request.json'
    Write-AtomicJson $path $valid
    if ((Read-GuestRequest $path).runId -cne $id) { throw 'Roundtrip failed.' }
    foreach ($bad in @('{', '{}', ('{"schemaVersion":1,"runId":"../bad","scenario":"native-smoke","timeoutSeconds":20}'), ($valid | ConvertTo-Json).Replace('20', '0'), ($valid | ConvertTo-Json).Replace('20', '121'), ($valid | ConvertTo-Json).Replace('20', '"20"'), ($valid | ConvertTo-Json).Replace('native-smoke', 'unknown'), (' ' * 4097))) {
        [IO.File]::WriteAllText($path, $bad)
        $rejected = $false
        try { $null = Read-GuestRequest $path } catch { $rejected = $true }
        if (-not $rejected) { throw 'Invalid request accepted.' }
    }
    $queue = Join-Path $root 'queue'
    $null = New-Item -ItemType Directory -Path $queue
    Write-AtomicJson (Join-Path $queue ($id + '.json.claimed')) $valid
    & (Join-Path $PSScriptRoot 'worker.ps1') -Root $root -Once
    $final = Join-Path $root ('results\' + $id + '\result.json')
    if ((Get-Content -LiteralPath $final -Raw | ConvertFrom-Json).status -cne 'UNVERIFIED') { throw 'Interrupted claim was rerun.' }
    $hash = (Get-FileHash -LiteralPath $final).Hash
    Write-AtomicJson (Join-Path $queue ($id + '.json')) $valid
    & (Join-Path $PSScriptRoot 'worker.ps1') -Root $root -Once
    if ((Get-FileHash -LiteralPath $final).Hash -cne $hash) { throw 'Completed result changed.' }
    $stub = Join-Path $root 'sleep.ps1'
    [IO.File]::WriteAllText($stub, 'param($OutputPath,$RunId) Start-Sleep -Seconds 30')
    if ((Invoke-BoundedGuestChild $stub (Join-Path $root 'unused.json') $id 1) -cne 'timeout') { throw 'Child was not bounded.' }
    [IO.File]::WriteAllText($stub, 'param($OutputPath,$RunId) exit 3')
    if ((Invoke-BoundedGuestChild $stub (Join-Path $root 'unused.json') $id 5) -cne 'failed') { throw 'Child failure was not detected.' }
    $outputWithSpaces = Join-Path $root 'child output.json'
    [IO.File]::WriteAllText($stub, 'param($OutputPath,$RunId) [IO.File]::WriteAllText($OutputPath, $RunId); exit 0')
    if ((Invoke-BoundedGuestChild $stub $outputWithSpaces $id 5) -cne 'exited' -or
        [IO.File]::ReadAllText($outputWithSpaces) -cne $id) { throw 'Child success or quoted arguments failed.' }
    [IO.File]::WriteAllText($stub, 'param($OutputPath,$RunId) @{ runId = $RunId; childApartmentState = [Threading.Thread]::CurrentThread.GetApartmentState().ToString() } | ConvertTo-Json | Set-Content -LiteralPath $OutputPath; exit 0')
    if ((Invoke-BoundedGuestChild $stub $outputWithSpaces $id 5) -cne 'exited') { throw 'Apartment child failed.' }
    $childObservation = Get-Content -LiteralPath $outputWithSpaces -Raw | ConvertFrom-Json
    if ($childObservation.runId -cne $id -or $childObservation.childApartmentState -cne 'MTA') { throw 'Actual child apartment was not MTA.' }
    Write-Host 'Parser, request rejection, interrupted claim, completed deduplication and bounded child timeout/failure/success with quoted arguments and observed child MTA passed. No desktop smoke executed.'
} finally {
    # Only the exact private test directory created above is removed.
    $resolvedRoot = [IO.Path]::GetFullPath($root)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        ((Get-Item -LiteralPath $resolvedRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
