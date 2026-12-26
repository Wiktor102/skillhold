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

    def test_packaged_installer_accepts_its_release_only_from_github_hosts(self):
        key = "-----BEGIN PUBLIC KEY-----\nsynthetic\n-----END PUBLIC KEY-----"
        with tempfile.TemporaryDirectory() as temporary:
            package.write_installer(Path(temporary), key, "0.8.0-rc.3")
            source = (Path(temporary) / "install.sh").read_text()
        settings = [re.search(r"^" + name + "=.*$", source, re.M)[0]
                    for name in ("GITHUB_ORIGIN", "DEFAULT_RELEASE_ORIGIN", "PACKAGED_VERSION")]
        functions = [re.search(r"^" + name + r"\(\) \{\n.*?^\}", source, re.M | re.S)[0]
                     for name in ("validate_origin", "fetch_https")]
        # A stand-in curl reports where the download came from.
        script = "\n".join(["set -eu", *settings, *functions, """
die() { echo "$*" >&2; exit 1; }
warn() { echo "$*" >&2; }
curl() { printf '200 %s' "$SERVED_FROM"; }
ORIGIN=$DEFAULT_RELEASE_ORIGIN RELEASE_VERSION= CA_FILE= DEVELOPMENT=0
validate_origin
[ "$RELEASE_VERSION" = 0.8.0-rc.3 ]
fetch_https "$ORIGIN/v$RELEASE_VERSION/release.json" /dev/null 1024
"""])
        for address, accepted in (("https://release-assets.githubusercontent.com/a?signature=synthetic:value", True),
                                  ("https://renamed-assets.githubusercontent.com/a", True),
                                  ("https://attackergithubusercontent.com/a", False),
                                  ("https://attacker.example.invalid/.githubusercontent.com/a", False),
                                  ("https://attacker.example.invalid?.githubusercontent.com/a", False)):
            with self.subTest(address):
                result = subprocess.run(["sh"], input=script, text=True, capture_output=True,
                                        env={"PATH": "/usr/bin:/bin", "SERVED_FROM": address})
                self.assertEqual(result.returncode == 0, accepted, result.stderr)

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
