#!/usr/bin/env python3
"""Check a complete set of release files against the public keys configured outside it."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as ET
import zipfile

from release import ROOT, source

DASHBOARD_CERTIFICATE = ROOT / "apps/web/src/components/windowsCertificate.json"


def module(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / (name + ".py"))
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify_payload(path, version, commit, component, key, publisher, numeric, origin):
    def metadata(read):
        data = json.loads(read("version.json"))
        require((data["version"], data["sourceCommit"], data["protocol"], data["component"]) ==
                (version, commit, 1, component), f"Inconsistent build metadata in {path.name}")
        if component == "client":
            require(read("release-public-key.pem").decode().replace("\r\n", "\n").strip() == key,
                    "Unexpected companion verification key")
            require(data["clientStateSchema"] == data["rollbackReadableSchema"] == 1, "Unsupported client schema")

    if path.suffix == ".msix":
        with zipfile.ZipFile(path) as archive:
            metadata(archive.read)
            identity = ET.fromstring(archive.read("AppxManifest.xml")).find("{*}Identity")
            require(identity is not None and identity.get("Version") == numeric and identity.get("Name") == "Skillhold"
                    and identity.get("Publisher") == publisher and identity.get("ProcessorArchitecture") == "x64",
                    "Incorrect MSIX version or identity")
            native = json.loads(archive.read("native-package.json"))
            require(native == {"schemaVersion": 1, "packageName": "Skillhold", "publisher": publisher,
                               "releaseOrigin": origin,
                               "development": False}, "Unexpected MSIX trust settings")
            # Windows ignores case, and the Windows App SDK ships Microsoft.ui.xaml.dll in lower case.
            sizes = {entry.filename.lower(): entry.file_size for entry in archive.infolist()}
            for name in ("AppxSignature.p7x", "Skillhold.Agent.exe", "Skillhold.Tray.exe",
                         "tray/Skillhold.Tray.dll", "tray/Microsoft.UI.Xaml.dll", "updater/Skillhold.Updater.exe"):
                require(sizes.get(name.lower(), 0) > 0, f"Missing Windows payload: {name}")
    else:
        with tarfile.open(path, "r:gz") as archive:
            metadata(lambda name: archive.extractfile(name).read())
            expected = (["bin/Skillhold.Agent", "bin/updater/Skillhold.Updater"] if component == "client"
                        else ["bin/Skillhold.Server", "bin/wwwroot/index.html"])
            for name in expected:
                entry = archive.getmember(name)
                require(entry.isfile() and entry.size > 0 and (name.endswith(".html") or entry.mode & 0o111),
                        f"Invalid Linux payload: {name}")


def verify(directory):
    version, commit = source()
    package = module("package-release")
    key = os.environ["VERIFY_KEY"].replace("\r\n", "\n").strip()
    publisher = os.environ["WINDOWS_PUBLISHER"]
    require(publisher.startswith("CN=") and "development" not in publisher.lower(), "Invalid Windows publisher")
    expected = {f"skillhold-{component}-{version}-linux-x64.tar.gz": (component, "linux")
                for component in ("client", "server")}
    expected[f"skillhold-client-{version}-windows-x64.msix"] = ("client", "windows")
    names = set(expected) | {"release.json", "release.sig", "install.sh", "release-public-key.pem", "Skillhold.cer"}
    require({item.name for item in directory.iterdir()} == names and
            all(item.is_file() and not item.is_symlink() for item in directory.iterdir()), "Unexpected release inventory")
    public = directory / "release-public-key.pem"
    require(public.read_text().strip() == key, "Manifest key differs from the protected public key")
    certificate = hashlib.sha256((directory / "Skillhold.cer").read_bytes()).hexdigest()
    require(certificate == os.environ["WINDOWS_CERT_SHA256"].lower(), "Unexpected Windows signing certificate")
    require(certificate == json.loads(DASHBOARD_CERTIFICATE.read_text())["sha256"],
            f"The dashboard shows a different certificate fingerprint. Update {DASHBOARD_CERTIFICATE.name}")
    require((directory / "install.sh").read_bytes() == package.installer_bytes(key, version),
            "Linux installer differs from the tagged source or verification key")
    manifest = directory / "release.json"
    subprocess.run(["dotnet", "run", "--project", str(ROOT / "apps/release-tool"), "-c", "Release", "--",
                    "verify", str(manifest), str(directory / "release.sig"), str(public)], check=True)
    release = json.loads(manifest.read_bytes())
    require(release["version"] == version and release["protocol"] == {"minimum": 1, "maximum": 1}
            and release["trust"] == "production", "Unexpected release identity")
    numeric = module("windows-package").numeric_version(version)
    for artifact in release["artifacts"]:
        name = artifact["fileName"]
        require(expected.pop(name, None) == (artifact["component"], artifact["platform"]) and
                artifact["architecture"] == "x64", "Unexpected artifact identity")
        path = directory / name
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        require(path.stat().st_size == artifact["sizeBytes"] and digest == artifact["sha256"],
                f"Artifact does not match signed manifest: {name}")
        verify_payload(path, version, commit, artifact["component"], key, publisher, numeric, package.GITHUB_ORIGIN)
    require(not expected, "Signed release is incomplete")
    print(f"Verified {len(names)} assets for v{version} at {commit}.")


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve())
