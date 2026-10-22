#!/usr/bin/env python3
"""Inspect trusted development payloads; never rewrite signed native MSIX bytes.

The caller verifies the release signature and artifact hash first. Presence of
AppxSignature.p7x is structural evidence, not native Windows signature validation.
"""
import argparse
import json
import stat
import re
import unicodedata
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path


RUNTIME_FILES = ["hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll", "System.Private.CoreLib.dll"]
COMPONENTS = [("bin", "Skillhold.Agent"), ("bin/updater", "Skillhold.Updater"), ("bin/tray", "Skillhold.Tray")]


def read_json(source, name):
    if source.getinfo(name).file_size > 8 * 1024 * 1024:
        raise ValueError("Windows component metadata is too large")
    return json.loads(source.read(name))


def validate_components(source, names, native=False):
    components = [("", "Skillhold.Agent"), ("updater", "Skillhold.Updater"),
                  ("tray", "Skillhold.Tray")] if native else COMPONENTS
    path = lambda directory, name: f"{directory}/{name}" if directory else name
    required = (["Skillhold.Tray.exe", "updater/MsixDeployment.ps1", "native-package.json",
                 "AppxManifest.xml", "AppxSignature.p7x"] if native else
                ["bin/Skillhold.Tray.exe", "bin/updater/WindowsLifecycle.ps1", "bin/updater/UpdateLifecycle.ps1"])
    required.extend(["version.json", "release-public-key.pem"])
    for directory, assembly in components:
        required.extend(path(directory, f"{assembly}{extension}") for extension in
                        [".exe", ".dll", ".deps.json", ".runtimeconfig.json"])
        required.extend(path(directory, name) for name in RUNTIME_FILES)
    if any(name not in names or source.getinfo(name).file_size == 0 for name in required):
        raise ValueError("Windows native companion bundle is incomplete")
    if native:
        # Structural import checks complement Windows MakePri/process acceptance.
        # XBF can be embedded in PRI; loose *.xbf files are not mandatory.
        windows_names = {name.casefold(): name for name in names}
        for name in ('Microsoft.UI.Xaml.dll', 'Microsoft.UI.Xaml.Controls.dll',
                     'Microsoft.UI.Xaml.Internal.dll', 'Microsoft.UI.Xaml.Controls.pri',
                     'Microsoft.ui.xaml.resources.common.dll', 'Microsoft.ui.xaml.resources.19h1.dll',
                     'Microsoft.WindowsAppRuntime.dll', 'Microsoft.Windows.ApplicationModel.Resources.dll'):
            # The pinned SDK ships Microsoft.ui.xaml.dll with lowercase ui/xaml.
            asset = windows_names.get(('tray/' + name).casefold())
            if asset is None or not source.getinfo(asset).file_size:
                raise ValueError('Windows WinUI native runtime payload is incomplete')
        indexes = [name for name in names if name.startswith('tray/')
                   and '/' not in name[5:] and name.lower().endswith('.pri')
                   and source.getinfo(name).file_size]
        if not any(name.casefold() in ('tray/resources.pri', 'tray/skillhold.tray.pri') for name in indexes):
            raise ValueError('Windows WinUI compiled PRI payload is incomplete')
        for index in indexes:
            root_index = index[5:]
            if root_index not in names or source.read(root_index) != source.read(index):
                raise ValueError('Windows root apphost PRI payload is incomplete or differs from tray')
        for asset in names:
            if asset.startswith('tray/') and asset.lower().endswith('.xbf'):
                if asset[5:] not in names or source.read(asset[5:]) != source.read(asset):
                    raise ValueError('Windows root apphost XBF payload is incomplete')
    for directory, assembly in components:
        runtime = read_json(source, path(directory, f"{assembly}.runtimeconfig.json"))
        options = runtime.get("runtimeOptions", {})
        if options.get("framework") or options.get("frameworks") or not options.get("includedFrameworks"):
            raise ValueError("Windows component must include a self-contained runtime")
        dependencies = read_json(source, path(directory, f"{assembly}.deps.json"))
        target_name = dependencies.get("runtimeTarget", {}).get("name")
        if native and (not isinstance(target_name, str) or not target_name.endswith("/win-x64")):
            raise ValueError("Windows native component must target win-x64")
        target = dependencies.get("targets", {}).get(target_name)
        if not target:
            raise ValueError("Windows component dependency target is missing")
        for library in target.values():
            assets = list(library.get("runtime", {})) + list(library.get("native", {}))
            assets.extend(name for name, metadata in library.get("runtimeTargets", {}).items()
                          if metadata.get("rid") == "win-x64" and metadata.get("assetType") in ["runtime", "native"])
            for asset in assets:
                if asset.endswith("/_._") or asset == "_._":
                    continue
                # Publish flattens runtime assets; some native dependencies retain their subdirectory.
                candidates = [path(directory, asset), path(directory, asset.rsplit('/', 1)[-1])]
                if not any(name in names and source.getinfo(name).file_size > 0 for name in candidates):
                    raise ValueError("Windows component dependency payload is incomplete")


def validate_native(source, version):
    if source.getinfo("AppxManifest.xml").file_size > 65536:
        raise ValueError("Windows native manifest is too large")
    raw = source.read("AppxManifest.xml")
    if b"<!DOCTYPE" in raw.upper() or b"<!ENTITY" in raw.upper():
        raise ValueError("Windows native manifest cannot declare entities")
    root = ET.fromstring(raw)
    ns = {"f": "http://schemas.microsoft.com/appx/manifest/foundation/windows10",
          "d": "http://schemas.microsoft.com/appx/manifest/desktop/windows10",
          "d6": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6",
          "r": "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities",
          "com": "http://schemas.microsoft.com/appx/manifest/com/windows10"}
    if root.tag != "{" + ns["f"] + "}Package":
        raise ValueError("Windows native package manifest root is invalid")
    identity = root.find("f:Identity", ns)
    product = re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-dev\.[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?", version)
    if identity is None or product is None:
        raise ValueError("Windows native development identity or product version is invalid")
    numeric = identity.get("Version", "")
    parts = numeric.split(".")
    if (not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+", numeric)
            or any(int(part) > 65535 for part in parts)
            or tuple(map(int, parts[:3])) != (int(product[1]) + 1, int(product[2]), int(product[3]))
            or not 1 <= int(parts[3]) <= 9999):
        raise ValueError("Windows native version must match product major+1/minor/patch and development sequence 1..9999")
    if (identity.get("Name") != "Skillhold.Development" or identity.get("ProcessorArchitecture") != "x64"
            or not identity.get("Publisher", "").startswith("CN=")
            or "development" not in identity.get("Publisher", "").lower()):
        raise ValueError("Windows native development identity, publisher or architecture is invalid")
    package = read_json(source, "native-package.json")
    if (package.get("schemaVersion") != 1 or package.get("development") is not True
            or package.get("packageName") != identity.get("Name") or package.get("publisher") != identity.get("Publisher")):
        raise ValueError("Windows native package identity metadata does not match manifest")
    capabilities = {element.get("Name") for element in root.findall("f:Capabilities/r:Capability", ns)}
    virtualization = root.find("f:Properties/d6:FileSystemWriteVirtualization", ns)
    application = root.find("f:Applications/f:Application", ns)
    if (not {"runFullTrust", "unvirtualizedResources"}.issubset(capabilities)
            or virtualization is None or virtualization.text != "disabled"
            or application is None or application.get("Executable") != "Skillhold.Tray.exe"
            or application.get("EntryPoint") != "Windows.FullTrustApplication"):
        raise ValueError("Windows native full-trust application or filesystem virtualization policy is invalid")
    family = root.find('f:Dependencies/f:TargetDeviceFamily', ns)
    toast = application.find("f:Extensions/d:Extension[@Category='windows.toastNotificationActivation']/d:ToastNotificationActivation", ns)
    server = application.find("f:Extensions/com:Extension/com:ComServer/com:ExeServer", ns)
    clsid = '8e6154a1-9b42-4cf4-9c26-91f72d711c48'
    com_class = server.find('com:Class', ns) if server is not None else None
    if (family is None or family.get('Name') != 'Windows.Desktop' or family.get('MinVersion') != '10.0.19041.0'
            or toast is None or toast.get('ToastActivatorCLSID') != clsid
            or server is None or server.get('Executable') != 'Skillhold.Tray.exe'
            or server.get('Arguments') != '----AppNotificationActivated:'
            or com_class is None or com_class.get('Id') != clsid):
        raise ValueError('Windows native minimum platform or toast activation identity is invalid')
    startup = application.find("f:Extensions/d:Extension[@Category='windows.startupTask']", ns)
    task = startup.find("d:StartupTask", ns) if startup is not None else None
    if (startup is None or startup.get("Executable") != "Skillhold.Tray.exe"
            or startup.get("EntryPoint") != "Windows.FullTrustApplication"
            or task is None or task.get("TaskId") != "SkillholdStartup" or task.get("Enabled") != "false"):
        raise ValueError("Windows native startup task is invalid")


def inspect_archive(archive, version, source_commit, input_fingerprint, public_key=None):
    with zipfile.ZipFile(archive) as source:
        entries = source.infolist()
        if len(entries) > 10000 or sum(entry.file_size for entry in entries) > 1024 * 1024 * 1024:
            raise ValueError("Windows archive exceeds development import limits")
        names = [entry.filename for entry in entries]
        if len(set(names)) != len(names):
            raise ValueError("Windows archive contains duplicate paths")
        normalized = set()
        for entry in entries:
            # ZipInfo.filename can normalize backslashes on Windows and truncate
            # at NUL. Validate the original header name before using that view.
            original_name = entry.orig_filename
            portable = unicodedata.normalize("NFC", original_name.rstrip("/")).casefold()
            if portable in normalized:
                raise ValueError("Windows archive contains duplicate paths after case or Unicode normalization")
            normalized.add(portable)
            parts = original_name.rstrip("/").split("/")
            if any(not part or part in (".", "..") or "\\" in part or ":" in part for part in parts):
                raise ValueError("Windows archive contains an unsafe path")
            if any(part.endswith((".", " ")) or any(ord(char) < 32 or char in '<>"|?*' for char in part)
                   or re.fullmatch(r"(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?", part, re.I) for part in parts):
                raise ValueError("Windows archive contains a non-portable path")
            if original_name.startswith("/") or stat.S_ISLNK(entry.external_attr >> 16):
                raise ValueError("Windows archive contains a link or absolute path")
        native = Path(archive).suffix.lower() == ".msix" or "AppxSignature.p7x" in names or "AppxManifest.xml" in names
        validate_components(source, names, native)
        if source.getinfo("version.json").file_size > 65536:
            raise ValueError("Windows version metadata is too large")
        metadata = json.loads(source.read("version.json"))
        expected = {"version": version, "sourceCommit": source_commit,
                    "inputFingerprint": input_fingerprint, "buildHost": "windows", "component": "client"}
        if any(metadata.get(name) != value for name, value in expected.items()):
            raise ValueError("Windows bundle source identity or native build host does not match")
        if native:
            validate_native(source, version)
            if source.getinfo("release-public-key.pem").file_size > 65536:
                raise ValueError("Windows native release public key is too large")
            # Read all entries to check CRC even though signed bytes are never repacked.
            for entry in entries:
                with source.open(entry) as stream:
                    while stream.read(1024 * 1024):
                        pass
            if public_key is not None:
                normalize = lambda value: value.replace(b"\r\n", b"\n")
                if normalize(source.read("release-public-key.pem")) != normalize(Path(public_key).read_bytes()):
                    raise ValueError("Signed MSIX cannot be repinned. Rebuild the Windows package with the same release trust public key as this development server.")
            return
        if public_key is not None:
            contents = [(entry, source.read(entry.filename)) for entry in entries]
    if public_key is not None:
        key = Path(public_key).read_bytes()
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as destination:
            for entry, content in contents:
                destination.writestr(entry, key if entry.filename == "release-public-key.pem" else content)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--input-fingerprint", required=True)
    parser.add_argument("--public-key", type=Path)
    args = parser.parse_args()
    inspect_archive(args.archive, args.version, args.source_commit, args.input_fingerprint, args.public_key)


if __name__ == "__main__":
    main()
