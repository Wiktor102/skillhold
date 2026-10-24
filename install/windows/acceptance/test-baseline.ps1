# Execute the actual baseline child wrapper against a synthetic failing script.
$ErrorActionPreference = 'Stop'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'host.psm1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Host module parse failed.' }
$function = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-SkillholdBaseline' }, $true)
$command = $function.Find({ param($n) $n -is [Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Invoke-GuestExchange' }, $true)
$expression = $command.CommandElements | Where-Object { $_ -is [Management.Automation.Language.ScriptBlockExpressionAst] } | Select-Object -First 1
$root = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-baseline-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$stub = Join-Path $root 'synthetic.ps1'
try {
    [IO.File]::WriteAllText($stub, "param([switch]`$DedicatedGuest,`$Phase)`nthrow 'synthetic-payload-must-not-appear'")
    $text = $expression.ScriptBlock.Extent.Text
    $text = $text.Substring(1, $text.Length - 2).Replace('C:\SkillholdAcceptance\guest\baseline.ps1', $stub.Replace("'", "''"))
    $json = & ([scriptblock]::Create($text)) 'clean-windows'
    $result = $json | ConvertFrom-Json
    if ($result.status -cne 'UNVERIFIED' -or $result.baselineReady -ne $false -or $result.failureLine -ne 2 -or
        ($json -join '') -like '*synthetic-payload-must-not-appear*') { throw 'Safe baseline failure evidence was not returned.' }
    'PASS: actual baseline child wrapper returns category/line without raw failure payload.'
} finally {
    Remove-Item -LiteralPath $stub -Force
    Remove-Item -LiteralPath $root
}
