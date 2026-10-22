"""Synthetic import archives exercise metadata and path validation without native claims."""
import importlib.util
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

spec = importlib.util.spec_from_file_location("import_windows", Path(__file__).parents[1] / "import-windows.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
package_spec = importlib.util.spec_from_file_location("windows_package", Path(__file__).parents[1] / "windows-package.py")
package_module = importlib.util.module_from_spec(package_spec)
package_spec.loader.exec_module(package_module)


class WindowsImportTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        self.archive = self.root / "synthetic.zip"
        self.version = "0.7.0-dev.0123456789ab.dirty"
        self.commit = "0" * 40
        self.fingerprint = "1" * 64

    def tearDown(self):
        self.temporary.cleanup()

    def bundle(self, metadata=None, extra=None, missing=None):
        fields = {"version": self.version, "sourceCommit": self.commit,
                  "inputFingerprint": self.fingerprint, "buildHost": "windows", "component": "client"}
        fields.update(metadata or {})
        files = {"bin/Skillhold.Tray.exe": b"synthetic bytes", "release-public-key.pem": b"synthetic public key",
                 "bin/updater/WindowsLifecycle.ps1": b"synthetic lifecycle", "bin/updater/UpdateLifecycle.ps1": b"synthetic lifecycle"}
        for directory, assembly in [("bin", "Skillhold.Agent"), ("bin/updater", "Skillhold.Updater"), ("bin/tray", "Skillhold.Tray")]:
            for name in [assembly + ".exe", assembly + ".dll", "hostfxr.dll", "hostpolicy.dll", "coreclr.dll",
                         "clrjit.dll", "System.Private.CoreLib.dll", "Synthetic.Dependency.dll", "Synthetic.Native.dll"]:
                files[f"{directory}/{name}"] = b"synthetic bytes"
            runtime = {"runtimeOptions": {"tfm": "net10.0", "includedFrameworks": [{"name": "Microsoft.NETCore.App", "version": "10.0.0"}]}}
            dependencies = {"runtimeTarget": {"name": ".NETCoreApp,Version=v10.0/win-x64"},
                            "targets": {".NETCoreApp,Version=v10.0/win-x64": {"Synthetic/1.0.0": {
                                "runtime": {"lib/net10.0/Synthetic.Dependency.dll": {}},
                                "native": {"runtimes/win-x64/native/Synthetic.Native.dll": {}}}}}}
            files[f"{directory}/{assembly}.runtimeconfig.json"] = json.dumps(runtime).encode()
            files[f"{directory}/{assembly}.deps.json"] = json.dumps(dependencies).encode()
        files["version.json"] = json.dumps(fields).encode()
        with zipfile.ZipFile(self.archive, "w") as archive:
            for name, content in files.items():
                if name != missing:
                    archive.writestr(name, content)
            if extra:
                archive.writestr(extra, b"synthetic extra")

    def inspect(self, key=None):
        module.inspect_archive(self.archive, self.version, self.commit, self.fingerprint, key)

    def native_bundle(self, missing=None, replacements=None, version="1.7.0.1"):
        self.archive = self.root / "synthetic.msix"
        self.bundle()
        with zipfile.ZipFile(self.archive) as archive:
            files = {(name[4:] if name.startswith("bin/") else name): archive.read(name)
                     for name in archive.namelist()}
        files["AppxManifest.xml"] = package_module.manifest(version, "CN=Skillhold Development", True).encode()
        # Synthetic marker deliberately does not assert Windows signature validity.
        files["AppxSignature.p7x"] = b"synthetic signature presence only"
        files["native-package.json"] = json.dumps({"schemaVersion": 1, "packageName": "Skillhold.Development",
                                                   "publisher": "CN=Skillhold Development", "development": True}).encode()
        files["updater/MsixDeployment.ps1"] = b"synthetic fixed deployment helper"
        for name in package_module.WINUI_FILES:
            files['tray/' + name] = b'synthetic native runtime'
            if name.endswith('.pri'):
                files[name] = files['tray/' + name]
        files['tray/Skillhold.Tray.pri'] = b'synthetic embedded XBF index, not a native PRI claim'
        files['Skillhold.Tray.pri'] = files['tray/Skillhold.Tray.pri']
        files.update(replacements or {})
        with zipfile.ZipFile(self.archive, "w") as archive:
            for name, content in files.items():
                if name != missing:
                    archive.writestr(name, content)

    def test_native_import_with_matching_key_preserves_every_signed_byte(self):
        self.native_bundle(replacements={"release-public-key.pem": b"synthetic\r\npublic key\r\n"})
        key = self.root / "public.pem"
        key.write_bytes(b"synthetic\npublic key\n")
        before = self.archive.read_bytes()
        self.inspect(key)
        self.assertEqual(self.archive.read_bytes(), before)
        self.inspect()
        self.assertEqual(self.archive.read_bytes(), before)

    def test_native_import_accepts_embedded_xbf_but_rejects_divergent_root_resources(self):
        self.native_bundle()
        self.inspect()  # No loose XBF is required for an embedded index.
        self.native_bundle(replacements={'Skillhold.Tray.pri': b'different index'})
        with self.assertRaisesRegex(ValueError, 'root apphost PRI'):
            self.inspect()
        self.native_bundle(replacements={'tray/PairingWindow.xbf': b'synthetic compiled XAML'})
        with self.assertRaisesRegex(ValueError, 'root apphost XBF'):
            self.inspect()

    def test_native_import_accepts_sdk_native_filename_casing(self):
        self.native_bundle(replacements={'tray/Microsoft.ui.xaml.dll': b'synthetic native'}, missing='tray/Microsoft.UI.Xaml.dll')
        self.inspect()

    def test_native_import_cannot_repin_release_key(self):
        self.native_bundle()
        key = self.root / "public.pem"
        key.write_bytes(b"different key")
        before = self.archive.read_bytes()
        with self.assertRaisesRegex(ValueError, "cannot be repinned.*same release trust"):
            self.inspect(key)
        self.assertEqual(self.archive.read_bytes(), before)

    def test_native_import_requires_signature_and_complete_self_contained_payload(self):
        for path in ["AppxSignature.p7x", "AppxManifest.xml", "native-package.json", "Skillhold.Agent.exe",
                     "Skillhold.Agent.dll", "coreclr.dll", "tray/hostfxr.dll", "Skillhold.Tray.exe",
                     "updater/MsixDeployment.ps1", "updater/Skillhold.Updater.runtimeconfig.json",
                     "updater/Synthetic.Dependency.dll", "version.json", "release-public-key.pem",
                     "tray/Microsoft.UI.Xaml.dll", "tray/Microsoft.UI.Xaml.Controls.pri",
                     "tray/Microsoft.UI.Xaml.Controls.dll", "tray/Microsoft.UI.Xaml.Internal.dll",
                     "tray/Microsoft.ui.xaml.resources.common.dll", "tray/Microsoft.WindowsAppRuntime.dll",
                     "tray/Microsoft.Windows.ApplicationModel.Resources.dll", "tray/Skillhold.Tray.pri", "Skillhold.Tray.pri"]:
            with self.subTest(path=path):
                self.native_bundle(missing=path)
                with self.assertRaisesRegex(ValueError, "incomplete"):
                    self.inspect()

    def test_native_import_rejects_identity_version_startup_and_virtualization_changes(self):
        good = package_module.manifest("1.7.0.1", "CN=Skillhold Development", True)
        for old, new in [("Skillhold.Development", "Skillhold"), ("CN=Skillhold Development", "CN=Skillhold"),
                         ('ProcessorArchitecture="x64"', 'ProcessorArchitecture="arm64"'),
                         ('Version="1.7.0.1"', 'Version="0.7.0.1"'),
                         ('Version="1.7.0.1"', 'Version="1.7.0.10000"'),
                         ('Version="1.7.0.1"', 'Version="1.7.0.0"'),
                         ('Version="1.7.0.1"', 'Version="1.7.0.65536"'),
                         ('TaskId="SkillholdStartup"', 'TaskId="OtherTask"'),
                         ('Enabled="false"', 'Enabled="true"'),
                         ('MinVersion="10.0.19041.0"', 'MinVersion="10.0.22000.0"'),
                         ('Arguments="----AppNotificationActivated:"', 'Arguments="other"'),
                         ('>disabled<', '>enabled<'), ('Name="runFullTrust"', 'Name="other"'),
                         ('Name="unvirtualizedResources"', 'Name="other"')]:
            with self.subTest(change=old):
                self.native_bundle(replacements={"AppxManifest.xml": good.replace(old, new).encode()})
                with self.assertRaisesRegex(ValueError, "identity|version|startup|virtualization"):
                    self.inspect()

    def test_native_import_rejects_source_or_runtime_mismatch(self):
        for path, content in [
                ("version.json", json.dumps({"version": self.version, "sourceCommit": "2" * 40}).encode()),
                ("Skillhold.Agent.runtimeconfig.json", b'{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App"}}}'),
                ("tray/Skillhold.Tray.deps.json", b'{"runtimeTarget":{"name":"net10/linux-x64"}}'),
                ("native-package.json", b'{"schemaVersion":1,"packageName":"Skillhold","development":true}')]:
            with self.subTest(path=path):
                self.native_bundle(replacements={path: content})
                with self.assertRaisesRegex(ValueError, "identity|self-contained|win-x64"):
                    self.inspect()

    def test_matching_identity_repins_only_public_key(self):
        self.bundle()
        key = self.root / "public.pem"
        key.write_text("synthetic new public key")
        self.inspect(key)
        with zipfile.ZipFile(self.archive) as archive:
            self.assertEqual(archive.read("release-public-key.pem"), key.read_bytes())
            self.assertEqual(archive.read("bin/Skillhold.Tray.exe"), b"synthetic bytes")

    def test_nonportable_windows_names_and_collisions_are_rejected(self):
        for name in ['bin/skillhold.agent.DLL', 'bin/CON.txt', 'bin/trailing. ', 'bin/unsafe?.dll']:
            with self.subTest(name=name):
                self.bundle(extra=name)
                with self.assertRaisesRegex(ValueError, 'duplicate|non-portable'):
                    self.inspect()

    def test_archive_metadata_cannot_be_spoofed_by_catalog_identity(self):
        for field, value in [("sourceCommit", "2" * 40), ("inputFingerprint", "3" * 64),
                             ("version", "0.7.0"), ("buildHost", "linux")]:
            with self.subTest(field=field):
                self.bundle({field: value})
                with self.assertRaisesRegex(ValueError, "identity"):
                    self.inspect()

    def test_missing_native_component_is_rejected(self):
        self.bundle(missing="bin/tray/Skillhold.Tray.dll")
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.inspect()

    def test_missing_launch_runtime_and_lifecycle_files_are_rejected(self):
        paths = ["bin/Skillhold.Agent.dll", "bin/Skillhold.Agent.deps.json", "bin/Skillhold.Agent.runtimeconfig.json",
                 "bin/coreclr.dll", "bin/updater/Skillhold.Updater.dll", "bin/updater/hostpolicy.dll",
                 "bin/tray/Skillhold.Tray.runtimeconfig.json", "bin/tray/System.Private.CoreLib.dll",
                 "bin/updater/WindowsLifecycle.ps1", "bin/updater/UpdateLifecycle.ps1", "release-public-key.pem"]
        for path in paths:
            with self.subTest(path=path):
                self.bundle(missing=path)
                with self.assertRaisesRegex(ValueError, "incomplete"):
                    self.inspect()

    def test_missing_declared_managed_and_native_dependencies_are_rejected(self):
        for path in ["bin/Synthetic.Dependency.dll", "bin/updater/Synthetic.Native.dll", "bin/tray/Synthetic.Dependency.dll"]:
            with self.subTest(path=path):
                self.bundle(missing=path)
                with self.assertRaisesRegex(ValueError, "dependency payload"):
                    self.inspect()

    def test_unsafe_archive_paths_are_rejected(self):
        for path in ["../escaped", "/absolute", "bin/../escaped", "bin/drive:stream"]:
            with self.subTest(path=path):
                self.bundle(extra=path)
                with self.assertRaisesRegex(ValueError, "unsafe|absolute"):
                    self.inspect()

    def test_raw_archive_names_are_rejected_before_rewriting(self):
        for path in ["bin\\escaped", "bin/escaped\0hidden"]:
            with self.subTest(path=path):
                # zipfile sanitizes names when writing on some platforms. Patch
                # both equal-length filename headers to retain the unsafe bytes.
                placeholder = "x" * len(path)
                self.bundle(extra=placeholder)
                raw = self.archive.read_bytes()
                self.assertEqual(raw.count(placeholder.encode()), 2)
                raw = raw.replace(placeholder.encode(), path.encode())
                self.archive.write_bytes(raw)
                with zipfile.ZipFile(self.archive) as archive:
                    self.assertEqual(archive.infolist()[-1].orig_filename, path)
                key = self.root / "public.pem"
                key.write_text("synthetic replacement key")
                with self.assertRaisesRegex(ValueError, "unsafe|non-portable"):
                    self.inspect(key)
                self.assertEqual(self.archive.read_bytes(), raw)

    def test_archive_payload_tampering_fails_crc(self):
        self.bundle()
        raw = bytearray(self.archive.read_bytes())
        offset = raw.index(b"synthetic bytes")
        raw[offset] ^= 1
        self.archive.write_bytes(raw)
        key = self.root / "public.pem"
        key.write_text("synthetic public key")
        with self.assertRaises(zipfile.BadZipFile):
            self.inspect(key)


if __name__ == "__main__":
    unittest.main()
