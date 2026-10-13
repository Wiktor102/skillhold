#!/usr/bin/env python3
"""Check package isolation and portable executable metadata with synthetic files."""
import importlib.util
import subprocess
import sys
from pathlib import Path
import tarfile
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("package_release", Path(__file__).resolve().parents[2] / "scripts/package-release.py")
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class PackageTests(unittest.TestCase):
    def test_windows_installer_renders_from_current_checkout_without_native_build(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            key = root / "public.pem"
            key.write_text("-----BEGIN PUBLIC KEY-----\nsynthetic public key\n-----END PUBLIC KEY-----\n")
            output = root / "installers"
            subprocess.check_call([sys.executable, str(package.ROOT / "scripts/package-release.py"),
                                   "--installers-only", "--platform", "windows", "--output", str(output),
                                   "--public-key", str(key)])
            script = (output / "install.ps1").read_text()
            self.assertIn(key.read_text().strip(), script)
            self.assertIn("function Get-SkillholdCurrentUserSid", script)
            self.assertNotIn("__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__", script)
            self.assertNotIn(". (Join-Path $PSScriptRoot 'windows\\WindowsLifecycle.ps1')", script)
            self.assertEqual([path.name for path in output.iterdir()], ["install.ps1"])

    def test_packages_reject_symlinks_to_files_outside_release(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            folder = root / "package"
            folder.mkdir()
            outside = root / "unmanaged"
            outside.write_bytes(b"synthetic unmanaged data")
            (folder / "escape").symlink_to(outside)
            for platform in ("linux", "windows"):
                with self.assertRaisesRegex(ValueError, "symlinks"):
                    package.archive_tree(folder, root / (platform + ".archive"), platform)

    def test_linux_entry_points_are_executable_without_host_permission_bits(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            folder = root / "server"
            (folder / "bin").mkdir(parents=True)
            binary = folder / "bin/Skillhold.Server"
            binary.write_bytes(b"synthetic server")
            binary.chmod(0o600)
            output = root / "server.tar.gz"
            package.archive_tree(folder, output, "linux")
            with tarfile.open(output) as archive:
                self.assertEqual(archive.getmember("bin/Skillhold.Server").mode, 0o755)


if __name__ == "__main__":
    unittest.main()
