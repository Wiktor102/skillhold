Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-AtomicJson([string]$Path, $Value) {
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
        # Same-volume rename publishes a complete file; never replace final evidence.
        [IO.File]::Move($temporary, $Path)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    }
}

function Read-GuestRequest([string]$Path) {
    if ((Get-Item -LiteralPath $Path).Length -gt 4096) { throw 'Request exceeds 4096 bytes.' }
    $request = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    $fields = @('schemaVersion', 'runId', 'scenario', 'timeoutSeconds')
    if ($null -eq $request -or @($request.PSObject.Properties).Count -ne 4 -or
        @($request.PSObject.Properties.Name | Where-Object { $_ -cnotin $fields }).Count -ne 0) { throw 'Invalid request fields.' }
    if (($request.schemaVersion -isnot [int] -and $request.schemaVersion -isnot [long]) -or $request.schemaVersion -ne 1 -or
        $request.runId -isnot [string] -or $request.runId -cnotmatch '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' -or
        $request.scenario -cne 'native-smoke' -or
        ($request.timeoutSeconds -isnot [int] -and $request.timeoutSeconds -isnot [long]) -or
        $request.timeoutSeconds -lt 1 -or $request.timeoutSeconds -gt 120) { throw 'Invalid request values.' }
    $request.runId = ([guid]$request.runId).ToString('D')
    return $request
}

function New-GuestResult($Request, [string]$Status, [string]$Reason, [string]$StartedUtc, [array]$Checks = @()) {
    return [ordered]@{
        schemaVersion = 1; runId = $Request.runId; scenario = $Request.scenario
        status = $Status; reason = $Reason; startedUtc = $StartedUtc
        completedUtc = [DateTime]::UtcNow.ToString('o'); checks = $Checks; evidence = @()
    }
}

function Invoke-BoundedGuestChild([string]$ScriptPath, [string]$OutputPath, [string]$RunId, [int]$TimeoutSeconds) {
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -Mta -File "{0}" -OutputPath "{1}" -RunId "{2}"' -f $ScriptPath, $OutputPath, $RunId
    # Hide only the console. SW_HIDE startup state can suppress the child's first form.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $start.Arguments = $arguments
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $child = [Diagnostics.Process]::Start($start)
    try {
        if (-not $child.WaitForExit($TimeoutSeconds * 1000)) {
            $child.Kill()
            $null = $child.WaitForExit(5000)
            return 'timeout'
        }
        if ($child.ExitCode -ne 0) { return 'failed' }
        return 'exited'
    } finally { $child.Dispose() }
}
