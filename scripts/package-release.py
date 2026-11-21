#!/usr/bin/env python3
"""Build local self-contained packages. This command never uploads a release."""
import argparse
import hashlib
import importlib.util
import json
import platform as host_platform
import re
import shutil
import subprocess
import tarfile
import tempfile
import zipfile
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path
from xml.dom import minidom

ROOT = Path(__file__).resolve().parents[1]


def run(*args):
    # Windows CreateProcess only probes for .exe, so a bare PATHEXT shim name
    # such as pnpm (pnpm.CMD) fails without shell=True. Resolve it first.
    executable = shutil.which(args[0]) or args[0]
    subprocess.run((executable, *args[1:]), cwd=ROOT, check=True)


def publish(project, destination, runtime, version):
    run("dotnet", "publish", str(ROOT / project), "-c", "Release", "-r", runtime,
        "--self-contained", "true", "-o", str(destination), f"-p:Version={version}",
        "-p:PublishSingleFile=false", "-p:OpenApiGenerateDocumentsOnBuild=false",
        "-p:NuGetLockFilePath=packages.release.lock.json", "-p:RestoreLockedMode=false")


def archive_tree(folder, output, platform):
    if platform == "linux":
        with tarfile.open(output, "w:gz", format=tarfile.PAX_FORMAT) as archive:
            for path in sorted(folder.rglob("*")):
                if path.is_symlink():
                    raise ValueError("Release packages cannot contain symlinks")
                relative = path.relative_to(folder).as_posix()
                info = archive.gettarinfo(str(path), arcname=relative)
                info.mode = 0o755 if path.is_dir() or relative in ("bin/Skillhold.Agent", "bin/Skillhold.Server", "bin/updater/Skillhold.Updater") else 0o644
                if path.is_file():
                    with path.open("rb") as content:
                        archive.addfile(info, content)
                else:
                    archive.addfile(info)
    else:
        with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(folder.rglob("*")):
                if path.is_symlink():
                    raise ValueError("Release packages cannot contain symlinks")
                if path.is_file():
                    archive.write(path, path.relative_to(folder).as_posix())


def tray_entry_point(folder):
    """Keep both runtimes isolated and expose the required native tray entry point."""
    project = ROOT / "apps/tray-windows/Skillhold.Tray.csproj"
    template = subprocess.check_output([
        "dotnet", "msbuild", str(project), "-nologo", "-target:_GetAppHostPaths",
        "-getProperty:AppHostSourcePath", "-p:Configuration=Release", "-p:RuntimeIdentifier=win-x64",
        "-p:SelfContained=true", "-p:EnableWindowsTargeting=true",
        "-p:NuGetLockFilePath=packages.release.lock.json"], cwd=ROOT, text=True).strip()
    if not Path(template).is_file():
        raise ValueError("The pinned .NET SDK did not resolve a Windows apphost template")
    run("dotnet", "run", "--project", str(ROOT / "apps/release-tool/Skillhold.ReleaseTool.csproj"),
        "-c", "Release", "--", "apphost", template, str(folder / "bin/Skillhold.Tray.exe"),
        "tray/Skillhold.Tray.dll", str(folder / "bin/tray/Skillhold.Tray.dll"))
    patch_tray_activation_manifest(folder / "bin")


def manifest_structure(content):
    """Compare XML semantics across mt.exe's namespace/whitespace normalization."""
    def visit(node):
        return (node.tag, sorted(node.attrib.items()), (node.text or '').strip(),
                tuple(visit(child) for child in node))
    return visit(ET.fromstring(content))


def root_tray_manifest(content, root):
    """Relocate every private assembly file binding, retaining the full manifest."""
    document = minidom.parseString(content)
    bindings = {}
    files = [node for node in document.documentElement.childNodes
             if node.nodeType == node.ELEMENT_NODE and node.localName == 'file'
             and node.namespaceURI in ('urn:schemas-microsoft-com:asm.v1', 'urn:schemas-microsoft-com:asm.v3')]
    if not files:
        raise ValueError('Tray activation manifest has no private assembly files')
    names = set()
    for node in files:
        name = node.getAttribute('name')
        if not re.fullmatch(r'[A-Za-z0-9_.-]+\.dll', name, re.IGNORECASE) or name.lower() in names:
            raise ValueError(f'Unsafe or duplicate tray activation file binding: {name}')
        names.add(name.lower())
        if not (root / 'tray' / name).is_file():
            raise ValueError(f'Tray activation file is missing: {name}')
        for child in node.childNodes:
            if (child.nodeType == child.ELEMENT_NODE and child.localName == 'activatableClass'
                    and child.namespaceURI == 'urn:schemas-microsoft-com:winrt.v1'):
                class_name = child.getAttribute('name')
                if class_name in bindings:
                    raise ValueError(f'Duplicate tray activation class: {class_name}')
                bindings[class_name] = name
        node.setAttribute('name', 'tray\\' + name)
    for class_name, filename in {
            'Microsoft.UI.Xaml.Application': 'Microsoft.UI.Xaml.dll',
            'Microsoft.UI.Dispatching.DispatcherQueue': 'CoreMessagingXP.dll',
            'Microsoft.UI.Dispatching.DispatcherQueueController': 'CoreMessagingXP.dll'}.items():
        if bindings.get(class_name) != filename:
            raise ValueError(f'Unexpected tray activation binding for {class_name}')
    return document.toxml(encoding='utf-8')


def patch_tray_activation_manifest(root):
    """Patch only root RT_MANIFEST #1 after apphost creation, before MSIX signing."""
    spec = importlib.util.spec_from_file_location('windows_package', ROOT / 'scripts/windows-package.py')
    package = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(package)
    mt = package.sdk_tool('mt.exe')
    executable = root / 'Skillhold.Tray.exe'
    nested = root / 'tray/Skillhold.Tray.exe'
    nested_hash = hashlib.sha256(nested.read_bytes()).digest()
    with tempfile.TemporaryDirectory(prefix='skillhold-tray-manifest-') as temporary:
        source, patched, extracted = [Path(temporary) / name for name in ('source.manifest', 'root.manifest', 'verified.manifest')]
        run(mt, '-nologo', f'-inputresource:{executable};#1', f'-out:{source}')
        expected = root_tray_manifest(source.read_bytes(), root)
        patched.write_bytes(expected)
        run(mt, '-nologo', '-manifest', str(patched), '-validate_manifest')
        run(mt, '-nologo', '-manifest', str(patched), f'-outputresource:{executable};#1')
        run(mt, '-nologo', f'-inputresource:{executable};#1', f'-out:{extracted}')
        if manifest_structure(extracted.read_bytes()) != manifest_structure(expected):
            raise ValueError('Root tray embedded activation manifest verification failed')
    if hashlib.sha256(nested.read_bytes()).digest() != nested_hash:
        raise ValueError('Nested tray executable changed during root manifest patch')


def write_installers(output, platforms, public_key, advanced_windows=False):
    for filename in (["install.sh"] if "linux" in platforms else []) + (["install.ps1"] if "windows" in platforms and advanced_windows else []):
        source = ROOT / "install" / filename
        if source.exists():
            script = source.read_text()
            token = "__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__"
            if script.count(token) != 1:
                raise ValueError(f"Installer {filename} must have exactly one pinned-key embedding marker")
            script = script.replace(token, public_key.strip())
            if filename == "install.ps1":
                helper_line = ". (Join-Path $PSScriptRoot 'windows\\WindowsLifecycle.ps1')"
                if script.count(helper_line) != 1:
                    raise ValueError("Windows installer must have one lifecycle embedding source")
                script = script.replace(helper_line, (ROOT / "install/windows/WindowsLifecycle.ps1").read_text())
            if filename == "install.sh":
                script = script.replace("__SKILLHOLD_RELEASE_ORIGIN__", "")
            (output / filename).write_text(script)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", choices=["linux", "windows"], action="append", required=True,
                        help="Repeat on Windows to include Linux and Windows artifacts in one signed release")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--public-key", type=Path, required=True)
    parser.add_argument("--private-key", type=Path)
    parser.add_argument("--development", action="store_true")
    parser.add_argument("--installers-only", action="store_true", help="Render installers without building native companions")
    parser.add_argument("--version", help="Override the authoritative VERSION for development identification")
    parser.add_argument("--client-only", action="store_true", help="Build companion packages only")
    parser.add_argument("--windows-release-origin", help="Pinned HTTPS release origin for native updates")
    parser.add_argument("--windows-publisher", help="Exact subject of the Windows signing certificate")
    parser.add_argument("--windows-certificate-thumbprint", help="External CurrentUser/My certificate SHA-1 thumbprint")
    parser.add_argument("--windows-development-sequence", type=int, help="Explicit monotonically increasing development revision, 1..9999")
    parser.add_argument("--source-commit", help="Development source commit embedded in client metadata")
    parser.add_argument("--input-fingerprint", help="Development source input hash embedded in client metadata")
    args = parser.parse_args()
    if not args.installers_only and args.private_key is None:
        parser.error("Package signing requires --private-key")
    version = args.version or (ROOT / "VERSION").read_text().strip()
    if args.version and not args.development:
        parser.error("Version overrides require --development")
    if "windows" in args.platform and not args.installers_only and host_platform.system() != "Windows":
        parser.error("Windows native tray packages must be built on Windows")
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?", version):
        parser.error("ProductVersion must use the supported release version format")
    if bool(args.source_commit) != bool(args.input_fingerprint):
        parser.error("Source commit and input fingerprint must be provided together")
    if args.source_commit and (not args.development or not re.fullmatch(r"[a-f0-9]{40}", args.source_commit) or not re.fullmatch(r"[a-f0-9]{64}", args.input_fingerprint)):
        parser.error("Development source metadata requires a full commit and SHA-256 input fingerprint")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    public_key = args.public_key.resolve().read_text()
    # Validate public-key shape before embedding. Verify matching private key below.
    if not public_key.startswith("-----BEGIN PUBLIC KEY-----"):
        parser.error("Use an RSA SubjectPublicKeyInfo PEM public key")
    platforms = list(dict.fromkeys(args.platform))
    if args.installers_only:
        write_installers(output, platforms, public_key, advanced_windows=True)
        return
    windows_package = None
    if "windows" in platforms:
        spec = importlib.util.spec_from_file_location("windows_package", ROOT / "scripts/windows-package.py")
        windows_package = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(windows_package)
        try:
            windows_package.numeric_version(version, args.development, args.windows_development_sequence)
            if not args.windows_publisher or not args.windows_certificate_thumbprint:
                raise ValueError("Windows packages require --windows-publisher and --windows-certificate-thumbprint")
        except ValueError as error:
            parser.error(str(error))
    artifacts = []
    if "linux" in platforms and not args.client_only:
        run("pnpm", "build:web")
    with tempfile.TemporaryDirectory(prefix="skillhold-package-") as temporary:
        temporary = Path(temporary)
        components = [(platform, component) for platform in platforms
                      for component in (["client", "server"] if platform == "linux" and not args.client_only else ["client"])]
        for platform, component in components:
            runtime = "linux-x64" if platform == "linux" else "win-x64"
            folder = temporary / f"{platform}-{component}"
            project = "apps/agent/Skillhold.Agent.csproj" if component == "client" else "apps/server/Skillhold.Server.csproj"
            publish(project, folder / "bin", runtime, version)
            if component == "client":
                publish("apps/updater/Skillhold.Updater.csproj", folder / "bin/updater", runtime, version)
                (folder / "release-public-key.pem").write_text(public_key)
                if platform == "windows":
                    for helper in ("WindowsLifecycle.ps1", "UpdateLifecycle.ps1"):
                        shutil.copy2(ROOT / "install/windows" / helper, folder / "bin/updater" / helper)
            if component == "client" and platform == "windows":
                publish("apps/tray-windows/Skillhold.Tray.csproj", folder / "bin/tray", runtime, version)
                tray_entry_point(folder)
            if component == "server":
                shutil.copytree(ROOT / "apps/web/dist", folder / "bin/wwwroot", dirs_exist_ok=True)
            metadata = {"version": version, "protocol": 1, "component": component}
            if component == "client":
                metadata.update(clientStateSchema=1, rollbackReadableSchema=1)
            if args.source_commit:
                metadata.update(sourceCommit=args.source_commit, inputFingerprint=args.input_fingerprint, buildHost=host_platform.system().lower())
            (folder / "version.json").write_text(json.dumps(metadata) + "\n")
            name = f"skillhold-{component}-{version}-{platform}-x64" + (".tar.gz" if platform == "linux" else ".msix")
            if platform == "windows":
                windows_package.build(folder, output / name, version, args.windows_publisher,
                                      args.windows_certificate_thumbprint, args.development,
                                      args.windows_development_sequence, args.windows_release_origin)
            else:
                archive_tree(folder, output / name, platform)
            artifact_bytes = (output / name).read_bytes()
            artifacts.append({"component": component, "platform": platform, "architecture": "x64",
                              "fileName": name, "sha256": hashlib.sha256(artifact_bytes).hexdigest(), "sizeBytes": len(artifact_bytes)})
    manifest = {"schemaVersion": 1, "version": version, "publishedAt": datetime.now(timezone.utc).isoformat(),
                "protocol": {"minimum": 1, "maximum": 1}, "artifacts": artifacts,
                "trust": "development" if args.development else "production"}
    (output / "release.json").write_text(json.dumps(manifest, indent=2) + "\n")
    tool = ROOT / "apps/release-tool/Skillhold.ReleaseTool.csproj"
    run("dotnet", "run", "--project", str(tool), "-c", "Release", "--", "sign", str(output / "release.json"),
        str(args.private_key.resolve()), str(output / "release.sig"))
    verify = ["dotnet", "run", "--project", str(tool), "-c", "Release", "--", "verify",
              str(output / "release.json"), str(output / "release.sig"), str(args.public_key.resolve())]
    if args.development:
        verify.append("--development")
    run(*verify)
    shutil.copy2(args.public_key.resolve(), output / "release-public-key.pem")
    write_installers(output, platforms, public_key)
    print(f"Local {manifest['trust']} packages written to {output}. No assets published.")


if __name__ == "__main__":
    main()
