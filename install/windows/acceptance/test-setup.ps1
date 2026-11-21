# Safe host tests of setup guards. No desktop, VM, auth, trust or product launch.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
foreach ($file in Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -File | Where-Object Extension -in '.ps1', '.psm1') {
    $tokens = $null; $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ('Parse failed: ' + $file.Name) }
}
$tokens = $null; $errors = $null
$operatorAst = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'operator.ps1'), [ref]$tokens, [ref]$errors)
$credentialGuard = $operatorAst.Find({ param($node) $node -is [Management.Automation.Language.IfStatementAst] -and $node.Extent.Text.StartsWith('if ($null -eq $GuestCredential -or') }, $true)
if ($null -eq $credentialGuard) { throw 'Empty-password guard was not found.' }
$GuestCredential = [Management.Automation.PSCredential]::new('synthetic', [Security.SecureString]::new())
$result = [ordered]@{ status = 'UNVERIFIED' }
$script:credentialReports = 0
function Save-OperatorResult { $script:credentialReports++ }
& ([scriptblock]::Create($credentialGuard.Extent.Text))
if ($result.status -cne 'NEEDS_HUMAN' -or $script:credentialReports -ne 1) { throw 'Empty credential was not rejected with a human gate report.' }
$GuestCredential = $null
$originalEndpoint = [Environment]::GetEnvironmentVariable('Kestrel__Endpoints__Http__Url', 'Process')
try {
    $env:Kestrel__Endpoints__Http__Url = 'http://0.0.0.0:51660'
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'start-synthetic-server.ps1') -DotnetPath 'not-a-runtime' } catch { $rejected = $_.Exception.Message -like 'Inherited server configuration*' }
    if (-not $rejected) { throw 'Inherited Kestrel endpoint was not rejected before preparation.' }
} finally { [Environment]::SetEnvironmentVariable('Kestrel__Endpoints__Http__Url', $originalEndpoint, 'Process') }

$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'guest/bootstrap.ps1'), [ref]$tokens, [ref]$errors)
$guard = $ast.Find({ param($node) $node -is [Management.Automation.Language.IfStatementAst] -and $node.Extent.Text.StartsWith('if ($existing)') }, $true)
if ($null -eq $guard) { throw 'Existing-task guard was not found.' }
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$action = [pscustomobject]@{ Execute = 'synthetic.exe'; Arguments = 'synthetic' }
$existing = [pscustomobject]@{ Actions = @($action); Principal = [pscustomobject]@{ UserId = $sid; LogonType = 'Interactive'; RunLevel = 'Highest' } }
$rejected = $false
try { & ([scriptblock]::Create($guard.Extent.Text)) } catch { $rejected = $_.Exception.Message -like 'Existing task differs*' }
if (-not $rejected) { throw 'Elevated existing task was accepted.' }

$root = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-staging-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
# Restrict only this newly created fixture directory, never an existing folder.
$privateAcl = New-Object Security.AccessControl.DirectorySecurity
$privateAcl.SetAccessRuleProtection($true, $false)
$privateAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
Set-Acl -LiteralPath $root -AclObject $privateAcl
$module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
try {
    & $module {
        param($root, $sid)
        function Get-DirectVM($Session) { '11111111-1111-1111-1111-111111111111' }
        function Invoke-GuestExchange($Session, [scriptblock]$Script, [array]$Arguments, [int]$Seconds) {
            if ($script:fixtureTransport -eq 'timeout') { throw [TimeoutException]::new('synthetic private detail') }
            if ($script:fixtureTransport -eq 'exception') { throw [InvalidOperationException]::new('synthetic private detail') }
            $localScript = [scriptblock]::Create($Script.ToString().Replace("'C:\SkillholdAcceptance'", ("'" + $root.Replace("'", "''") + "'")))
            if ($script:fixtureTransport -eq 'acl') {
                $localScript = [scriptblock]::Create($localScript.ToString().Replace('Set-Acl -LiteralPath $path -AclObject $acl', "throw [UnauthorizedAccessException]::new('synthetic private detail')"))
            }
            $wireArguments = [Management.Automation.PSSerializer]::Deserialize([Management.Automation.PSSerializer]::Serialize($Arguments))
            $remoteResult = & $localScript @wireArguments
            [Management.Automation.PSSerializer]::Deserialize([Management.Automation.PSSerializer]::Serialize($remoteResult))
        }
        $script:fixtureTransport = 'normal'
        $fresh = Join-Path $root 'fresh'
        $stagingRoot = $root
        $root = $fresh
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.status -cne 'NEEDS_HUMAN') { throw ('Fresh staging failed: ' + ($result | ConvertTo-Json -Compress)) }
        $before = @{}
        foreach ($name in @('common.ps1', 'worker.ps1', 'native-smoke.ps1', 'bootstrap.ps1', 'baseline.ps1', 'README.md')) {
            $path = Join-Path $fresh ('guest/' + $name)
            if ((Get-FileHash -LiteralPath $path).Hash -cne (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot ('guest/' + $name))).Hash) { throw 'Fresh bundle bytes differ.' }
            $before[$path] = @((Get-FileHash -LiteralPath $path).Hash, (Get-Item -LiteralPath $path).LastWriteTimeUtc.Ticks, (Get-Acl -LiteralPath $path).Sddl)
        }
        foreach ($path in @($fresh, "$fresh\guest", "$fresh\queue", "$fresh\results")) {
            $acl = Get-Acl -LiteralPath $path
            if (-not $acl.AreAccessRulesProtected) { throw 'Fresh staging ACL inherits access.' }
            $identities = @($acl.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value })
            if ($identities.Count -ne 3 -or @($identities | Where-Object { $_ -cnotin @($sid, 'S-1-5-32-544', 'S-1-5-18') }).Count) { throw 'Fresh staging ACL identities differ.' }
            $before[$path] = @($acl.Sddl)
        }
        $ownerPath = Join-Path $fresh 'owner.json'
        $before[$ownerPath] = @((Get-FileHash -LiteralPath $ownerPath).Hash, (Get-Item -LiteralPath $ownerPath).LastWriteTimeUtc.Ticks, (Get-Acl -LiteralPath $ownerPath).Sddl)
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.status -cne 'NEEDS_HUMAN') { throw 'Idempotent staging failed.' }
        foreach ($path in $before.Keys) {
            $now = if ((Get-Item -LiteralPath $path).PSIsContainer) { @((Get-Acl -LiteralPath $path).Sddl) } else { @((Get-FileHash -LiteralPath $path).Hash, (Get-Item -LiteralPath $path).LastWriteTimeUtc.Ticks, (Get-Acl -LiteralPath $path).Sddl) }
            if (($now -join '|') -cne ($before[$path] -join '|')) { throw 'Idempotent staging changed existing bytes, timestamps or ACLs.' }
        }
        $root = Join-Path $stagingRoot 'partial'
        $null = New-Item -ItemType Directory -Path $root
        $partialAcl = (Get-Acl -LiteralPath $root).Sddl
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.failureStage -cne 'owner-preflight' -or $result.failureCode -cne 'owner-missing' -or @(Get-ChildItem -LiteralPath $root -Force).Count -ne 0 -or (Get-Acl -LiteralPath $root).Sddl -cne $partialAcl) { throw 'Partial staging was changed or not diagnosed.' }
        $null = New-Item -ItemType Directory -Path (Join-Path $root 'owner.json')
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.failureCode -cne 'owner-unsafe') { throw 'Unsafe owner was not distinguished from missing owner.' }
        $root = Join-Path $stagingRoot 'acl-failure'
        $script:fixtureTransport = 'acl'
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.failureStage -cne 'directory-acl' -or $result.failureType -cne 'access-denied' -or -not (Test-Path -LiteralPath $root)) { throw 'ACL failure diagnostic or preserved partial directory differs.' }
        $script:fixtureTransport = 'normal'
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.failureCode -cne 'owner-missing') { throw 'ACL failure retry did not preserve missing-owner gate.' }
        foreach ($mode in @('timeout', 'exception')) {
            $script:fixtureTransport = $mode
            $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
            $expectedCode = if ($mode -eq 'timeout') { 'transport-timeout' } else { 'transport-exception' }
            if ($result.failureStage -cne 'transport' -or $result.failureCode -cne $expectedCode -or ($result | ConvertTo-Json -Compress) -like '*synthetic private detail*') { throw 'Transport diagnostics differ or leak exception details.' }
        }
        $script:fixtureTransport = 'normal'
        $root = $stagingRoot
        foreach ($name in @('guest', 'queue', 'results')) { $null = New-Item -ItemType Directory -Path (Join-Path $root $name) }
        [IO.File]::WriteAllText((Join-Path $root 'owner.json'), (@{ schemaVersion = 1; guestUserSid = $sid } | ConvertTo-Json))
        $different = Join-Path $root 'guest/common.ps1'
        [IO.File]::WriteAllText($different, 'synthetic existing different bundle')
        $beforeAcl = (Get-Acl -LiteralPath $root).Sddl
        $beforeHash = (Get-FileHash -LiteralPath $different).Hash
        $result = Initialize-SkillholdGuest -Session 'fixture' -GuestUserSid $sid
        if ($result.status -cne 'UNVERIFIED' -or $result.failureStage -cne 'bundle-preflight' -or (Get-Acl -LiteralPath $root).Sddl -cne $beforeAcl -or (Get-FileHash -LiteralPath $different).Hash -cne $beforeHash) { throw 'Staging preflight changed incompatible existing state.' }
    } $root $sid
} finally {
    Remove-Module $module -Force
    $resolvedRoot = [IO.Path]::GetFullPath($root)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
'PASS: setup parsers, empty-credential gate, inherited endpoint rejection, task privilege guard, serialized fresh staging, byte hashes, idempotence, ACL preservation and sanitized failure diagnostics.'
