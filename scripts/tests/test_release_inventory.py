"""Small synthetic archives exercise release validation without producing installable packages."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('verify_release', SCRIPTS / 'verify-release.py')
verify = importlib.util.module_from_spec(spec)
with patch.object(sys, 'path', [str(SCRIPTS), *sys.path]):
    spec.loader.exec_module(verify)

VERSION = '0.8.0-rc.3'
COMMIT = 'a' * 40
KEY = 'synthetic public key'
PUBLISHER = 'CN=Synthetic'
ORIGIN = 'https://github.com/Wiktor102/skillhold/releases/download'


class InventoryTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        package = verify.module('package-release')
        self.output = self.root / 'output'
        self.output.mkdir()
        (self.output / 'release-public-key.pem').write_text(KEY)
        (self.output / 'release.sig').write_text('synthetic')
        (self.output / 'Skillhold.cer').write_bytes(b'certificate')
        package.write_installer(self.output, KEY, VERSION)
        artifacts = []
        for component, platform in [('client', 'linux'), ('server', 'linux'), ('client', 'windows')]:
            suffix = 'msix' if platform == 'windows' else 'tar.gz'
            path = self.output / f'skillhold-{component}-{VERSION}-{platform}-x64.{suffix}'
            metadata = json.dumps(dict(version=VERSION, sourceCommit=COMMIT, protocol=1,
                                       component=component, clientStateSchema=1, rollbackReadableSchema=1))
            if platform == 'windows':
                with zipfile.ZipFile(path, 'w') as archive:
                    archive.writestr('version.json', metadata)
                    archive.writestr('release-public-key.pem', KEY)
                    archive.writestr('AppxManifest.xml', '<Package><Identity Name="Skillhold" Version="1.8.0.10003" Publisher="CN=Synthetic" ProcessorArchitecture="x64"/></Package>')
                    archive.writestr('native-package.json', json.dumps(dict(schemaVersion=1, packageName='Skillhold',
                        publisher=PUBLISHER, releaseOrigin=ORIGIN, development=False)))
                    for name in ('AppxSignature.p7x', 'Skillhold.Agent.exe', 'Skillhold.Tray.exe',
                                 'tray/Skillhold.Tray.dll', 'tray/Microsoft.ui.xaml.dll', 'updater/Skillhold.Updater.exe'):
                        archive.writestr(name, 'fixture')
            else:
                folder = self.root / component
                (folder / 'bin').mkdir(parents=True)
                (folder / 'version.json').write_text(metadata)
                (folder / 'release-public-key.pem').write_text(KEY)
                for name in (['Skillhold.Agent', 'updater/Skillhold.Updater'] if component == 'client'
                             else ['Skillhold.Server', 'wwwroot/index.html']):
                    (folder / 'bin' / name).parent.mkdir(exist_ok=True)
                    (folder / 'bin' / name).write_bytes(b'fixture')
                package.archive_tree(folder, path)
            artifacts.append(dict(component=component, platform=platform, architecture='x64', fileName=path.name,
                                  sha256=hashlib.sha256(path.read_bytes()).hexdigest(), sizeBytes=path.stat().st_size))
        self.manifest = dict(version=VERSION, trust='production', protocol=dict(minimum=1, maximum=1), artifacts=artifacts)
        self.dashboard = self.root / 'windowsCertificate.json'
        self.dashboard.write_text(json.dumps(dict(sha256=hashlib.sha256(b'certificate').hexdigest())))
        self.env = dict(VERIFY_KEY=KEY, WINDOWS_PUBLISHER=PUBLISHER, WINDOWS_CERT_SHA256=hashlib.sha256(b'certificate').hexdigest())

    def check(self):
        (self.output / 'release.json').write_text(json.dumps(self.manifest))
        # The release tool's RSA and numeric mapping are covered by the .NET tests.
        with patch.dict(os.environ, self.env), patch.object(verify, 'source', return_value=(VERSION, COMMIT)), \
                patch.object(verify, 'DASHBOARD_CERTIFICATE', self.dashboard), \
                patch.object(verify.subprocess, 'run'), patch.object(verify.subprocess, 'check_output', return_value='1.8.0.10003'):
            verify.verify(self.output)

    def test_exact_inventory_includes_an_lf_only_pinned_bootstrap(self):
        self.check()
        script = (self.output / 'install.sh').read_bytes()
        self.assertNotIn(b'\r', script)
        self.assertIn(f"PACKAGED_VERSION='{VERSION}'".encode(), script)
        self.assertIn(f"DEFAULT_RELEASE_ORIGIN='{ORIGIN}'".encode(), script)

    def test_refuses_changed_archive_bytes(self):
        (self.output / self.manifest['artifacts'][0]['fileName']).write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError, 'match signed manifest'):
            self.check()

    def test_refuses_a_windows_package_without_the_interface_library(self):
        artifact = self.manifest['artifacts'][-1]
        path = self.output / artifact['fileName']
        with zipfile.ZipFile(path) as archive:
            entries = {name: archive.read(name) for name in archive.namelist() if 'xaml' not in name}
        with zipfile.ZipFile(path, 'w') as archive:
            for name, data in entries.items():
                archive.writestr(name, data)
        artifact.update(sha256=hashlib.sha256(path.read_bytes()).hexdigest(), sizeBytes=path.stat().st_size)
        with self.assertRaisesRegex(ValueError, 'Missing Windows payload'):
            self.check()

    def test_refuses_a_missing_signed_platform(self):
        self.manifest['artifacts'].pop()
        with self.assertRaisesRegex(ValueError, 'incomplete'):
            self.check()

    def test_refuses_a_substituted_installer_or_certificate(self):
        for name in ('install.sh', 'Skillhold.cer', 'release-public-key.pem'):
            path = self.output / name
            before = path.read_bytes()
            path.write_bytes(b'changed')
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.check()
            path.write_bytes(before)

    def test_refuses_a_dashboard_that_shows_another_certificate_fingerprint(self):
        self.dashboard.write_text(json.dumps(dict(sha256='0' * 64)))
        with self.assertRaisesRegex(ValueError, 'dashboard shows a different'):
            self.check()

    def test_refuses_unexpected_material(self):
        (self.output / 'unexpected.pfx').write_bytes(b'fixture')
        with self.assertRaisesRegex(ValueError, 'inventory'):
            self.check()
