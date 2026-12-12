#!/usr/bin/env python3
"""Development proxy download, native companion enrollment and durable sync.

Uses synthetic independent user roots, an owned server/Vite process and built
local development packages. No systemd registration or personal skill writes.
"""
import argparse
import base64
import http.cookiejar
import json
import os
from pathlib import Path
import socket
import sqlite3
import subprocess
import tempfile
import time
import urllib.request
import urllib.error
import uuid

ROOT = Path(__file__).resolve().parents[2]


def free_port():
    with socket.socket() as connection:
        connection.bind(('127.0.0.1', 0))
        return connection.getsockname()[1]


def wait(action, label, timeout=100):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            value = action()
            if value:
                return value
        except (OSError, ValueError, KeyError, sqlite3.OperationalError):
            pass
        time.sleep(.2)
    raise RuntimeError('Timed out: ' + label)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--packages', type=Path, default=ROOT / '.dev/packages')
    common_git = Path(subprocess.check_output(
        ['git', 'rev-parse', '--path-format=absolute', '--git-common-dir'], cwd=ROOT, text=True).strip())
    parser.add_argument('--public-key', type=Path, default=common_git / 'skillhold-dev/trust/release-public-key.pem')
    parser.add_argument('--current-build', type=Path, default=ROOT / '.dev/current-build.json')
    parser.add_argument('--refresh-packages', action='store_true', help='Rebuild development downloads before reinstalling the queued client')
    args = parser.parse_args()
    if os.name == 'nt':
        parser.error('This installer acceptance requires Linux; native Windows remains a separate gate.')
    processes, logs = [], []
    with tempfile.TemporaryDirectory(prefix='skillhold-stage09-process-') as temporary:
        root = Path(temporary)
        api_port, web_port = free_port(), free_port()
        api_url = f'http://127.0.0.1:{api_port}'
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as routing:
            # UDP connect selects a local LAN interface without transmitting data.
            routing.connect(('192.0.2.1', 80))
            lan_address = routing.getsockname()[0]
        url = f'http://{lan_address}:{web_port}'
        secret, password = uuid.uuid4().hex * 2, 'Synthetic-' + uuid.uuid4().hex
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', DOTNET_ENVIRONMENT='Development',
                   Authority__BootstrapSecret=secret, Authority__AllowInsecureCookies='true',
                   Authority__DatabasePath=str(root / 'authority.db'), Library__StoreRoot=str(root / 'store'),
                   Library__CanonicalRoot=str(root / 'canonical'),
                   DevelopmentPackages__Root=str(args.packages.resolve()),
                   DevelopmentPackages__PublicKeyPath=str(args.public_key.resolve()),
                   DevelopmentPackages__CurrentBuildPath=str(args.current_build.resolve()))
        public = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        owner = urllib.request.build_opener(urllib.request.ProxyHandler({}),
                                           urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        csrf = None

        def request(path, body=None, raw=False, anonymous=False):
            headers = {'Content-Type': 'application/json'}
            if csrf and body is not None:
                headers['X-CSRF-Token'] = csrf
            if path == '/api/setup':
                headers['X-Skillhold-Bootstrap'] = secret
            req = urllib.request.Request(url + path, None if body is None else json.dumps(body).encode(), headers)
            with (public if anonymous else owner).open(req, timeout=30) as response:
                data = response.read()
                return data if raw else json.loads(data) if data else None

        def launch(argv, name, environment=env):
            log = (root / (name + '.log')).open('ab')
            logs.append(log)
            process = subprocess.Popen(argv, cwd=ROOT, env=environment, stdout=log, stderr=subprocess.STDOUT,
                                       start_new_session=True)
            processes.append(process)
            return process

        def stop(process):
            if process.poll() is None:
                import signal
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait(timeout=15)

        def lifecycle(*arguments, expected_failure=None):
            result = subprocess.run(['sh', str(installer), *arguments], capture_output=True, text=True)
            if expected_failure:
                assert result.returncode and expected_failure in result.stderr, (
                    f'Installer did not report {expected_failure!r}: '
                    f'exit={result.returncode}, stderr={result.stderr.strip()!r}')
                return
            if result.returncode:
                raise RuntimeError('Disposable installer failed: ' + result.stderr.strip())

        def server_start():
            return launch(['dotnet', str(ROOT / 'apps/server/bin/Release/net10.0/Skillhold.Server.dll'),
                           '--urls', api_url], 'server')

        devices = []
        try:
            server = server_start()
            vite_env = dict(env, VITE_API_PROXY_TARGET=api_url)
            launch(['node', str(ROOT / 'apps/web/node_modules/vite/bin/vite.js'), 'apps/web', '--config', str(ROOT / 'apps/web/vite.config.ts'), '--host', '0.0.0.0',
                    '--port', str(web_port), '--strictPort'], 'vite', vite_env)
            wait(lambda: request('/api/setup/status'), 'Vite LAN proxy startup')
            assert request('/api/bootstrap', anonymous=True)['isDevelopment'] is True
            csrf = request('/api/setup', {'bootstrapSecret': secret, 'password': password})['csrfToken']
            catalog = request('/api/development/packages')
            initial_manifest = json.loads((args.packages / 'assets/release.json').read_bytes())
            platform = next(item for item in catalog['platforms'] if item['platform'] == 'linux')
            downloads = '/api/development/downloads/'
            installer, key = root / 'install.sh', root / 'public.pem'
            installer.write_bytes(request(downloads + platform['installerFileName'], raw=True, anonymous=True))
            key.write_bytes(request(downloads + 'release-public-key.pem', raw=True, anonymous=True))
            assert key.read_bytes() == args.public_key.read_bytes(), 'Downloaded key differs from trusted local server key'
            for name in ('release-private-key.pem', 'catalog.json', 'authority.db', 'current-build.json'):
                try:
                    request(downloads + name, raw=True, anonymous=True)
                    raise AssertionError('Unexpected public file: ' + name)
                except urllib.error.HTTPError as error:
                    assert error.code == 404
            common_origin = ['--origin', url + downloads.rstrip('/'), '--development', '--public-key', str(key), '--allow-http']
            for label in ('A', 'B'):
                app, config, data, units, home = (root / label / part for part in ('app', 'config', 'data', 'units', 'home'))
                home.mkdir(parents=True)
                options = ['--install-root', str(app), '--config-root', str(config), '--data-root', str(data),
                           '--systemd-user-dir', str(units), '--no-systemd', '--no-start', '--development']
                lifecycle('install', *options, *common_origin)
                binary = app / 'current/bin/Skillhold.Agent'
                assert subprocess.check_output([str(binary), '--version'], text=True).strip().endswith(catalog['version'])
                device_env = dict(os.environ, SKILLHOLD_TARGET_HOME=str(home))
                pair = launch([str(binary), 'pair', '--server', url, '--allow-http', '--name', 'Synthetic dev ' + label,
                               '--config-root', str(config), '--data-root', str(data)], 'pair-' + label, device_env)
                pairing = wait(lambda: next((p for p in request('/api/devices')['pairings'] if p['name'] == 'Synthetic dev ' + label), None), 'pairing challenge ' + label)
                request('/api/pairings/' + pairing['pairingId'] + '/approve', {})
                assert pair.wait(timeout=30) == 0
                (config / 'targets.json').write_text(json.dumps(dict(homeDirectory=str(home), environmentVariables={}, targetRootOverrides={}, additionalConsumedRoots={})))
                device = dict(binary=binary, config=config, data=data, home=home, options=options, environment=device_env, label=label)
                devices.append(device)

            def start_client(device):
                device['process'] = launch([str(device['binary']), 'run', '--config-root', str(device['config']),
                                            '--data-root', str(device['data'])], 'agent-' + device['label'], device['environment'])

            for device in devices:
                start_client(device)
            content = b'---\nname: development-fixture\ndescription: Synthetic development fixture\n---\nOriginal\r\n'
            binary_bytes = bytes([0, 1, 128, 255])
            created = request('/api/library/skills', dict(operationId=str(uuid.uuid4()), name='development-fixture', files=[
                dict(relativePath=name, contentBase64=base64.b64encode(value).decode())
                for name, value in {'SKILL.md': content, 'asset.bin': binary_bytes, 'empty.txt': b''}.items()]))
            skill_id = created['skillId']

            # The installed folder is the only editable copy of a shared skill.
            def shared(device):
                path = device['home'] / '.agents/skills/development-fixture'
                return path if path.is_dir() else None

            def matches(device, expected):
                path = shared(device)
                return path and (path / 'SKILL.md').read_bytes() == expected and (path / 'asset.bin').read_bytes() == binary_bytes and (path / 'empty.txt').read_bytes() == b''

            for device in devices:
                wait(lambda: matches(device, content), 'downloaded complete skill ' + device['label'])
            print('PASS LAN Vite proxy downloads, signature/hash installation, approved pairing and complete two-client sync', flush=True)
            a, b = devices
            enrollment = (a['config'] / 'device.json').read_bytes()
            stop(server)
            queued = content.replace(b'Original', b'Pending development edit')
            (shared(a) / 'SKILL.md').write_bytes(queued)

            def outbox():
                with sqlite3.connect(a['data'] / 'state/sync.sqlite3', timeout=1) as database:
                    return database.execute("SELECT COUNT(*) FROM local_outbox WHERE state IN ('Pending','InFlight','Failed') AND skill_id=?", (skill_id,)).fetchone()[0]

            wait(outbox, 'offline durable edit queued')
            stop(a['process'])
            before = outbox()
            status = subprocess.check_output([str(a['binary']), 'status', '--config-root', str(a['config']), '--data-root', str(a['data'])], text=True)
            assert 'State: offline' in status and 'Pending operations:' in status
            log_path = root / 'agent-A.log'
            offset = log_path.stat().st_size
            start_client(a)
            wait(lambda: a['process'].poll() is None and b'Sync offline' in log_path.read_bytes()[offset:], 'HTTP client restart runs offline')
            assert outbox() == before
            stop(a['process'])
            server = server_start()
            wait(lambda: request('/api/setup/status'), 'server restart before reinstall')
            if args.refresh_packages:
                subprocess.run(['pnpm', 'dev:packages'], cwd=ROOT, check=True, stdout=subprocess.DEVNULL)
                refreshed = request('/api/development/packages')
                assert refreshed['version'] == catalog['version'], 'Fixture must exercise changed bytes with the same display version'
                manifest = json.loads((args.packages / 'assets/release.json').read_bytes())
                assert manifest['artifacts'][0]['sha256'] != initial_manifest['artifacts'][0]['sha256'], 'Fixture refresh did not change package bytes'
                installer.write_bytes(request(downloads + platform['installerFileName'], raw=True, anonymous=True))
            lifecycle('install', *a['options'], *common_origin)
            assert (a['config'] / 'device.json').read_bytes() == enrollment
            assert outbox() == before and (shared(a) / 'SKILL.md').read_bytes() == queued
            start_client(a)
            wait(lambda: matches(b, queued), 'peer receives pending edit after reconnect')
            wait(lambda: request('/api/library/skills/' + skill_id + '/files/SKILL.md', raw=True) == queued, 'canonical queued revision')
            print('PASS offline outbox preserved through reinstall, client restart and server reconnect', flush=True)
            for device in devices:
                stop(device['process'])
                # --no-systemd records scope=none and refuses lifecycle actions
                # before probing the host manager, regardless of its availability.
                lifecycle('stop', *device['options'], expected_failure="systemd none manager is unavailable; cannot perform 'stop'")
                lifecycle('repair', *device['options'])
                lifecycle('uninstall', *device['options'])
                assert (device['config'] / 'device.json').exists() and matches(device, queued)
            print('PASS foreground stop, honest disabled-lifecycle refusal, repair/uninstall preserve device state and shared skills; native lifecycle and physical machines remain unverified', flush=True)
        finally:
            for process in reversed(processes):
                stop(process)
            for log in logs:
                log.close()


if __name__ == '__main__':
    main()
