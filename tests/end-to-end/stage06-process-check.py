#!/usr/bin/env python3
"""Verify real signed packages, pairing and reinstall in disposable roots.

Requires a local development package directory and its test public key.
Does not register a real user service or touch personal skill folders.
"""
import argparse
import hashlib
import http.cookiejar
import http.server
import json
import os
from pathlib import Path
import signal
import shutil
import socket
import ssl
import subprocess
import tarfile
import tempfile
import threading
import time
import urllib.request
import uuid

REPO = Path(__file__).resolve().parents[2]


def port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--packages', type=Path, required=True)
    parser.add_argument('--public-key', type=Path, required=True)
    args = parser.parse_args()
    processes = []
    with tempfile.TemporaryDirectory(prefix='skillhold-stage06-process-') as temporary:
        root = Path(temporary)
        root.chmod(0o700)
        manifest = json.loads((args.packages / 'release.json').read_text())
        server_package = next(a for a in manifest['artifacts'] if a['component'] == 'server')
        server_root = root / 'server'
        with tarfile.open(args.packages / server_package['fileName']) as archive:
            archive.extractall(server_root, filter='data')
        binary = server_root / 'bin/Skillhold.Server'
        assert subprocess.check_output([str(binary), '--version'], text=True).strip().endswith(manifest['version'])
        api_url = f'http://127.0.0.1:{port()}'
        secret = uuid.uuid4().hex + uuid.uuid4().hex
        password = 'Fixture-only-' + uuid.uuid4().hex
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', Authority__BootstrapSecret=secret,
                   Authority__AllowInsecureCookies='true', Authority__DatabasePath=str(root / 'authority.sqlite3'),
                   Library__StoreRoot=str(root / 'store'), Library__CanonicalRoot=str(root / 'canonical'))
        api = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        csrf = None

        def request(path, body=None):
            headers = {'Content-Type': 'application/json'}
            if csrf:
                headers['X-CSRF-Token'] = csrf
            if path == '/api/setup':
                headers['X-Skillhold-Bootstrap'] = secret
            req = urllib.request.Request(api_url + path, None if body is None else json.dumps(body).encode(), headers)
            with api.open(req, timeout=15) as response:
                data = response.read()
                return json.loads(data) if data else None

        def launch(argv, environment=None, name='process'):
            log = (root / f'{name}.log').open('wb')
            process = subprocess.Popen(argv, cwd=root, env=environment or os.environ, stdout=log, stderr=subprocess.STDOUT)
            processes.append(process)
            return process

        host = None
        try:
            server = launch([str(binary), '--urls', api_url, '--contentRoot', str(server_root / 'bin')], env, 'server')
            for _ in range(100):
                try:
                    request('/api/setup/status')
                    break
                except Exception:
                    if server.poll() is not None:
                        raise RuntimeError('Packaged server exited')
                    time.sleep(0.1)
            else:
                raise RuntimeError('Packaged server startup timed out')
            csrf = request('/api/setup', {'bootstrapSecret': secret, 'password': password})['csrfToken']
            cert, key = root / 'tls.crt', root / 'tls.key'
            subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', str(key),
                            '-out', str(cert), '-days', '1', '-subj', '/CN=localhost',
                            '-addext', 'subjectAltName=IP:127.0.0.1'], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

            class Handler(http.server.SimpleHTTPRequestHandler):
                def __init__(self, *handler_args, **kwargs):
                    super().__init__(*handler_args, directory=str(args.packages.resolve()), **kwargs)

                def log_message(self, *_):
                    pass

            host = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            context.load_cert_chain(cert, key)
            host.socket = context.wrap_socket(host.socket, server_side=True)
            threading.Thread(target=host.serve_forever, daemon=True).start()
            origin = f'https://127.0.0.1:{host.server_port}'
            app, config, data, unit = (root / name for name in ['app', 'config', 'data', 'units'])
            installer = ['sh', str(REPO / 'install/install.sh')]
            common = ['--install-root', str(app), '--config-root', str(config), '--data-root', str(data),
                      '--systemd-user-dir', str(unit), '--no-systemd', '--no-start', '--development']
            install = installer + ['install'] + common + ['--origin', origin, '--public-key', str(args.public_key.resolve()), '--ca-file', str(cert)]
            subprocess.run(install, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            agent = app / 'current/bin/Skillhold.Agent'
            assert subprocess.check_output([str(agent), '--version'], text=True).strip().endswith(manifest['version'])
            # Exercise the same native apphost layout used by the Windows tray:
            # an entry point beside one runtime loads a DLL in another runtime.
            isolated = root / 'isolated-apphost'
            shutil.copytree(agent.parent, isolated / 'runtime')
            shutil.copy2(agent.parent / 'libhostfxr.so', isolated / 'libhostfxr.so')
            sdk_root = subprocess.check_output(['dotnet', 'msbuild', str(REPO / 'apps/release-tool/Skillhold.ReleaseTool.csproj'),
                                                '-nologo', '-getProperty:NetCoreRoot'], text=True).strip()
            template = next(Path(sdk_root).glob('packs/Microsoft.NETCore.App.Host.linux-x64/*/runtimes/linux-x64/native/apphost'))
            entry = isolated / 'Skillhold.Agent'
            subprocess.run(['dotnet', 'run', '--project', str(REPO / 'apps/release-tool/Skillhold.ReleaseTool.csproj'),
                            '-c', 'Release', '--', 'apphost', str(template), str(entry), 'runtime/Skillhold.Agent.dll', '-'],
                           check=True, stdout=subprocess.DEVNULL)
            isolated_env = dict(os.environ, DOTNET_ROOT=str(root / 'absent-dotnet'), DOTNET_ROOT_X64=str(root / 'absent-dotnet'))
            assert subprocess.check_output([str(entry), '--version'], env=isolated_env, text=True).strip().endswith(manifest['version'])
            paired = launch([str(agent), 'pair', '--server', api_url, '--allow-http', '--name', 'Disposable package client',
                             '--config-root', str(config), '--data-root', str(data)], name='pair')
            for _ in range(100):
                pairings = request('/api/devices')['pairings']
                if pairings:
                    request('/api/pairings/' + pairings[0]['pairingId'] + '/approve', {})
                    break
                time.sleep(0.1)
            assert paired.wait(timeout=15) == 0
            identity = hashlib.sha256((config / 'device.json').read_bytes()).hexdigest()
            fixture_home = root / 'target-home'
            fixture_home.mkdir()
            agent_env = dict(os.environ, SKILLHOLD_TARGET_HOME=str(fixture_home))
            run = [str(agent), 'run', '--config-root', str(config), '--data-root', str(data)]
            background = launch(run, agent_env, 'agent')
            time.sleep(3)
            background.send_signal(signal.SIGTERM)
            assert background.wait(timeout=15) in (0, 130)
            last_seen = request('/api/devices')['devices'][0]['lastSeenAt']
            status = subprocess.check_output([str(agent), 'status', '--config-root', str(config), '--data-root', str(data)], env=agent_env, text=True)
            assert 'Background service: stopped' in status
            subprocess.run([str(agent), 'diagnostics', '--config-root', str(config), '--data-root', str(data)], env=agent_env, check=True, stdout=subprocess.DEVNULL)
            assert request('/api/devices')['devices'][0]['lastSeenAt'] == last_seen
            database_before = hashlib.sha256((data / 'state/sync.sqlite3').read_bytes()).hexdigest()
            subprocess.run(install, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            assert hashlib.sha256((config / 'device.json').read_bytes()).hexdigest() == identity
            assert hashlib.sha256((data / 'state/sync.sqlite3').read_bytes()).hexdigest() == database_before
            subprocess.run(run + ['--once'], env=agent_env, check=True, stdout=subprocess.DEVNULL)
            subprocess.run(installer + ['repair'] + common, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            (data / 'retained-skill-fixture').write_text('Synthetic skill data')
            subprocess.run(installer + ['uninstall'] + common, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            assert (config / 'device.json').exists()
            assert (data / 'state/sync.sqlite3').exists()
            assert (data / 'retained-skill-fixture').exists()
            assert not (app / 'current').exists()
            print('Real packaged server/client, HTTPS artifact verification, pairing, SIGTERM, restart, reinstall, repair and uninstall passed.')
            print('Native systemd registration and logout survival were not exercised.')
        finally:
            if host:
                host.shutdown()
                host.server_close()
            for process in reversed(processes):
                if process.poll() is None:
                    process.terminate()
            for process in processes:
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()


if __name__ == '__main__':
    main()
