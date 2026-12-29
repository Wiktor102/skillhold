#!/usr/bin/env python3
"""Portable release-workflow preflight tests; no native build, signing or trust."""
import contextlib
import importlib.util
import io
import re
import shlex
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = (ROOT / '.github/workflows/prepare-release.yml').read_text()
SIGNING = (ROOT / 'scripts/prepare-release.ps1').read_text()
spec = importlib.util.spec_from_file_location('package_release', ROOT / 'scripts/package-release.py')
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class BuildReached(Exception):
    pass


class PrepareReleaseTests(unittest.TestCase):
    def arguments(self, root, production=False, sequence=1):
        # Read the actual invocation and both branch argument arrays, so dropping a
        # required option from the workflow breaks the executable preflight probe.
        line = next(line.strip() for line in SIGNING.splitlines() if line.strip().startswith('python scripts/package-release.py '))
        values = {'$publicPath': str(root / 'public.pem'), '$privatePath': str(root / 'private.pem'),
                  '$publisher': 'CN=Synthetic Production' if production else 'CN=Synthetic Development',
                  '$certificate.Thumbprint': 'A' * 40,
                  '$env:RUNNER_TEMP/skillhold-prepared': str(root / 'output')}
        arguments = [values.get(token, token) for token in shlex.split(line)[2:] if token != '@extra']
        arrays = re.findall(r"\$extra = @\(([^\n]*)\)", SIGNING)
        branch = next(value for value in arrays if ('--windows-release-origin' if production else '--development') in value)
        for token in branch.split(', '):
            token = token.strip("'")
            arguments.append({'$sequence': str(sequence)}.get(token, token))
        return arguments

    def preflight(self, root, arguments):
        (root / 'public.pem').write_text('-----BEGIN PUBLIC KEY-----\nsynthetic\n-----END PUBLIC KEY-----\n')
        with patch.object(sys, 'argv', ['package-release.py', *arguments]), \
                patch.object(package.host_platform, 'system', return_value='Windows'), \
                patch.object(package.subprocess, 'check_output', return_value='1.8.0.1\n'), \
                patch.object(package, 'run', side_effect=BuildReached), \
                patch.object(package, 'publish', side_effect=BuildReached), \
                contextlib.redirect_stderr(io.StringIO()):
            package.main()

    def test_workflow_fixture_and_production_reach_build_after_preflight(self):
        for production, sequence in ((False, 1), (False, 9999), (True, 1)):
            with self.subTest(production=production, sequence=sequence), tempfile.TemporaryDirectory() as temporary:
                root = Path(temporary)
                with self.assertRaises(BuildReached):
                    self.preflight(root, self.arguments(root, production, sequence))

    def test_installer_keeps_every_character_on_windows(self):
        source = (ROOT / 'install/install.sh').read_bytes()
        special = sorted({character for character in source.decode('utf-8') if not character.isascii()})
        self.assertTrue(special)
        built = package.installer_bytes('synthetic', '0.8.0-rc.1').decode('utf-8')
        self.assertEqual(sorted({character for character in built if not character.isascii()}), special)

    def test_required_signing_inputs_fail_before_build(self):
        for production in (False, True):
            for option in ('--windows-publisher', '--windows-certificate-thumbprint', '--private-key', '--public-key'):
                with self.subTest(production=production, option=option), tempfile.TemporaryDirectory() as temporary:
                    root = Path(temporary)
                    arguments = self.arguments(root, production)
                    index = arguments.index(option)
                    del arguments[index:index + 2]
                    with self.assertRaises(SystemExit) as raised:
                        self.preflight(root, arguments)
                    self.assertEqual(raised.exception.code, 2)

    def test_fixture_sequence_missing_or_out_of_range_fails_before_build(self):
        for sequence in (None, 0, 10000):
            with self.subTest(sequence=sequence), tempfile.TemporaryDirectory() as temporary:
                root = Path(temporary)
                arguments = self.arguments(root, sequence=sequence)
                if sequence is None:
                    index = arguments.index('--windows-development-sequence')
                    del arguments[index:index + 2]
                with self.assertRaises(SystemExit) as raised:
                    self.preflight(root, arguments)
                self.assertEqual(raised.exception.code, 2)

    def test_workflow_certificate_and_publication_boundaries(self):
        production, fixture = SIGNING.split("} else {", 1)
        self.assertIn('Import-PfxCertificate', production)
        self.assertNotIn('New-SelfSignedCertificate', production)
        for setting in ('WINDOWS_PFX_BASE64', 'WINDOWS_PFX_PASSWORD', 'WINDOWS_PUBLISHER'):
            self.assertIn('[string]::IsNullOrWhiteSpace($env:' + setting + ')', production)
        self.assertIn('$certificate.Subject -cne $env:WINDOWS_PUBLISHER', production)
        self.assertIn('CertStoreLocation Cert:\\CurrentUser\\My', production)
        self.assertIn('CertStoreLocation Cert:\\CurrentUser\\My', fixture)
        self.assertIn('WindowsBuiltInRole]::Administrator', fixture)
        self.assertIn('Export-Certificate -Cert $certificate', fixture)
        self.assertIn('CertStoreLocation Cert:\\LocalMachine\\TrustedPeople', fixture)
        self.assertIn("'Cert:\\LocalMachine\\TrustedPeople\\' + $temporaryTrust.Thumbprint", fixture)
        self.assertIn("'Cert:\\CurrentUser\\My\\' + $certificate.Thumbprint", fixture)
        self.assertNotIn('Export-PfxCertificate', SIGNING)
        self.assertNotIn('Cert:\\CurrentUser\\Root', SIGNING)
        self.assertNotIn('Cert:\\LocalMachine\\Root', SIGNING)
        self.assertIn('WINDOWS_CERT_SHA256', production)
        self.assertIn('HashData($certificate.RawData)', production)
        self.assertIn('scripts/verify-release.py', SIGNING)
        self.assertIn('Skillhold.cer', SIGNING)
        self.assertIn('contents: read', WORKFLOW)
        self.assertNotIn('contents: write', WORKFLOW)
        self.assertIn('path: ${{ runner.temp }}/skillhold-prepared', WORKFLOW)


class RunHelperTests(unittest.TestCase):
    def test_run_resolves_pathext_shim_before_launch(self):
        with patch.object(package.shutil, 'which', return_value='C:\\tools\\pnpm.CMD') as which, \
                patch.object(package.subprocess, 'run') as launched:
            package.run('pnpm', 'build:web')
        which.assert_called_once_with('pnpm')
        launched.assert_called_once_with(('C:\\tools\\pnpm.CMD', 'build:web'), cwd=package.ROOT, check=True)

    def test_run_falls_back_to_bare_name_when_unresolved(self):
        with patch.object(package.shutil, 'which', return_value=None), \
                patch.object(package.subprocess, 'run') as launched:
            package.run('dotnet', '--version')
        launched.assert_called_once_with(('dotnet', '--version'), cwd=package.ROOT, check=True)


if __name__ == '__main__':
    unittest.main()
