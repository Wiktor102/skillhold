"""Safe PS5.1 checks of extracted harness code; no product or desktop acceptance."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
POWERSHELL = os.environ.get("POWERSHELL_EXE") or shutil.which("powershell.exe")
HARNESS = r"""
param($Root, $Scenario)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$asts = @{}
foreach ($name in @('test-help.ps1', 'test-native.ps1', 'test-activation.ps1')) {
    $tokens = $null
    $errors = $null
    $asts[$name] = [System.Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $Root "install/windows/msix/$name"), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors | Out-String) }
}
if ($Scenario -eq 'context-short-path') {
    Add-Type @'
using System.Runtime.InteropServices;
using System.Text;
public class ShortPathFixture {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    public static extern uint GetShortPathName(string path, StringBuilder buffer, uint length);
}
'@
    $longRoot = Join-Path $PSScriptRoot 'synthetic-long-activation-directory'
    New-Item -ItemType Directory -Path $longRoot | Out-Null
    $longRoot = (Get-Item -LiteralPath $longRoot).FullName
    $buffer = New-Object Text.StringBuilder 1024
    if ([ShortPathFixture]::GetShortPathName($longRoot, $buffer, 1024) -eq 0) { throw 'Short-path fixture failed.' }
    $root = $buffer.ToString()
    if ($root -eq $longRoot) { throw 'This regression requires an actual short-path alias.' }
    $source = $asts['test-activation.ps1'].Extent.Text
    $start = $source.IndexOf('$config = Join-Path $root')
    $end = $source.IndexOf('function Get-TestTray', $start)
    . ([scriptblock]::Create($source.Substring($start, $end - $start)))
    $defaultState = Join-Path $PSScriptRoot 'synthetic-state'
    $records = Join-Path $defaultState 'tray/activations'
    New-Item -ItemType Directory -Path $records -Force | Out-Null
    @{ ConfigRoot = (Join-Path $longRoot 'config'); DataRoot = (Join-Path $longRoot 'data') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $records 'synthetic.json')
    $helper = $asts['test-activation.ps1'].Find({ param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Assert-TestContext'
    }, $true)
    . ([scriptblock]::Create($helper.Extent.Text))
    Assert-TestContext
    @{ ConfigRoot = (Join-Path $longRoot 'other'); DataRoot = $data } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $records 'synthetic.json')
    $rejected = $false
    try { Assert-TestContext } catch { $rejected = $true }
    if (-not $rejected) { throw 'A genuinely different root was accepted.' }
    exit 0
}
if ($Scenario -eq 'compression') {
    $load = $asts['test-native.ps1'].Find({ param($node)
        $node -is [System.Management.Automation.Language.CommandAst] -and
        $node.GetCommandName() -eq 'Add-Type'
    }, $true)
    . ([scriptblock]::Create($load.Extent.Text))
    $archivePath = Join-Path $PSScriptRoot 'synthetic.zip'
    $archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Update)
    try { $null = $archive.CreateEntry('version.json') } finally { $archive.Dispose() }
    exit 0
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = [pscustomobject]@{ MainWindowHandle = [IntPtr]123; Closed = $false; ExitCode = 0 }
$process | Add-Member ScriptMethod Refresh {}
$process | Add-Member ScriptMethod CloseMainWindow {
    $this.Closed = $true
    return ($Scenario -ne 'close-refused')
}
$process | Add-Member ScriptMethod WaitForExit { param($timeout)
    if ($timeout -ne 10000) { throw 'Unbounded exit wait.' }
    return ($Scenario -ne 'timeout')
}
$dialog = [pscustomobject]@{ Current = [pscustomobject]@{ Name = 'Skillhold help'; NativeWindowHandle = 123 } }
$dialog | Add-Member ScriptMethod FindAll { param($scope, $condition)
    if ($condition -ne [System.Windows.Automation.Condition]::TrueCondition) { throw 'Control-type filter excludes Pane body.' }
    $body = 'The tray runs independently of background sync.'
    if ($Scenario -eq 'missing-body') { $body = 'Wrong content' }
    # Synthetic provider exposes the body as Pane, as observed on the native host.
    return [pscustomobject]@{ Current = [pscustomobject]@{ Name = $body; ControlType = [System.Windows.Automation.ControlType]::Pane } }
}
switch ($Scenario) {
    'wrong-title' { $dialog.Current.Name = 'Startup error' }
    'wrong-handle' { $process.MainWindowHandle = [IntPtr]456 }
    'zero-handle' { $dialog.Current.NativeWindowHandle = 0; $process.MainWindowHandle = [IntPtr]::Zero }
    'failure-exit' { $process.ExitCode = 1 }
}
$source = $asts['test-help.ps1'].Extent.Text
$start = $source.IndexOf('        if ($null -eq $dialog -or')
$end = $source.IndexOf('        Assert-NoStartup', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Help verification block missing.' }
$rejected = $false
try { . ([scriptblock]::Create($source.Substring($start, $end - $start))) }
catch { $rejected = $true }
if ($Scenario -eq 'pane-body') {
    if ($rejected -or -not $process.Closed) { throw 'Valid Pane body was rejected.' }
} else {
    if (-not $rejected) { throw "Invalid case accepted: $Scenario" }
    if ($Scenario -in @('wrong-title', 'missing-body', 'wrong-handle', 'zero-handle') -and $process.Closed) { throw 'Unverified window was closed.' }
}
"""


@unittest.skipUnless(POWERSHELL and os.name == "nt", "Windows PowerShell unavailable")
class NativeHarnessTests(unittest.TestCase):
    def run_case(self, scenario):
        with tempfile.TemporaryDirectory(prefix="skillhold-harness-") as temp:
            script = Path(temp) / "check.ps1"
            script.write_text(HARNESS, encoding="utf-8")
            result = subprocess.run(
                [POWERSHELL, "-NoLogo", "-NoProfile", "-File", str(script), str(ROOT), scenario],
                capture_output=True, text=True, timeout=30,
            )
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_compression_update_in_fresh_process(self):
        self.run_case("compression")

    def test_activation_context_with_real_short_path(self):
        self.run_case("context-short-path")

    def test_help_verification_and_bounded_exit(self):
        for scenario in (
            "pane-body", "wrong-title", "missing-body", "wrong-handle",
            "zero-handle", "close-refused", "timeout", "failure-exit",
        ):
            with self.subTest(scenario=scenario):
                self.run_case(scenario)


if __name__ == "__main__":
    unittest.main()
