#!/usr/bin/env python3
"""Check package isolation and portable executable metadata with synthetic files."""
import importlib.util
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("package_release", Path(__file__).resolve().parents[2] / "scripts/package-release.py")
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class PackageTests(unittest.TestCase):
    def test_linux_installer_embeds_the_release_key(self):
        with tempfile.TemporaryDirectory() as temporary:
            key = "-----BEGIN PUBLIC KEY-----\nsynthetic public key\n-----END PUBLIC KEY-----"
            package.write_installer(Path(temporary), key + "\n")
            script = (Path(temporary) / "install.sh").read_text()
            self.assertIn(key, script)
            self.assertNotIn("__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__", script)

    def test_packaged_installer_downloads_its_own_version_from_github(self):
        key = "-----BEGIN PUBLIC KEY-----\nsynthetic\n-----END PUBLIC KEY-----"
        with tempfile.TemporaryDirectory() as temporary:
            package.write_installer(Path(temporary), key, "0.8.0-rc.3")
            source = (Path(temporary) / "install.sh").read_text()
        settings = [re.search(r"^" + name + "=.*$", source, re.M)[0]
                    for name in ("GITHUB_ORIGIN", "DEFAULT_RELEASE_ORIGIN", "PACKAGED_VERSION")]
        validate_origin = re.search(r"^validate_origin\(\) \{\n.*?^\}", source, re.M | re.S)[0]
        script = "\n".join(["set -eu", *settings, validate_origin, """
die() { echo "$*" >&2; exit 1; }
ORIGIN=$DEFAULT_RELEASE_ORIGIN RELEASE_VERSION= CA_FILE= DEVELOPMENT=0
validate_origin
echo "$ORIGIN $RELEASE_VERSION"
"""])
        result = subprocess.run(["sh"], input=script, text=True, capture_output=True, check=True)
        self.assertEqual(result.stdout, "https://github.com/Wiktor102/skillhold/releases/download 0.8.0-rc.3\n")

    def test_packages_reject_symlinks_to_files_outside_release(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            folder = root / "package"
            folder.mkdir()
            outside = root / "unmanaged"
            outside.write_bytes(b"synthetic unmanaged data")
            (folder / "escape").symlink_to(outside)
            with self.assertRaisesRegex(ValueError, "symlinks"):
                package.archive_tree(folder, root / "client.tar.gz")

    def test_linux_entry_points_are_executable_without_host_permission_bits(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            folder = root / "server"
            (folder / "bin").mkdir(parents=True)
            binary = folder / "bin/Skillhold.Server"
            binary.write_bytes(b"synthetic server")
            binary.chmod(0o600)
            output = root / "server.tar.gz"
            package.archive_tree(folder, output)
            with tarfile.open(output) as archive:
                self.assertEqual(archive.getmember("bin/Skillhold.Server").mode, 0o755)


if __name__ == "__main__":
    unittest.main()
