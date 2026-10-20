param([switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Native Windows x64 with Windows SDK and WinUI XAML build tools is required.' }
Push-Location $PSScriptRoot
try {
    dotnet --version
    dotnet restore WinUiProbe.csproj -r win-x64
    if ($LASTEXITCODE) { throw 'Restore failed.' }
    dotnet publish WinUiProbe.csproj -c Release -r win-x64 --no-restore -o artifacts/publish -bl:artifacts/build.binlog
    if ($LASTEXITCODE) { throw 'Native XAML publish failed.' }
    foreach ($name in @('Skillhold.WinUiProbe.exe', 'Skillhold.WinUiProbe.dll')) {
        if (-not (Test-Path -LiteralPath "artifacts/publish/$name")) { throw "Missing compiled output: $name" }
    }
    $makepri = Get-Command makepri.exe -ErrorAction SilentlyContinue
    if ($makepri) { $makepriPath = $makepri.Source }
    else {
        $makepriPath = Get-ChildItem -Path "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makepri.exe" -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $makepriPath) { throw 'Windows SDK MakePri is required to inspect compiled XAML resources.' }
    $priFiles = @(Get-ChildItem -LiteralPath artifacts/publish -Filter '*.pri' -File)
    if ($priFiles.Count -eq 0) { throw 'Publish did not produce a PRI resource index.' }
    $resources = @()
    $index = 0
    foreach ($pri in $priFiles) {
        $dump = Join-Path $PSScriptRoot "artifacts/probe-pri-$index.xml"
        & $makepriPath dump /if $pri.FullName /of $dump /dt detailed /o
        if ($LASTEXITCODE) { throw 'MakePri could not inspect the published resource index.' }
        [xml]$document = [IO.File]::ReadAllText($dump)
        foreach ($entry in $document.SelectNodes("//*[local-name()='NamedResource']")) {
            $resources += @($entry.GetAttribute('name'), $entry.GetAttribute('uri'))
        }
        $index++
    }
    # XAML compilation can embed XBF candidates inside the assembly PRI. It
    # need not emit loose App.xbf/ProbeWindow.xbf or use the name resources.pri.
    foreach ($resource in @('App', 'ProbeWindow')) {
        if (-not ($resources -match ('(?i)(^|[/\\])' + [regex]::Escape($resource) + '\.xbf$'))) {
            throw "Compiled resource index does not contain $resource XAML resources."
        }
    }
    if (-not $BuildOnly) { Start-Process -FilePath "$PSScriptRoot/artifacts/publish/Skillhold.WinUiProbe.exe" }
} finally { Pop-Location }
