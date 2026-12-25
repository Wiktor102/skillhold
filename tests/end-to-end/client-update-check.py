#!/usr/bin/env python3
"""Real Linux update/rollback acceptance in disposable process lifecycle roots.

No systemd registration, production key, release publication or personal folders.
--fixtures may contain agent-0.7.0/, agent-0.7.1/, updater/, server/ publish outputs.
"""
import argparse
import base64
import hashlib
import http.cookiejar
import http.server
import json
import os
from pathlib import Path
import shutil
import signal
import socket
import sqlite3
import ssl
import subprocess
import tarfile
import tempfile
import threading
import time
import urllib.request
import uuid

REPO = Path(__file__).resolve().parents[2]


def wait(predicate, description, timeout=90):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = predicate()
            if result:
                return result
        except (OSError, ValueError, KeyError):
            pass
        time.sleep(.15)
    raise RuntimeError('Timed out: ' + description)


def free_port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]


def read(path):
    return json.loads(path.read_text())


def read_text(path):
    return path.read_text() if path.exists() else None


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value))


def run(argv):
    subprocess.run(argv, cwd=REPO, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def owned_processes(root):
    for item in Path('/proc').iterdir():
        if not item.name.isdigit() or int(item.name) == os.getpid():
            continue
        try:
            arguments = (item / 'cmdline').read_bytes().split(b'\0')
            if str(root).encode() in b' '.join(arguments) and any(b'Skillhold.' in arg for arg in arguments):
                yield int(item.name), arguments
        except OSError:
            pass


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--fixtures', type=Path)
    parser.add_argument('--keep-root', type=Path, help='Keep fixture logs/state at this new directory')
    args = parser.parse_args()
    temporary = tempfile.TemporaryDirectory(prefix='skillhold-client-update-') if not args.keep_root else None
    root = Path(temporary.name) if temporary else args.keep_root.resolve()
    root.mkdir(mode=0o700, parents=True, exist_ok=temporary is not None)
    processes = []
    logs = []
    host = None
    try:
        fixtures = args.fixtures.resolve() if args.fixtures else root / 'published'
        if not args.fixtures:
            for name, project, version in [('agent-0.7.0', 'agent', '0.7.0'), ('agent-0.7.1', 'agent', '0.7.1'), ('updater', 'updater', '0.7.0'), ('server', 'server', '0.7.0')]:
                run(['dotnet', 'publish', str(REPO / f'apps/{project}/Skillhold.{project.title()}.csproj'), '-c', 'Release', '--no-restore', '-p:OpenApiGenerateDocumentsOnBuild=false', '-p:Version=' + version, '-o', str(fixtures / name)])
        install, config, data = (root / name for name in ('install', 'config', 'data'))
        state = data / 'state'
        for path in (install / 'releases', config, state):
            path.mkdir(parents=True)
        shutil.copytree(fixtures / 'agent-0.7.0', install / 'releases/0.7.0/bin')
        (install / 'current').symlink_to(install / 'releases/0.7.0', target_is_directory=True)
        shutil.copytree(fixtures / 'updater', install / 'updater')
        certificates = root / 'certificates'
        certificates.mkdir()
        cert, tls_key, release_key, public_key = (certificates / name for name in ('tls.crt', 'tls.key', 'release.key', 'release.pem'))
        run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', str(tls_key), '-out', str(cert), '-days', '1', '-subj', '/CN=localhost', '-addext', 'subjectAltName=IP:127.0.0.1', '-addext', 'basicConstraints=critical,CA:TRUE'])
        run(['openssl', 'genpkey', '-algorithm', 'RSA', '-pkeyopt', 'rsa_keygen_bits:3072', '-out', str(release_key)])
        run(['openssl', 'pkey', '-in', str(release_key), '-pubout', '-out', str(public_key)])
        catalog = root / 'catalog'
        catalog.mkdir()
        artifacts = root / 'artifacts'
        artifacts.mkdir()
        transfer_hook = [None]
        truncate_transfer = [False]

        class Handler(http.server.SimpleHTTPRequestHandler):
            def __init__(self, *arguments, **kwargs):
                super().__init__(*arguments, directory=str(artifacts), **kwargs)

            def do_GET(self):
                # Like GitHub Releases, answer the release address with a redirect to a signed link.
                if not self.path.startswith('/signed/'):
                    self.send_response(302)
                    self.send_header('Location', f'https://{self.headers["Host"]}/signed{self.path}?signature=synthetic')
                    self.send_header('Content-Length', '0')
                    self.end_headers()
                    return
                self.path = self.path.removeprefix('/signed').partition('?')[0]
                super().do_GET()

            def copyfile(self, source, output):
                if truncate_transfer[0] and self.path.endswith('.tar.gz'):
                    truncate_transfer[0] = False
                    output.write(source.read(200))
                    self.close_connection = True
                    return
                hook = transfer_hook[0]
                if hook is not None and self.path.endswith('.tar.gz'):
                    transfer_hook[0] = None
                    hook()
                    time.sleep(2)
                shutil.copyfileobj(source, output)

            def log_message(self, *_):
                pass

        host = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(cert, tls_key)
        host.socket = context.wrap_socket(host.socket, server_side=True)
        threading.Thread(target=host.serve_forever, daemon=True).start()
        origin = f'https://127.0.0.1:{host.server_port}/'
        api_url = f'http://127.0.0.1:{free_port()}'
        secret, password = uuid.uuid4().hex * 2, 'Fixture-' + uuid.uuid4().hex
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', Authority__BootstrapSecret=secret,
                   Authority__AllowInsecureCookies='true', Authority__DatabasePath=str(root / 'authority.sqlite3'),
                   Library__StoreRoot=str(root / 'store'),
                   Skillhold__Updates__CatalogRoot=str(catalog), Skillhold__Updates__PublicKeyPath=str(public_key),
                   Skillhold__Updates__ReleaseOrigin=origin, Skillhold__Updates__AllowDevelopment='true',
                   SSL_CERT_FILE=str(cert), SKILLHOLD_TARGET_HOME=str(root / 'target-home'),
                   DOTNET_ROOT=str(Path(shutil.which('dotnet')).resolve().parent))
        (root / 'target-home').mkdir()
        api = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        csrf = None

        def request(path, body=None):
            headers = {'Content-Type': 'application/json'}
            if csrf:
                headers['X-CSRF-Token'] = csrf
            if path == '/api/setup':
                headers['X-Skillhold-Bootstrap'] = secret
            with api.open(urllib.request.Request(api_url + path, None if body is None else json.dumps(body).encode(), headers), timeout=10) as response:
                payload = response.read()
                return json.loads(payload) if payload else None

        def launch(argv, name):
            log = (root / (name + '.log')).open('ab')
            logs.append(log)
            process = subprocess.Popen(argv, env=env, cwd=root, stdout=log, stderr=subprocess.STDOUT)
            processes.append(process)
            return process

        def start_server():
            server = launch([str(fixtures / 'server/Skillhold.Server'), '--urls', api_url, '--contentRoot', str(fixtures / 'server')], 'server')
            wait(lambda: request('/api/setup/status'), 'server startup')
            return server

        server = start_server()
        csrf = request('/api/setup', {'bootstrapSecret': secret, 'password': password})['csrfToken']
        installation = dict(installRoot=str(install), configRoot=str(config), dataRoot=str(data), stateRoot=str(state), releaseOrigin=origin,
                            publicKeyPath=str(public_key), helperPath=str(install / 'updater/Skillhold.Updater'), currentVersion='0.7.0',
                            lifecycle='process', fixtureMode=True, healthTimeoutSeconds=8)
        write(config / 'update-config.json', installation)
        agent = install / 'current/bin/Skillhold.Agent'
        assert subprocess.check_output([str(agent), '--version'], env=env, text=True).strip().endswith('0.7.0')
        pairing = launch([str(agent), 'pair', '--server', api_url, '--allow-http', '--name', 'Synthetic update fixture', '--config-root', str(config), '--data-root', str(data)], 'pair')
        pending = wait(lambda: request('/api/devices')['pairings'], 'pairing')[0]
        request('/api/pairings/' + pending['pairingId'] + '/approve', {})
        assert pairing.wait(timeout=20) == 0
        identity = (config / 'device.json').read_bytes()
        device_id = request('/api/devices')['devices'][0]['deviceId']
        local = data / 'local-only/fixture/SKILL.md'
        local.parent.mkdir(parents=True)
        local.write_text('Synthetic local-only content preserved across update.\n')
        agent_args = ['run', '--config-root', str(config), '--data-root', str(data)]
        background = launch([str(agent)] + agent_args, 'agent')
        wait(lambda: 'remote-updates-v1' in request('/api/devices')['devices'][0]['capabilities'], 'remote update heartbeat')
        skill = request('/api/library/skills', {'operationId': str(uuid.uuid4()), 'name': 'Synthetic pending edit', 'files': [{'relativePath': 'SKILL.md', 'contentBase64': base64.b64encode(b'Original synthetic fixture\n').decode()}]})
        shared = wait(lambda: list((root / 'target-home' / '.agents' / 'skills').rglob('SKILL.md')), 'installed skill download')[0]
        edited = b'Outstanding synthetic offline edit survives process replacement.\n'

        def publish(version, broken=False, tampered=False, state_schema=1):
            package = artifacts / version
            package.mkdir()
            tree = root / ('package-' + version)
            if broken:
                (tree / 'bin').mkdir(parents=True)
                binary = tree / 'bin/Skillhold.Agent'
                binary.write_text('invalid executable fixture' if broken == 'invalid' else '#!/bin/sh\nexit 42\n')
                binary.chmod(0o755)
            else:
                shutil.copytree(fixtures / 'agent-0.7.1', tree / 'bin')
                shutil.copytree(fixtures / 'updater', tree / 'bin/updater')
                (tree / 'bin/updater/release.txt').write_text(version)
            write(tree / 'version.json', {'version': version, 'protocol': 1, 'component': 'client', 'clientStateSchema': state_schema, 'rollbackReadableSchema': state_schema})
            archive = package / 'fixture-linux-x64.tar.gz'
            with tarfile.open(archive, 'w:gz') as output:
                # File-only tar avoids archive roots, links and implicit directory duplication.
                for file in sorted(tree.rglob('*')):
                    if file.is_file():
                        output.add(file, arcname=str(file.relative_to(tree)), recursive=False)
            manifest = dict(schemaVersion=1, version=version, publishedAt='2026-10-07T00:00:00Z', protocol={'minimum': 1, 'maximum': 1}, trust='development',
                            artifacts=[dict(component='client', platform='linux', architecture='x64', fileName=archive.name, sha256=hashlib.sha256(archive.read_bytes()).hexdigest(), sizeBytes=archive.stat().st_size)])
            directory = catalog / version
            directory.mkdir()
            write(directory / 'release.json', manifest)
            signature = subprocess.check_output(['openssl', 'dgst', '-sha256', '-sign', str(release_key), '-sigopt', 'rsa_padding_mode:pss', '-sigopt', 'rsa_pss_saltlen:digest', str(directory / 'release.json')])
            (directory / 'release.sig').write_text(base64.b64encode(signature).decode())
            if tampered:
                payload = bytearray(archive.read_bytes())
                payload[len(payload) // 2] ^= 1
                archive.write_bytes(payload)
            release = next(item for item in request('/api/releases')['releases'] if item['version'] == version)
            return release['releaseId']

        def create(release):
            body = {'operationId': str(uuid.uuid4()), 'releaseId': release, 'deviceIds': [device_id]}
            job = request('/api/updates', body)['jobs'][0]
            assert request('/api/updates', body)['jobs'][0]['jobId'] == job['jobId']
            return job

        def job_state(job, expected):
            return next((item for item in request('/api/updates')['jobs'] if item['jobId'] == job['jobId'] and item['state'] == expected), None)

        def health(version):
            value = read(state / 'update-health.json')
            if value['version'] != version:
                return None
            os.kill(value['processId'], 0)
            return value

        release = publish('0.7.1')

        def disconnect_and_edit():
            server.terminate()
            server.wait(timeout=15)
            shared.write_bytes(edited)

        transfer_hook[0] = disconnect_and_edit
        success = create(release)
        wait(lambda: read(state / 'update-journal.json')['state'] == 'healthy', 'offline local update health', 120)
        healthy = wait(lambda: health('0.7.1'), 'actual new process alive')
        assert healthy['processId'] != background.pid
        assert (install / 'current').resolve().name == '0.7.1'
        assert (config / 'device.json').read_bytes() == identity and local.exists() and shared.read_bytes() == edited
        assert (state / 'sync.sqlite3').exists()
        def pending_outbox():
            with sqlite3.connect(state / 'sync.sqlite3') as database:
                return database.execute("SELECT COUNT(*) FROM local_outbox WHERE state IN ('Pending','InFlight','Failed')").fetchone()[0]
        wait(pending_outbox, 'durable offline outbox survives replacement', 15)
        server = start_server()
        wait(lambda: job_state(success, 'healthy'), 'server acknowledgement after reconnect', 120)
        def canonical_edit():
            with api.open(api_url + '/api/library/skills/' + skill['skillId'] + '/files/SKILL.md') as response:
                return response.read() == edited
        wait(canonical_edit, 'retained outbox edit published after reconnect')
        assert shared.read_bytes() == edited
        # Every later scenario in this check therefore runs with the updater delivered by 0.7.1.
        wait(lambda: read_text(install / 'updater/release.txt') == '0.7.1', 'updater replaced by the new release')
        wait(lambda: not (install / 'updater.next').exists(), 'old updater removed')
        print('PASS actual v1 -> v2 replacement, offline health/reconnect, duplicate delivery, identity/local edit preservation')

        broken_release = publish('0.7.2', broken=True)
        failure = create(broken_release)
        wait(lambda: job_state(failure, 'rolled-back'), 'failed start rollback', 120)
        wait(lambda: health('0.7.1'), 'rollback old process alive')
        assert (install / 'current').resolve().name == '0.7.1'
        assert (config / 'device.json').read_bytes() == identity and shared.read_bytes() == edited
        print('PASS failed replacement rolls back to actual healthy previous process')

        tampered_release = publish('0.7.3', broken=True, tampered=True)
        previous_pid = health('0.7.1')['processId']
        tampered = create(tampered_release)
        wait(lambda: job_state(tampered, 'failed'), 'tampered artifact rejection', 90)
        os.kill(previous_pid, 0)
        assert (install / 'current').resolve().name == '0.7.1'
        print('PASS tampered artifact rejected before stopping the running process')

        os.kill(previous_pid, signal.SIGTERM)
        wait(lambda: not any(b'Skillhold.Agent' in arg for _, args in owned_processes(root) for arg in args), 'offline agent stop')
        cancelled = create(broken_release)
        request('/api/updates/' + cancelled['jobId'] + '/cancel', {})
        launch([str(agent)] + agent_args, 'agent-resumed')
        time.sleep(5)
        assert job_state(cancelled, 'cancelled')
        assert (install / 'current').resolve().name == '0.7.1'
        print('PASS offline queued cancellation remains cancelled after client reconnect')

        for paused_state, version in [('restarting', '0.7.4'), ('rolling-back', '0.7.5')]:
            updated = read(config / 'update-config.json')
            updated['fixturePauseState'] = paused_state
            write(config / 'update-config.json', updated)
            # Restart the enrolled process so it reads the fixture pause setting.
            for pid, arguments in list(owned_processes(root)):
                if any(b'Skillhold.Agent' in arg for arg in arguments):
                    os.kill(pid, signal.SIGTERM)
            wait(lambda: not any(b'Skillhold.Agent' in arg for _, arguments in owned_processes(root) for arg in arguments), 'fixture agent restart')
            launch([str(install / 'releases/0.7.1/bin/Skillhold.Agent')] + agent_args, 'agent-interruption-' + paused_state)
            interrupted = create(publish(version, broken=True))
            marker = state / ('fixture-paused-' + paused_state)
            wait(lambda: marker.exists() and marker.read_text() == interrupted['jobId'].replace('-', ''), 'helper interruption at ' + paused_state, 120)
            helpers = [(pid, arguments) for pid, arguments in owned_processes(root) if any(b'Skillhold.Updater' in arg for arg in arguments)]
            assert len(helpers) == 1
            os.kill(helpers[0][0], signal.SIGKILL)
            wait(lambda: not any(b'Skillhold.Updater' in arg for _, arguments in owned_processes(root) for arg in arguments), 'helper killed')
            (state / ('fixture-continue-' + paused_state)).touch()
            # The known-good enrolled executable recovers durable state even if the current failed binary cannot start.
            launch([str(install / 'releases/0.7.1/bin/Skillhold.Agent')] + agent_args, 'agent-recovery-' + paused_state)
            wait(lambda: job_state(interrupted, 'rolled-back'), 'durable helper recovery at ' + paused_state, 120)
            wait(lambda: health('0.7.1'), 'recovered actual background process')
            assert (config / 'device.json').read_bytes() == identity and shared.read_bytes() == edited and local.exists()
            print('PASS killed helper at ' + paused_state + ' resumes and restores actual healthy previous process')

        updated = read(config / 'update-config.json')
        updated['fixturePauseState'] = None
        write(config / 'update-config.json', updated)
        invalid = create(publish('0.7.6', broken='invalid'))
        wait(lambda: job_state(invalid, 'rolled-back'), 'invalid executable rollback', 120)
        wait(lambda: health('0.7.1'), 'actual process restored after OS rejected executable')
        print('PASS OS executable-start error rolls back to the healthy previous process')

        previous_pid = health('0.7.1')['processId']
        rejected = create(publish('0.7.7', broken=True, state_schema=2))
        wait(lambda: job_state(rejected, 'failed'), 'state compatibility rejection', 90)
        os.kill(previous_pid, 0)
        assert shared.read_bytes() == edited and (config / 'device.json').read_bytes() == identity
        print('PASS incompatible state schema preserves running client and outstanding edit')

        # Only a complete second download gets the broken release as far as starting and rolling back.
        release = publish('0.7.8', broken=True)
        truncate_transfer[0] = True
        interrupted = create(release)
        wait(lambda: job_state(interrupted, 'rolled-back'), 'recovery from an interrupted download', 120)
        assert not truncate_transfer[0]
        wait(lambda: health('0.7.1'), 'background process after the interrupted download')
        assert shared.read_bytes() == edited and (config / 'device.json').read_bytes() == identity
        print('PASS interrupted download is retried and preserves the outstanding edit')

        print('Linux client update acceptance passed; native systemd/Windows remain separate checks.')
    finally:
        if host:
            host.shutdown()
            host.server_close()
        for pid, _ in list(owned_processes(root)):
            try:
                os.kill(pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
        for process in processes:
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
        for pid, _ in list(owned_processes(root)):
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        for log in logs:
            log.close()
        if temporary:
            temporary.cleanup()


if __name__ == '__main__':
    main()
