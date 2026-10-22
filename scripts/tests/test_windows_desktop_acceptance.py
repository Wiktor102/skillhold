"""Execute the acceptance script's checkpoint reader through its PowerShell AST.

Set POWERSHELL_EXE to a portable pwsh binary when it is not on PATH.
These checks do not execute Windows APIs or establish desktop acceptance.
"""

import copy
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[2] / "install/windows/msix/test-desktop.ps1"
PWSH = os.environ.get("POWERSHELL_EXE") or shutil.which("pwsh")
HARNESS = r"""
param($Source, $Report, [switch]$Roundtrip, [switch]$TimestampFallback, [switch]$LegacyJsonDates)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($Source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$timeFunction = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Convert-CheckpointTime' }, $true)
. ([scriptblock]::Create($timeFunction.Extent.Text))
if ($TimestampFallback) {
    $expectedUtc = [datetime]::SpecifyKind([datetime]::new(2026, 1, 2), [DateTimeKind]::Utc)
    $date = ('{"date":"2026-01-02T00:00:00.0000000Z"}' | ConvertFrom-Json).date
    foreach ($value in @($date, $expectedUtc, $expectedUtc.ToLocalTime(), [DateTimeOffset]::new(2026, 1, 2, 2, 0, 0, [TimeSpan]::FromHours(2)))) {
        $actual = Convert-CheckpointTime $value
        if ($actual.Offset -ne [TimeSpan]::Zero -or $actual.UtcDateTime.Kind -ne [DateTimeKind]::Utc -or $actual.UtcDateTime.Ticks -ne $expectedUtc.Ticks) { throw 'Wrong normalized time.' }
    }
    foreach ($invalid in @(1234, $true, $null, [datetime]::new(2026, 1, 2))) {
        $rejected = $false
        try { $null = Convert-CheckpointTime $invalid } catch { $rejected = $true }
        if (-not $rejected) { throw 'Invalid timestamp accepted.' }
    }
    exit 0
}
$function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Read-SignInCheckpoint' }, $true)
. ([scriptblock]::Create($function.Extent.Text))
if ($LegacyJsonDates) {
    # Omit DateKind support as on Windows PowerShell 5.1, while using the real
    # current cmdlet to exercise DateTime materialization in the actual reader.
    function ConvertFrom-Json {
        [CmdletBinding()]
        param([Parameter(ValueFromPipeline=$true)][string]$InputObject)
        process { Microsoft.PowerShell.Utility\ConvertFrom-Json -InputObject $InputObject }
    }
}
$Executable = 'synthetic-tray'
$ConfigRoot = 'synthetic-config'
$DataRoot = 'synthetic-data'
$userSid = 'synthetic-user'
$agentExecutable = 'synthetic-agent'
$sessionCheckNames = @('close-reopen', 'activation', 'quit-agent-survival', 'startup-before-signout')
try {
    if ($Roundtrip) {
        $options = @{}
        if ((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')) { $options.DateKind = 'String' }
        Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json @options | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Report
    }
    $saved = Read-SignInCheckpoint $Report ([datetime]'2026-01-03T00:00:00Z')
    $saved | ConvertTo-Json -Depth 5 -Compress
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 2
}
"""


@unittest.skipUnless(PWSH, "PowerShell unavailable; checkpoint execution unverified")
class DesktopCheckpointTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.harness = self.root / "validate.ps1"
        self.harness.write_text(HARNESS)
        self.report = self.root / "evidence.json"
        self.valid = {
            "version": 1,
            "phase": "awaiting-signin",
            "os": "synthetic-os",
            "executable": "synthetic-tray",
            "configRoot": "synthetic-config",
            "dataRoot": "synthetic-data",
            "userSid": "synthetic-user",
            "agentExecutable": "synthetic-agent",
            "agentPid": 1234,
            "agentStartedUtc": "2026-01-01T00:00:00.0000000+00:00",
            "checkpointUtc": "2026-01-02T00:00:00.0000000+00:00",
            "checks": [
                {"name": name, "evidence": "UNVERIFIED", "passed": False}
                for name in (
                    "close-reopen", "activation", "quit-agent-survival",
                    "startup-before-signout",
                )
            ],
        }

    def run_report(self, value, accepted=False, roundtrip=False, legacy_dates=False):
        raw = value if isinstance(value, str) else json.dumps(value)
        self.report.write_text(raw)
        before = self.report.read_bytes()
        result = subprocess.run(
            [PWSH, "-NoProfile", "-File", str(self.harness), str(SCRIPT), str(self.report)] + (["-Roundtrip"] if roundtrip else []) + (["-LegacyJsonDates"] if legacy_dates else []),
            capture_output=True, text=True, timeout=15,
        )
        if not roundtrip:
            self.assertEqual(self.report.read_bytes(), before, "Reader modified evidence")
        self.assertEqual(result.returncode, 0 if accepted else 2, result.stderr)
        if accepted:
            self.assertEqual(json.loads(result.stdout), value)

    def test_valid_checkpoint_preserves_observations(self):
        self.valid["checks"][0].update(evidence="synthetic screenshot reference", passed=True)
        self.run_report(self.valid, accepted=True)

    def test_default_json_datetime_fallback(self):
        result = subprocess.run(
            [PWSH, "-NoProfile", "-File", str(self.harness), str(SCRIPT),
             str(self.report), "-TimestampFallback"],
            capture_output=True, text=True, timeout=15,
        )
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_powershell_serialize_read_roundtrip(self):
        self.run_report(self.valid, accepted=True, roundtrip=True)

    def test_reader_without_datekind_normalizes_materialized_timestamps(self):
        self.run_report(self.valid, accepted=True, legacy_dates=True)

    def test_accepts_windows_path_case_differences(self):
        value = dict(self.valid)
        for field in ("executable", "configRoot", "dataRoot", "agentExecutable"):
            value[field] = value[field].upper()
        self.run_report(value, accepted=True)

    def test_rejects_pid_types_and_range(self):
        for pid in (True, 1234.5, "1234", None, 0, -1, 2147483648):
            with self.subTest(pid=pid):
                self.run_report(dict(self.valid, agentPid=pid))

    def test_rejects_each_binding_mismatch(self):
        for field in ("executable", "configRoot", "dataRoot", "userSid", "agentExecutable"):
            with self.subTest(field=field):
                value = copy.deepcopy(self.valid)
                value[field] = "other"
                self.run_report(value)

    def test_rejects_wrong_phase(self):
        for phase in ("session", "resuming-signin", "complete", "Awaiting-signin"):
            with self.subTest(phase=phase):
                self.run_report(dict(self.valid, phase=phase))

    def test_rejects_invalid_dates_and_old_current_agent(self):
        for field, date in (
            ("checkpointUtc", "bad"),
            ("checkpointUtc", "2099-01-01T00:00:00.0000000+00:00"),
            ("checkpointUtc", "2026-01-03T00:00:00.0000000+00:00"),
            ("agentStartedUtc", "2026-01-02T01:00:00.0000000+00:00"),
        ):
            with self.subTest(field=field, date=date):
                self.run_report(dict(self.valid, **{field: date}))

    def test_rejects_malformed_or_oversized_json(self):
        for raw in ("{", "null", "[]", " " * 32769):
            with self.subTest(raw=raw[:20]):
                self.run_report(raw)

    def test_rejects_invalid_shapes_and_observations(self):
        cases = []
        for field, value in (("version", 2), ("agentPid", "1234"), ("checks", []), ("extra", "unexpected")):
            cases.append(dict(self.valid, **{field: value}))
        missing = copy.deepcopy(self.valid)
        del missing["userSid"]
        cases.append(missing)
        for patch in ({"passed": True}, {"passed": "false"}, {"name": "wrong"},
                      {"evidence": "x" * 2001}, {"extra": "unexpected"}):
            value = copy.deepcopy(self.valid)
            value["checks"][0].update(patch)
            cases.append(value)
        for value in cases:
            with self.subTest(value=str(value)[:100]):
                self.run_report(value)


if __name__ == "__main__":
    unittest.main()
