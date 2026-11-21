"""Safe process-inventory diagnostics checks; no product launch or desktop use."""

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
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $Root 'install/windows/msix/test-help.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$helper = $ast.Find({ param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-NoTrayOwner'
}, $true)
. ([scriptblock]::Create($helper.Extent.Text))
$Executable = 'C:\synthetic-private\Skillhold.Tray.exe'
$owner = [pscustomobject]@{
    Id = 123; SessionId = 7; HasExited = ($Scenario -eq 'exited')
    Path = $Executable; Disposed = $false
}
$owner | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
$exitedOwner = [pscustomobject]@{ HasExited = $true; Disposed = $false }
$exitedOwner | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
if ($Scenario -eq 'different-executable') { $owner.Path = 'C:\other-private\Skillhold.Tray.exe' }
if ($Scenario -eq 'unreadable') {
    $owner.PSObject.Properties.Remove('Path')
    $owner | Add-Member ScriptProperty Path { throw 'synthetic-secret-exception' }
}
if ($Scenario -eq 'unreadable-exit') {
    $owner.PSObject.Properties.Remove('HasExited')
    $owner | Add-Member ScriptProperty HasExited { throw 'synthetic-secret-exception' }
}
function Get-Process {
    param($Name, $ErrorAction)
    if ($Name -ne 'Skillhold.Tray') { throw 'Wrong inventory.' }
    if ($Scenario -eq 'mixed') { $exitedOwner }
    if ($Scenario -ne 'empty') { return $owner }
}
$message = $null
try { Assert-NoTrayOwner } catch { $message = $_.Exception.Message }
if ($Scenario -in @('empty', 'exited')) {
    if ($null -ne $message) { throw 'Empty inventory failed.' }
    if ($Scenario -eq 'exited' -and -not $owner.Disposed) { throw 'Exited inventory handle was retained.' }
    exit 0
}
if ($null -eq $message -or -not $message.StartsWith('Help left a tray owner running.')) { throw 'Residual process was accepted.' }
if (-not $owner.Disposed) { throw 'Inventory handle was retained.' }
if ($Scenario -eq 'mixed' -and -not $exitedOwner.Disposed) { throw 'Exited inventory handle was retained.' }
if ($message.Contains('private') -or $message.Contains('synthetic-secret')) { throw 'Private diagnostics escaped.' }
$expectedMatch = 'True'
if ($Scenario -eq 'different-executable') { $expectedMatch = 'False' }
if ($Scenario -eq 'unreadable') { $expectedMatch = 'unavailable' }
$expectedExit = [string]($Scenario -eq 'exited')
if ($Scenario -eq 'unreadable-exit') { $expectedExit = 'unavailable' }
if ($message -ne "Help left a tray owner running. pid=123,session=7,exited=$expectedExit,executable-match=$expectedMatch") { throw 'Unexpected diagnostic fields.' }
"""


@unittest.skipUnless(POWERSHELL and os.name == "nt", "Windows PowerShell unavailable")
class HelpInventoryTests(unittest.TestCase):
    def test_inventory_rejection_and_redacted_diagnostics(self):
        for scenario in ("empty", "running", "exited", "mixed", "different-executable", "unreadable", "unreadable-exit"):
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as temp:
                script = Path(temp) / "check.ps1"
                script.write_text(HARNESS, encoding="utf-8")
                result = subprocess.run(
                    [POWERSHELL, "-NoLogo", "-NoProfile", "-File", str(script), str(ROOT), scenario],
                    capture_output=True, text=True, timeout=30,
                )
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
