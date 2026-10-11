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
        for path in ["../escaped", "/absolute", "bin/../escaped", "bin\\escaped", "bin/drive:stream"]:
            with self.subTest(path=path):
                self.bundle(extra=path)
                with self.assertRaisesRegex(ValueError, "unsafe|absolute"):
                    self.inspect()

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
