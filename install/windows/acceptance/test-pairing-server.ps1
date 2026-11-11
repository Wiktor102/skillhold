# Inert source fixtures only. No server, VM, UI, authentication or product state.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
function Reject([scriptblock]$Action) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    Assert $rejected 'Expected unsafe input rejection.'
}
$tokens = $null; $errors = $null
$source = Join-Path $PSScriptRoot 'start-synthetic-server.ps1'
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
Assert ($errors.Count -eq 0) 'Launcher parse failed.'
foreach ($definition in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in @('Get-PairingServerSettings','Resolve-PairingManifestPath','Assert-PairingDirectoryAncestors') }, $true)) {
    . ([scriptblock]::Create($definition.Extent.Text))
}
# Execute actual parameter binding, with no launcher body.
$bind = [scriptblock]::Create($ast.ParamBlock.Extent.Text + '; @($Environment, $PairingMinutes, $StopAfterSeconds)')
$defaults = & $bind -DotnetPath 'inert'
Assert ($defaults[0] -eq 'Development' -and $defaults[1] -eq 10 -and $defaults[2] -eq 0) 'Defaults changed.'
foreach ($value in @([double]::NaN, [double]::PositiveInfinity, [double]::NegativeInfinity, 0, -1, 1440.01)) {
    Reject { & $bind -DotnetPath 'inert' -PairingMinutes $value }
}
foreach ($value in @(0, -1, 1801)) { Reject { & $bind -DotnetPath 'inert' -StopAfterSeconds $value } }
Reject { & $bind -DotnetPath 'inert' -Environment 'Staging' }
$null = & $bind -DotnetPath 'inert' -PairingMinutes 0.01 -StopAfterSeconds 1
$null = & $bind -DotnetPath 'inert' -PairingMinutes 1440 -StopAfterSeconds 1800 -Environment Production
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-pairing-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $fixture
try {
    $secret = Join-Path $fixture 'synthetic-secret'
    [IO.File]::WriteAllText($secret, 'inert-fixture-value')
    foreach ($environmentName in @('Development','Production')) {
        $settings = Get-PairingServerSettings $fixture $secret $environmentName 0.25 '127.0.0.1'
        Assert ($settings.ASPNETCORE_ENVIRONMENT -eq $environmentName -and $settings.DOTNET_ENVIRONMENT -eq $environmentName) 'Environment mismatch.'
        Assert ($settings.Authority__AllowInsecureCookies -ceq ($environmentName -eq 'Development').ToString().ToLowerInvariant()) 'Cookie policy mismatch.'
        Assert ($settings.Authority__PairingMinutes -ceq '0.25') 'Pairing lifetime mismatch.'
        Assert ($settings.Authority__BootstrapSecret -ceq 'inert-fixture-value') 'Child secret setting missing.'
        foreach ($key in @('Authority__DatabasePath','Library__StoreRoot','Library__CanonicalRoot','DevelopmentPackages__Root','DevelopmentPackages__PublicKeyPath','DevelopmentPackages__CurrentBuildPath')) {
            Assert ($settings[$key].StartsWith($fixture + [IO.Path]::DirectorySeparatorChar)) 'State escaped private root.'
        }
    }
    $reports = Join-Path $fixture '.artifacts/windows-acceptance'
    $null = New-Item -ItemType Directory -Path $reports -Force
    $new = Join-Path $reports 'new.json'
    Assert ((Resolve-PairingManifestPath $fixture $new) -ceq $new) 'New manifest rejected.'
    [IO.File]::WriteAllText($new, 'preserve')
    Reject { Resolve-PairingManifestPath $fixture $new }
    Reject { Resolve-PairingManifestPath $fixture (Join-Path $reports '../escape.json') }
    Reject { Resolve-PairingManifestPath $fixture (Join-Path $reports 'nested/new.json') }
    Reject { Resolve-PairingManifestPath $fixture (Join-Path $reports 'new.txt') }
    Reject { Resolve-PairingManifestPath $fixture (Join-Path $reports 'existing:stream.json') }
    # Execute the actual ancestor helper against inert metadata, including absent leaves.
    & {
        $candidate = [IO.Path]::GetFullPath((Join-Path $reports 'servers/11111111-1111-4111-8111-111111111111'))
        $ancestors = @()
        $current = $candidate
        while ($current) { $ancestors += $current; $current = [IO.Path]::GetDirectoryName($current) }
        $script:reparseAncestor = $null
        $script:fileAncestor = $null
        $script:missingLeaf = $false
        function Get-Item {
            param($LiteralPath, [switch]$Force, $ErrorAction)
            Assert ($ErrorAction -ceq 'Stop') 'Metadata errors must fail closed.'
            if ($script:missingLeaf -and $LiteralPath -eq $candidate) { throw [Management.Automation.ItemNotFoundException]::new('Inert absent leaf.') }
            [pscustomobject]@{
                Attributes = $(if ($LiteralPath -eq $script:reparseAncestor) { [IO.FileAttributes]::ReparsePoint } else { [IO.FileAttributes]::Directory })
                PSIsContainer = $LiteralPath -ne $script:fileAncestor
            }
        }
        Assert-PairingDirectoryAncestors $candidate
        $script:missingLeaf = $true
        Assert-PairingDirectoryAncestors $candidate
        foreach ($ancestor in $ancestors) {
            $script:reparseAncestor = $ancestor
            $script:missingLeaf = $false
            Reject { Assert-PairingDirectoryAncestors $candidate }
            if ($ancestor -ne $candidate) {
                $script:missingLeaf = $true
                Reject { Assert-PairingDirectoryAncestors $candidate }
            }
        }
        $script:reparseAncestor = $null
        $script:fileAncestor = $reports
        Reject { Assert-PairingDirectoryAncestors $candidate }
        function Get-Item { param($LiteralPath, [switch]$Force, $ErrorAction) throw [UnauthorizedAccessException]::new('Inert access denial.') }
        Reject { Assert-PairingDirectoryAncestors $candidate }
    }
    # Bind the tested helper to the actual creation boundary, before ACL/secret writes.
    $creation = '$null = New-Item -ItemType Directory -Path $root'
    Assert ($ast.Extent.Text.Contains('Assert-PairingDirectoryAncestors $root' + [Environment]::NewLine + $creation) -or
        $ast.Extent.Text.Contains('Assert-PairingDirectoryAncestors $root' + "`n" + $creation)) 'Root creation must follow ancestor validation.'
    # Execute the actual inherited-configuration guard with an inert environment provider mock.
    $guard = $ast.Find({ param($n) $n -is [Management.Automation.Language.ForEachStatementAst] -and $n.Extent.Text.StartsWith('foreach ($entry in Get-ChildItem Env:)') }, $true)
    Assert ($null -ne $guard) 'Inherited configuration guard missing.'
    function Get-ChildItem { param($Path) [pscustomobject]@{ Name = $script:overrideName } }
    foreach ($script:overrideName in @('Authority__DatabasePath','ASPNETCORE_Authority__AllowInsecureCookies','Kestrel__Endpoints__Http__Url','Library__StoreRoot','DevelopmentPackages__Root')) {
        Reject { & ([scriptblock]::Create($guard.Extent.Text)) }
    }
    $listenerGuard = $ast.Find({ param($n) $n -is [Management.Automation.Language.IfStatementAst] -and $n.Extent.Text.StartsWith('if (Get-NetTCPConnection') }, $true)
    function Get-NetTCPConnection { param($State, $LocalPort, $ErrorAction) [pscustomobject]@{ State = 'Listen' } }
    $Port = 51660
    Reject { & ([scriptblock]::Create($listenerGuard.Extent.Text)) }
    # Execute the real wait/deadline loop with a fake owned child. No process starts or stops.
    $loop = $ast.Find({ param($n) $n -is [Management.Automation.Language.WhileStatementAst] -and $n.Extent.Text.Contains('$child.WaitForExit(200)') }, $true)
    Assert ($null -ne $loop) 'Bounded wait loop missing.'
    foreach ($expired in @($false,$true)) {
        $child = [pscustomobject]@{ Kills = 0; Waits = 0 }
        $child | Add-Member ScriptMethod WaitForExit { param($milliseconds) $this.Waits++; return $this.Waits -gt 1 }
        $child | Add-Member ScriptMethod Kill { $this.Kills++ }
        $manifest = @{ status = 'running' }
        $StopAfterSeconds = 1
        $clock = @{ Elapsed = @{ TotalSeconds = $(if ($expired) { 1 } else { 0 }) } }
        & ([scriptblock]::Create($loop.Extent.Text))
        Assert ($child.Kills -eq [int]$expired) 'Deadline stopped wrong child or stopped before deadline.'
        if ($expired) { Assert ($manifest.status -ceq 'deadline-reached') 'Deadline status missing.' }
    }
    'PASS: parameter, isolated settings, manifest and ancestor guards, inherited override and owned-child deadline fixtures. No live process launched.'
} finally {
    # Only this randomly named temporary fixture is removed.
    $resolved=[IO.Path]::GetFullPath($fixture)
    $temporaryRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if(-not $resolved.StartsWith($temporaryRoot,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notlike 'skillhold-pairing-*'){throw 'Fixture cleanup boundary.'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
