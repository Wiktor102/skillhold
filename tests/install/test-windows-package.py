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
release_spec = importlib.util.spec_from_file_location('package_release', ROOT / 'scripts/package-release.py')
release = importlib.util.module_from_spec(release_spec)
release_spec.loader.exec_module(release)

ACTIVATION_MANIFEST = b'''<assembly xmlns="urn:schemas-microsoft-com:asm.v1" xmlns:v3="urn:schemas-microsoft-com:asm.v3" xmlns:w="urn:schemas-microsoft-com:winrt.v1" manifestVersion="1.0">
<assemblyIdentity name="Synthetic.Tray" version="1.0.0.0"/>
<v3:file name="Microsoft.UI.Xaml.dll"><w:activatableClass name="Microsoft.UI.Xaml.Application" threadingModel="both"/></v3:file>
<v3:file name="CoreMessagingXP.dll"><w:activatableClass name="Microsoft.UI.Dispatching.DispatcherQueue" threadingModel="both"/><w:activatableClass name="Microsoft.UI.Dispatching.DispatcherQueueController" threadingModel="both"/></v3:file>
<v3:file name="Other.dll"><v3:comClass clsid="synthetic-clsid"/></v3:file>
<v3:trustInfo><v3:security><v3:requestedPrivileges><v3:requestedExecutionLevel level="asInvoker" uiAccess="false"/></v3:requestedPrivileges></v3:security></v3:trustInfo>
<compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/></application></compatibility>
</assembly>'''


class WindowsPackageTests(unittest.TestCase):
    def test_sdk_tool_prefers_latest_numeric_installed_x64_tool_over_path(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            kits = root / 'Windows Kits/10/bin'
            for version in ('10.0.9.0', '10.0.10.0', 'not-a-version'):
                tool = kits / version / 'x64/signtool.exe'
                tool.parent.mkdir(parents=True)
                tool.write_bytes(b'synthetic SDK tool')
            # A newer directory masquerading as an executable is not a tool.
            (kits / '10.0.11.0/x64/signtool.exe').mkdir(parents=True)
            x86 = kits / '10.0.12.0/x86/signtool.exe'
            x86.parent.mkdir(parents=True)
            x86.write_bytes(b'synthetic x86 tool')
            unrelated = root / 'squirrel/signtool.exe'
            unrelated.parent.mkdir()
            unrelated.write_bytes(b'synthetic legacy signer')
            with patch.dict(package.os.environ, {'ProgramFiles(x86)': str(root)}), \
                    patch.object(package.shutil, 'which', return_value=str(unrelated)) as which:
                self.assertEqual(package.sdk_tool('signtool.exe'), str(kits / '10.0.10.0/x64/signtool.exe'))
                which.assert_not_called()

    def test_sdk_tool_falls_back_to_existing_path_tool_when_sdk_missing(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            tool = root / 'custom-sdk/makeappx.exe'
            tool.parent.mkdir()
            tool.write_bytes(b'synthetic custom SDK tool')
            with patch.dict(package.os.environ, {'ProgramFiles(x86)': str(root)}), \
                    patch.object(package.shutil, 'which', return_value=str(tool)):
                self.assertEqual(package.sdk_tool('makeappx.exe'), str(tool))
                tool.unlink()
                with self.assertRaisesRegex(ValueError, 'Windows SDK makeappx.exe is required'):
                    package.sdk_tool('makeappx.exe')
            with patch.dict(package.os.environ, {'ProgramFiles(x86)': str(root)}), \
                    patch.object(package.shutil, 'which', return_value=None):
                with self.assertRaisesRegex(ValueError, 'Windows SDK makeappx.exe is required'):
                    package.sdk_tool('makeappx.exe')

    def activation_payload(self, root):
        (root / 'tray').mkdir()
        for name in ('Microsoft.UI.Xaml.dll', 'CoreMessagingXP.dll', 'Other.dll', 'Skillhold.Tray.exe'):
            (root / 'tray' / name).write_bytes(b'synthetic nested payload')

    def test_root_activation_relocates_all_files_and_preserves_other_manifest_content(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            self.activation_payload(root)
            actual = release.root_tray_manifest(ACTIVATION_MANIFEST, root)
            tree = ET.fromstring(actual)
            files = [node for node in tree if node.tag.endswith('file')]
            self.assertEqual([node.get('name') for node in files],
                             ['tray\\Microsoft.UI.Xaml.dll', 'tray\\CoreMessagingXP.dll', 'tray\\Other.dll'])
            for node in files:
                node.set('name', node.get('name').removeprefix('tray\\'))
            self.assertEqual(release.manifest_structure(ET.tostring(tree)),
                             release.manifest_structure(ACTIVATION_MANIFEST))
            self.assertFalse((root / 'Microsoft.UI.Xaml.dll').exists())

    def test_root_activation_refuses_missing_wrong_duplicate_and_unsafe_bindings(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            self.activation_payload(root)
            for old, new in [(b'Microsoft.UI.Xaml.Application', b'Synthetic.Other'),
                             (b'Other.dll', b'../Other.dll'),
                             (b'Other.dll', b'Microsoft.UI.Xaml.dll'),
                             (b'Other.dll', b'Missing.dll'),
                             (b'CoreMessagingXP.dll', b'tray/CoreMessagingXP.dll')]:
                with self.subTest(new=new), self.assertRaises(ValueError):
                    release.root_tray_manifest(ACTIVATION_MANIFEST.replace(old, new), root)

    def test_mt_patch_verifies_embedded_result_and_does_not_touch_nested_executable(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            self.activation_payload(root)
            nested = (root / 'tray/Skillhold.Tray.exe').read_bytes()
            commands = []
            embedded = None
            def execute(*command):
                nonlocal embedded
                commands.append(command)
                output = next((arg[5:] for arg in command if arg.startswith('-out:')), None)
                if output:
                    Path(output).write_bytes(embedded or ACTIVATION_MANIFEST)
                if any(arg.startswith('-outputresource:') for arg in command):
                    embedded = Path(command[command.index('-manifest') + 1]).read_bytes()
            with patch.object(release, 'run', side_effect=execute):
                # SDK discovery is independent of the synthetic mt.exe interaction.
                mt = root / 'mt.exe'
                mt.write_bytes(b'synthetic manifest tool')
                with patch.dict(package.os.environ, {'ProgramFiles(x86)': str(root)}), \
                        patch('shutil.which', return_value=str(mt)):
                    release.patch_tray_activation_manifest(root)
                    self.assertEqual((root / 'tray/Skillhold.Tray.exe').read_bytes(), nested)
                    self.assertEqual(len(commands), 4)
                    self.assertEqual(commands[0][2], f'-inputresource:{root / "Skillhold.Tray.exe"};#1')
                    self.assertEqual(commands[2][-1], f'-outputresource:{root / "Skillhold.Tray.exe"};#1')
                    with self.assertRaisesRegex(ValueError, 'verification failed'):
                        # Simulate an SDK write that silently leaves an incorrect resource.
                        def corrupt(*command):
                            nonlocal embedded
                            execute(*command)
                            if any(arg.startswith('-outputresource:') for arg in command):
                                embedded = b'<assembly/>'
                        embedded = None
                        with patch.object(release, 'run', side_effect=corrupt):
                            release.patch_tray_activation_manifest(root)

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

    def test_pri_dump_accepts_embedded_xbf_and_rejects_source_only_or_missing_window(self):
        with tempfile.TemporaryDirectory() as temporary:
            dump = Path(temporary) / 'dump.xml'
            dump.write_text('<ResourceMap><NamedResource name="App.xbf"/><NamedResource uri="ms-resource://Synthetic/Files/PairingWindow.xbf"><Candidate type="EmbeddedData"/></NamedResource></ResourceMap>')
            package.validate_pri_dump(dump, ['App.xbf', 'PairingWindow.xbf'])
            dump.write_text('<ResourceMap xmlns="urn:synthetic-pri"><NamedResource name="App.xbf"/><NamedResource uri="ms-resource://Synthetic/Files/PairingWindow.xbf"/></ResourceMap>')
            package.validate_pri_dump(dump, ['App.xbf', 'PairingWindow.xbf'])
            with self.assertRaisesRegex(ValueError, 'missing.*StatusWindow'):
                package.validate_pri_dump(dump, ['StatusWindow.xbf'])
            dump.write_text('<ResourceMap><NamedResource name="App.xaml"/></ResourceMap>')
            with self.assertRaisesRegex(ValueError, 'missing'):
                package.validate_pri_dump(dump, ['App.xbf'])

    def test_native_pri_verifier_reads_namespaced_makepri_output(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = root / 'apps/tray-windows'
            source.mkdir(parents=True)
            (source / 'App.xaml').write_text('synthetic source')
            (source / 'PairingWindow.xaml').write_text('synthetic source')
            tray = root / 'publish'
            tray.mkdir()
            for name in package.WINUI_FILES:
                (tray / name).write_bytes(b'synthetic native')
            (tray / 'Skillhold.Tray.pri').write_bytes(b'synthetic PRI')
            def dump(command, **kwargs):
                self.assertEqual(command[:2], ['makepri.exe', 'dump'])
                output = Path(command[command.index('/of') + 1])
                output.write_text('<ResourceMap xmlns="urn:synthetic"><NamedResource name="App.xbf"/><NamedResource uri="ms-resource://Synthetic/Files/PairingWindow.xbf"/></ResourceMap>')
            with patch.object(package, '__file__', str(root / 'scripts/windows-package.py')), patch.object(package, 'sdk_tool', return_value='makepri.exe'), patch.object(package.subprocess, 'run', side_effect=dump):
                package.validate_compiled_resources(tray)

    def test_resource_staging_keeps_runtime_isolated_and_refuses_collisions(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            tray = root / 'tray'
            tray.mkdir()
            for name in package.WINUI_FILES:
                (tray / name).write_bytes(b'synthetic native')
            (tray / 'Skillhold.Tray.pri').write_bytes(b'synthetic compiled index')
            (tray / 'PairingWindow.xbf').write_bytes(b'synthetic XBF')
            package.stage_winui_resources(tray, root)
            self.assertEqual((root / 'Skillhold.Tray.pri').read_bytes(), (tray / 'Skillhold.Tray.pri').read_bytes())
            self.assertTrue((root / 'Microsoft.Windows.AppLifecycle.winmd').is_file())
            self.assertFalse((root / 'Microsoft.UI.Xaml.dll').exists())
            (root / 'PairingWindow.xbf').write_bytes(b'collision')
            with self.assertRaisesRegex(ValueError, 'collides'):
                package.stage_winui_resources(tray, root)
            (tray / 'Microsoft.UI.Xaml.dll').unlink()
            with self.assertRaisesRegex(ValueError, 'incomplete'):
                package.validate_winui_files(tray)

    def test_package_includes_license_and_sign_failure_removes_it(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            payload = root / 'payload'
            (payload / 'bin').mkdir(parents=True)
            for name in ('Skillhold.Agent.exe', 'Skillhold.Tray.exe'):
                (payload / 'bin' / name).write_bytes(b'MZsynthetic')
            for name in ('version.json', 'release-public-key.pem', 'LICENSE.txt'):
                (payload / name).write_text('synthetic')
            output = root / 'synthetic.msix'
            calls = []
            def execute(command, **kwargs):
                calls.append(command)
                if command[1] == 'pack':
                    self.assertTrue((Path(command[command.index('/d') + 1]) / 'LICENSE.txt').is_file())
                    output.write_bytes(b'unsigned synthetic')
                else:
                    raise RuntimeError('synthetic signing failure')
            with patch.object(package, 'validate_compiled_resources'), patch.object(package, 'stage_winui_resources'), patch.object(package, 'render_assets'), patch.object(package, 'numeric_version', return_value='1.8.0.65535'), patch.object(package, 'native_windows', return_value=True), patch.object(package, 'sdk_tool', side_effect=lambda name: name), patch.object(package.subprocess, 'run', side_effect=execute):
                with self.assertRaises(RuntimeError):
                    package.build(payload, output, '0.8.0', 'CN=Synthetic', 'A' * 40)
            self.assertFalse(output.exists())
            self.assertEqual(calls[1][1:4], ['sign', '/fd', 'SHA256'])


if __name__ == '__main__':
    unittest.main()
