#!/usr/bin/env python3
"""Portable policy tests. These do not establish native Windows acceptance."""
import importlib.util
import re
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('windows_package', ROOT / 'scripts/windows-package.py')
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class WindowsPackageTests(unittest.TestCase):
    def test_native_workflow_trusts_only_public_certificate_in_machine_trusted_people(self):
        workflow = (ROOT / '.github/workflows/windows-native.yml').read_text()
        stores = re.findall(r'-CertStoreLocation (Cert:\\[^\s]+)', workflow)
        self.assertEqual(stores, [r'Cert:\CurrentUser\My', r'Cert:\LocalMachine\TrustedPeople'])
        self.assertRegex(workflow, r'Export-Certificate -Cert \$certificate -FilePath \$cer')
        self.assertRegex(workflow, r'Import-Certificate -FilePath \$cer -CertStoreLocation Cert:\\LocalMachine\\TrustedPeople -ErrorAction Stop')
        self.assertNotIn('Export-PfxCertificate', workflow)
        self.assertNotRegex(workflow, r'Cert:\\(?:CurrentUser|LocalMachine)\\Root')
        elevated = workflow.index('IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)')
        self.assertLess(elevated, workflow.index('New-SelfSignedCertificate'))
        self.assertIn("throw 'An elevated disposable Windows runner is required", workflow)
        cleanup = workflow[workflow.index('if ($certificate) {'):]
        self.assertIn("('Cert:\\LocalMachine\\TrustedPeople\\' + $certificate.Thumbprint)", cleanup)
        self.assertIn("('Cert:\\CurrentUser\\My\\' + $certificate.Thumbprint) -DeleteKey", cleanup)
        self.assertNotIn(r'Cert:\CurrentUser\TrustedPeople', workflow)

    def test_version_upgrade_order_and_identity_bounds(self):
        versions = [package.numeric_version('0.8.0-dev.abcdefabcdef', True, 1),
                    package.numeric_version('0.8.0-dev.abcdefabcdef.dirty', True, 9999),
                    package.numeric_version('0.8.0-rc.1'), package.numeric_version('0.8.0-rc.49999'),
                    package.numeric_version('0.8.0'), package.numeric_version('0.8.1', True, 1)]
        numeric = [tuple(map(int, version.split('.'))) for version in versions]
        self.assertEqual(sorted(numeric), numeric)
        self.assertEqual(len(set(numeric)), len(numeric))
        for version in ('65535.0.0', '0.65536.0', '0.0.65536', '0.8.0-rc.0', '0.8.0-rc.50000', '0.8.0-dev.abcdefabcdef'):
            with self.assertRaises(ValueError):
                package.numeric_version(version)
        for sequence in (None, 0, 10000):
            with self.assertRaises(ValueError):
                package.numeric_version('0.8.0', True, sequence)

    def test_manifest_has_single_native_route_and_unvirtualized_files(self):
        production = ET.fromstring(package.manifest('1.8.0.65535', 'CN=Synthetic & Test', False))
        development = ET.fromstring(package.manifest('1.8.0.1', 'CN=Synthetic Development', True))
        with self.assertRaisesRegex(ValueError, 'separate publisher'):
            package.manifest('1.8.0.1', 'CN=Synthetic Production', True)
        with self.assertRaisesRegex(ValueError, 'production forbids'):
            package.manifest('1.8.0.65535', 'CN=Synthetic Development', False)
        ns = {'f': 'http://schemas.microsoft.com/appx/manifest/foundation/windows10',
              'd': 'http://schemas.microsoft.com/appx/manifest/desktop/windows10'}
        self.assertNotEqual(production.find('f:Identity', ns).attrib['Name'], development.find('f:Identity', ns).attrib['Name'])
        apps = production.findall('f:Applications/f:Application', ns)
        self.assertEqual(len(apps), 1)
        self.assertEqual(apps[0].attrib['Executable'], 'Skillhold.Tray.exe')
        startup = production.find('.//d:StartupTask', ns)
        self.assertEqual(startup.attrib['TaskId'], 'SkillholdStartup')
        text = ET.tostring(production).decode()
        self.assertIn('unvirtualizedResources', text)
        self.assertIn('FileSystemWriteVirtualization', text)
        self.assertIn('10.0.19041.0', text)

    def test_unsigned_certificate_missing_and_duplicate_output_refused(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            output = root / 'synthetic.msix'
            with self.assertRaisesRegex(ValueError, 'thumbprint'):
                package.build(root, output, '0.8.0', 'CN=Synthetic', None)
            output.write_bytes(b'existing signed bytes')
            with patch.object(package, 'native_windows', return_value=True):
                with self.assertRaisesRegex(ValueError, 'overwrite'):
                    package.build(root, output, '0.8.0', 'CN=Synthetic', 'A' * 40)
            self.assertEqual(output.read_bytes(), b'existing signed bytes')

    def test_sign_failure_removes_unsigned_artifact(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            payload = root / 'payload'
            (payload / 'bin').mkdir(parents=True)
            for name in ('Skillhold.Agent.exe', 'Skillhold.Tray.exe'):
                (payload / 'bin' / name).write_bytes(b'MZsynthetic')
            for name in ('version.json', 'release-public-key.pem'):
                (payload / name).write_text('synthetic')
            output = root / 'synthetic.msix'
            calls = []
            def execute(command, **kwargs):
                calls.append(command)
                if command[1] == 'pack':
                    output.write_bytes(b'unsigned synthetic')
                else:
                    raise RuntimeError('synthetic signing failure')
            with patch.object(package, 'render_assets'), patch.object(package, 'numeric_version', return_value='1.8.0.65535'), patch.object(package, 'native_windows', return_value=True), patch.object(package, 'sdk_tool', side_effect=lambda name: name), patch.object(package.subprocess, 'run', side_effect=execute):
                with self.assertRaises(RuntimeError):
                    package.build(payload, output, '0.8.0', 'CN=Synthetic', 'A' * 40)
            self.assertFalse(output.exists())
            self.assertEqual(calls[1][1:4], ['sign', '/fd', 'SHA256'])


if __name__ == '__main__':
    unittest.main()
