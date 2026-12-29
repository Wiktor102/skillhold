#!/usr/bin/env python3
"""Build a signed per-user x64 MSIX using externally provisioned Windows SDK tools."""
import os
import json
from urllib.parse import urlsplit
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path
from xml.sax.saxutils import escape


def numeric_version(version, development=False, sequence=None):
    tool = Path(__file__).resolve().parents[1] / 'apps/release-tool/Skillhold.ReleaseTool.csproj'
    command = ['dotnet', 'run', '--project', str(tool), '-c', 'Release', '--', 'windows-version', version]
    if development:
        if sequence is None or not 1 <= sequence <= 9999:
            raise ValueError('Development packaging requires an explicit increasing sequence in 1..9999')
        command.append(str(sequence))
    try:
        return subprocess.check_output(command, text=True, stderr=subprocess.PIPE).strip().splitlines()[-1]
    except subprocess.CalledProcessError as error:
        raise ValueError('Product version is not supported by the Windows version contract') from error


def manifest(version, publisher, development):
    if not publisher or not publisher.startswith('CN='):
        raise ValueError('Explicit certificate publisher distinguished name is required')
    if development != ('development' in publisher.lower()):
        raise ValueError('Development signing requires a separate publisher containing Development; production forbids it')
    identity = 'Skillhold.Development' if development else 'Skillhold'
    display = 'Skillhold Development' if development else 'Skillhold'
    return f'''<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
 xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
 xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10"
 xmlns:desktop6="http://schemas.microsoft.com/appx/manifest/desktop/windows10/6"
 xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10"
 xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
 IgnorableNamespaces="uap desktop desktop6 com rescap">
 <Identity Name="{identity}" Publisher="{escape(publisher, {chr(34): '&quot;'})}" Version="{version}" ProcessorArchitecture="x64"/>
 <Properties><DisplayName>{display}</DisplayName><PublisherDisplayName>Skillhold</PublisherDisplayName><Logo>Assets/StoreLogo.png</Logo><desktop6:FileSystemWriteVirtualization>disabled</desktop6:FileSystemWriteVirtualization></Properties>
 <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0"/></Dependencies>
 <Resources><Resource Language="en-us"/></Resources>
 <Applications><Application Id="Skillhold" Executable="Skillhold.Tray.exe" EntryPoint="Windows.FullTrustApplication">
 <uap:VisualElements DisplayName="{display}" Description="Personal skill synchronization" BackgroundColor="transparent" Square150x150Logo="Assets/Square150x150Logo.png" Square44x44Logo="Assets/Square44x44Logo.png"/>
 <Extensions>
 <desktop:Extension Category="windows.startupTask" Executable="Skillhold.Tray.exe" EntryPoint="Windows.FullTrustApplication"><desktop:StartupTask TaskId="SkillholdStartup" Enabled="false" DisplayName="{display}"/></desktop:Extension>
 <desktop:Extension Category="windows.toastNotificationActivation"><desktop:ToastNotificationActivation ToastActivatorCLSID="8e6154a1-9b42-4cf4-9c26-91f72d711c48"/></desktop:Extension>
 <com:Extension Category="windows.comServer"><com:ComServer><com:ExeServer Executable="Skillhold.Tray.exe" DisplayName="{display}" Arguments="----AppNotificationActivated:"><com:Class Id="8e6154a1-9b42-4cf4-9c26-91f72d711c48" DisplayName="Skillhold notifications"/></com:ExeServer></com:ComServer></com:Extension>
 </Extensions></Application></Applications>
 <Capabilities><rescap:Capability Name="runFullTrust"/><rescap:Capability Name="unvirtualizedResources"/></Capabilities>
</Package>
'''


def render_assets(destination):
    root = Path(__file__).resolve().parents[1]
    subprocess.run(['powershell.exe', '-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass',
                    '-File', str(root / 'install/windows/msix/render-assets.ps1'),
                    '-Source', str(root / 'apps/web/public/apple-touch-icon.png'),
                    '-Destination', str(destination)], check=True)


def sdk_tool(name):
    kits = Path(os.environ.get('ProgramFiles(x86)', 'C:/Program Files (x86)')) / 'Windows Kits/10/bin'
    # PATH can contain old third-party copies that cannot sign modern MSIX files.
    matches = [path for path in kits.glob(f'*/x64/{name}')
               if path.is_file() and re.fullmatch(r'\d+(?:\.\d+)+', path.parent.parent.name)]
    if matches:
        return str(max(matches, key=lambda path: tuple(map(int, path.parent.parent.name.split('.')))))
    # Support explicitly provisioned SDK tools outside the standard installation.
    found = shutil.which(name)
    if found and Path(found).is_file():
        return found
    raise ValueError(f'Windows SDK {name} is required')


def native_windows():
    return os.name == "nt"


# These native files are not reliably enumerated by managed .deps.json. Keep
# the entire publish tree; this minimum detects framework-dependent/partial UI.
WINUI_FILES = ('Microsoft.UI.Xaml.dll', 'Microsoft.UI.Xaml.Controls.dll',
               'Microsoft.UI.Xaml.Internal.dll', 'Microsoft.UI.Xaml.Controls.pri',
               'Microsoft.ui.xaml.resources.common.dll', 'Microsoft.ui.xaml.resources.19h1.dll',
               'Microsoft.WindowsAppRuntime.dll', 'Microsoft.Windows.ApplicationModel.Resources.dll',
               'Microsoft.Windows.AppLifecycle.winmd')


def validate_winui_files(root):
    for name in WINUI_FILES:
        path = root / name
        if not path.is_file() or not path.stat().st_size:
            raise ValueError(f'WinUI self-contained payload is incomplete: {name}')
    indexes = [path for path in root.glob('*.pri') if path.stat().st_size]
    if not any(path.name.lower() in ('resources.pri', 'skillhold.tray.pri') for path in indexes):
        raise ValueError('WinUI compiled PRI payload is incomplete')
    return indexes


def validate_pri_dump(dump, expected):
    """Accept embedded XBF candidates as well as loose XBF. Never accept XAML source."""
    resources = set()
    for element in ET.parse(dump).iter():
        if element.tag.rsplit('}', 1)[-1] == 'NamedResource':
            for value in (element.get('name', ''), element.get('uri', '')):
                resources.add(value.replace('\\', '/').lower())
    missing = [name for name in expected if not any(
        value == name.lower() or value.endswith('/' + name.lower()) for value in resources)]
    if missing:
        raise ValueError('Compiled XAML resources missing from PRI: ' + ', '.join(missing))


def stage_winui_resources(tray, root):
    """Root apphost/package resource lookup must see the compiler's resource tree.

    Windows also needs the .winmd files there to pass a Start menu launch to the
    running tray. Without them the hand-over fails with "Interface not registered".
    Managed and native runtimes remain isolated. Mirror these files only,
    preserving relative paths and refusing collisions with the agent payload.
    """
    validate_winui_files(tray)
    for source in tray.rglob('*'):
        if not source.is_file() or source.suffix.lower() not in ('.pri', '.winmd', '.xbf', '.png', '.jpg', '.jpeg', '.svg', '.ico', '.resw'):
            continue
        target = root / source.relative_to(tray)
        if target.exists() and target.read_bytes() != source.read_bytes():
            raise ValueError(f'WinUI resource collides with package payload: {target.name}')
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)


def validate_compiled_resources(tray):
    import tempfile
    indexes = validate_winui_files(tray)
    source = Path(__file__).resolve().parents[1] / 'apps/tray-windows'
    expected = [path.relative_to(source).with_suffix('.xbf').as_posix()
                for path in source.rglob('*.xaml') if not {'obj', 'bin'}.intersection(path.relative_to(source).parts)]
    if not expected:
        raise ValueError('No product XAML sources were found for native verification')
    with tempfile.TemporaryDirectory(prefix='skillhold-pri-') as temporary:
        # SDK output may use resources.pri or an assembly-named PRI. Aggregate
        # NamedResource entries across indexes rather than guessing its filename.
        combined = ET.Element('Resources')
        for index, pri in enumerate(indexes):
            dump = Path(temporary) / f'{index}.xml'
            subprocess.run([sdk_tool('makepri.exe'), 'dump', '/if', str(pri),
                            '/of', str(dump), '/dt', 'detailed', '/o'], check=True)
            combined.extend(element for element in ET.parse(dump).getroot().iter()
                            if element.tag.rsplit('}', 1)[-1] == 'NamedResource')
        dump = Path(temporary) / 'combined.xml'
        ET.ElementTree(combined).write(dump)
        validate_pri_dump(dump, expected)


def build(payload, output, version, publisher, thumbprint, development=False, sequence=None, release_origin=None):
    # Only the certificate store reference is accepted, so private material cannot enter payload/output.
    if not re.fullmatch(r'[a-fA-F0-9]{40}', thumbprint or ''):
        raise ValueError('An explicit SHA-1 certificate thumbprint in CurrentUser/My is required')
    if not native_windows():
        raise ValueError('MSIX packing and signing require a native Windows build host')
    if release_origin:
        origin = urlsplit(release_origin)
        if origin.scheme != 'https' or not origin.netloc or origin.username or origin.password or origin.query or origin.fragment:
            raise ValueError('Native update origin must be an HTTPS URL without credentials, query or fragment')
    numeric = numeric_version(version, development, sequence)
    if output.exists():
        raise ValueError('Refusing to overwrite an existing Windows package; increase the development sequence/version')
    for required in ('bin/Skillhold.Agent.exe', 'bin/Skillhold.Tray.exe', 'version.json', 'release-public-key.pem'):
        if not (payload / required).is_file():
            raise ValueError(f'Missing package payload: {required}')
    for path in payload.rglob('*'):
        if path.is_symlink() or path.suffix.lower() in ('.pfx', '.p12', '.key'):
            raise ValueError('Private material and links are forbidden in MSIX payloads')
    validate_compiled_resources(payload / 'bin/tray')
    import tempfile
    with tempfile.TemporaryDirectory(prefix='skillhold-msix-') as temporary:
        staging = Path(temporary)
        shutil.copytree(payload / 'bin', staging, dirs_exist_ok=True)
        stage_winui_resources(staging / 'tray', staging)
        for name in ('version.json', 'release-public-key.pem', 'LICENSE.txt'):
            shutil.copy2(payload / name, staging / name)
        for path in staging.rglob('*'):
            if path.is_symlink() or path.suffix.lower() in ('.pfx', '.p12', '.key'):
                raise ValueError('Private material and links are forbidden in MSIX payloads')
        (staging / 'AppxManifest.xml').write_text(manifest(numeric, publisher, development), encoding='utf-8')
        (staging / 'native-package.json').write_text(json.dumps({
            'schemaVersion': 1, 'packageName': 'Skillhold.Development' if development else 'Skillhold',
            'publisher': publisher, 'releaseOrigin': release_origin, 'development': development}) + '\n')
        assets = staging / 'Assets'
        assets.mkdir(exist_ok=True)
        render_assets(assets)
        makeappx, signtool = sdk_tool('makeappx.exe'), sdk_tool('signtool.exe')
        try:
            subprocess.run([makeappx, 'pack', '/d', str(staging), '/p', str(output), '/o'], check=True)
            subprocess.run([signtool, 'sign', '/fd', 'SHA256', '/sha1', thumbprint, '/s', 'My', str(output)], check=True)
            subprocess.run([signtool, 'verify', '/pa', '/v', str(output)], check=True)
        except BaseException:
            output.unlink(missing_ok=True)
            raise
