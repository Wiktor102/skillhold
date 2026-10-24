# Compile the actual two C# helpers only. Never invoke UI, desktop or capture APIs.
$ErrorActionPreference = 'Stop'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'guest/native-smoke.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Native smoke script parse failed.' }
$sources = @($ast.FindAll({
    param($node)
    $node -is [Management.Automation.Language.StringConstantExpressionAst] -and
    $node.StringConstantType -eq [Management.Automation.Language.StringConstantType]::SingleQuotedHereString -and
    $node.Value -match 'public static class (GuestDesktop|SyntheticWindow)'
}, $true))
if ($sources.Count -ne 2) { throw 'Expected two native helper sources.' }
foreach ($source in $sources) { Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition $source.Value }
foreach ($method in @('GetOwnedTextHandle', 'IsOwnedStaticControl', 'VerifiedClassName')) {
    if ($null -eq [SyntheticWindow].GetMethod($method)) { throw 'Owned static control helper did not compile.' }
}
# Inspect emitted metadata without running the script or invoking any native helper.
$observedAssignments = @($ast.FindAll({
    param($node)
    $node -is [Management.Automation.Language.AssignmentStatementAst] -and
    $node.Left.Extent.Text -ceq '$labelCheck.observed'
}, $true))
if ($observedAssignments.Count -ne 1) { throw 'Expected one successful label observation assignment.' }
$metadata = $observedAssignments[0].Right.Extent.Text
foreach ($field in @('name = $observedName', 'controlType = $observedType.ProgrammaticName', 'controlClass = $observedClass', 'nativeControlHandle = [int]$observedHandle', 'ownerVerified = [bool]$ownerVerified')) {
    if (-not $metadata.Contains($field)) { throw 'Missing observed control identity metadata.' }
}
$windowSource = @($sources | Where-Object { $_.Value -match 'public static class SyntheticWindow' })[0].Value
foreach ($proof in @('!IsOwned(parent)', '!IsOwned(child)', 'child == parent', 'GetAncestor(child, 2) != parent', 'GetClassNameW(child, className, className.Capacity)', 'String.Equals(className.ToString(), "Static", StringComparison.Ordinal)')) {
    if (-not $windowSource.Contains($proof)) { throw 'Missing owned static control identity proof.' }
}
if ($windowSource -match 'GetWindowText|WM_GETTEXT|SendMessage') { throw 'Native text reading is forbidden.' }
'PASS: actual desktop/window C# helpers compile on inbox .NET Framework; identity proof and observed metadata source checks pass. No UI or desktop API invoked.'
