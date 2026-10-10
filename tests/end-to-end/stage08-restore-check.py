#!/usr/bin/env python3
"""Stopped real-server backup and fresh-instance restore in disposable storage.

Uses built Release DLLs, HTTP enrollment and mutations. Exercises a credential
that existed at backup time, not stale-cursor client synchronization after rollback.
"""
import base64
import http.cookiejar
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import uuid

REPO = Path(__file__).resolve().parents[2]
DOTNET = os.environ.get('DOTNET_HOST_PATH') or shutil.which('dotnet')


def operation(**values):
    return dict(operationId=str(uuid.uuid4()), **values)


def files(markdown, binary):
    return [dict(relativePath=name, contentBase64=base64.b64encode(content).decode())
            for name, content in {'SKILL.md': markdown, 'assets/synthetic.bin': binary,
                                  'references/empty.txt': b''}.items()]


def main():
    if not DOTNET:
        raise RuntimeError('Built Release server and dotnet are required')
    dll = REPO / 'apps/server/bin/Release/net10.0/Skillhold.Server.dll'
    if not dll.is_file():
        raise RuntimeError('Build Release server before running restore acceptance')
    processes, logs = [], []
    with tempfile.TemporaryDirectory(prefix='skillhold-restore-') as temporary:
        root = Path(temporary)
        root.chmod(0o700)
        original = root / 'original'
        original.mkdir()
        secret, password = uuid.uuid4().hex * 2, 'Synthetic-' + uuid.uuid4().hex
        csrf = None
        api = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        with socket.socket() as sock:
            sock.bind(('127.0.0.1', 0))
            url = 'http://127.0.0.1:' + str(sock.getsockname()[1])

        def request(path, body=None, bearer=None, raw=False):
            headers = {'Content-Type': 'application/json'}
            if csrf:
                headers['X-CSRF-Token'] = csrf
            if bearer:
                headers.update(Authorization='Bearer ' + bearer)
                headers['X-Skillhold-Protocol'] = '1'
            if path == '/api/setup':
                headers['X-Skillhold-Bootstrap'] = secret
            with api.open(urllib.request.Request(url + path, None if body is None else json.dumps(body).encode(), headers), timeout=15) as response:
                payload = response.read()
                return payload if raw else json.loads(payload) if payload else None

        def start(data, label):
            log = (root / (label + '.log')).open('wb')
            logs.append(log)
            env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', Authority__BootstrapSecret=secret,
                       Authority__AllowInsecureCookies='true', Authority__DatabasePath=str(data / 'authority.sqlite3'),
                       Library__StoreRoot=str(data / 'library-store'), Library__CanonicalRoot=str(data / 'library'))
            process = subprocess.Popen([DOTNET, str(dll), '--urls', url], cwd=REPO, env=env,
                                       stdout=log, stderr=subprocess.STDOUT)
            processes.append(process)
            deadline = time.monotonic() + 60
            while time.monotonic() < deadline:
                if process.poll() is not None:
                    raise RuntimeError('Fixture server exited during startup')
                try:
                    request('/api/setup/status')
                    return process
                except (OSError, ValueError):
                    time.sleep(.2)
            raise RuntimeError('Fixture server startup timed out')

        def stop(process):
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=15)

        def pair(label):
            pairing = request('/api/pairings', dict(name=label, platform='linux-x64' if os.name != 'nt' else 'windows-x64',
                agentVersion='0.7.0', protocol=dict(minimum=1, maximum=1, preferred=1), capabilities=['shared-library-sync-v1']))
            request('/api/pairings/' + pairing['pairingId'] + '/approve', {})
            return request('/api/pairings/' + pairing['pairingId'] + '/claim', {}, pairing['pendingSecret'])

        def cli(*arguments):
            subprocess.run([sys.executable, str(REPO / 'scripts/server-backup.py'), *map(str, arguments)], check=True)

        try:
            server = start(original, 'original-server')
            csrf = request('/api/setup', {'bootstrapSecret': secret, 'password': password})['csrfToken']
            device = pair('Synthetic backed-up device')
            first_bytes = b'---\nname: restore-fixture\ndescription: Synthetic recovery fixture\n---\nFirst\r\n'
            second_bytes = first_bytes.replace(b'First', b'Second')
            competing_bytes = first_bytes.replace(b'First', b'Competing')
            first_binary, second_binary = bytes([0, 1, 128, 255]), bytes([255, 0, 127, 254])
            create = operation(name='restore-fixture', files=files(first_bytes, first_binary))
            first = request('/api/library/skills', create)
            path = '/api/library/skills/' + first['skillId']
            second_request = operation(expectedBaseRevisionId=first['revisionId'], name='restore-fixture', files=files(second_bytes, second_binary))
            second = request(path + '/revisions', second_request)
            incoming_request = operation(expectedBaseRevisionId=first['revisionId'], name='restore-fixture', files=files(competing_bytes, first_binary))
            conflict_result = request(path + '/revisions', incoming_request)
            assert conflict_result['outcome'] == 'conflict'
            renamed = request(path + '/rename', operation(expectedBaseRevisionId=second['revisionId'], name='renamed-restore-fixture'))
            deletion_request = operation(expectedBaseRevisionId=renamed['revisionId'])
            deleted = request(path + '/delete', deletion_request)
            history = request(path + '/history')
            conflicts = request('/api/library/conflicts')
            skills = request('/api/library/skills?includeDeleted=true')
            incoming = next(item for item in conflicts['conflicts'] if item['conflictId'] == conflict_result['conflictId'])['incomingRevisionId']
            expected = {
                first['revisionId']: (first_bytes, first_binary),
                second['revisionId']: (second_bytes, second_binary),
                renamed['revisionId']: (second_bytes, second_binary),
                incoming: (competing_bytes, first_binary),
            }
            assert next(item for item in skills['skills'] if item['skillId'] == first['skillId'])['isDeleted']
            assert any(item['revisionId'] == deleted['revisionId'] and item['isTombstone'] for item in history['revisions'])
            stop(server)
            # Put synthetic recovery bytes outside the watched canonical tree.
            for suffix in ('-staging', '-projection-quarantine', '-delete-quarantine'):
                sibling = original / ('.library' + suffix)
                sibling.mkdir(exist_ok=True)
                (sibling / 'synthetic-preserved.bin').write_bytes(b'quarantined synthetic bytes\x00\xff')
            bundle, restored = root / 'bundle', root / 'restored'
            cli('backup', '--database', original / 'authority.sqlite3', '--store', original / 'library-store',
                '--canonical', original / 'library', '--destination', bundle, '--server-stopped')
            cli('verify', '--bundle', bundle)
            cli('restore', '--bundle', bundle, '--destination', restored)
            for suffix in ('-staging', '-projection-quarantine', '-delete-quarantine'):
                assert (restored / ('.library' + suffix) / 'synthetic-preserved.bin').read_bytes() == b'quarantined synthetic bytes\x00\xff'
            # Discard owner cookies to prove a fresh login against restored authority.
            api = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
            csrf = None
            server = start(restored, 'restored-server')
            csrf = request('/api/auth/login', {'password': password})['csrfToken']
            assert request(path + '/history') == history
            assert request('/api/library/conflicts') == conflicts
            assert request('/api/library/skills?includeDeleted=true') == skills
            for revision, (markdown, binary) in expected.items():
                assert request(path + '/files/SKILL.md?revisionId=' + revision, raw=True) == markdown
                assert request(path + '/files/assets/synthetic.bin?revisionId=' + revision, raw=True) == binary
                assert request(path + '/files/references/empty.txt?revisionId=' + revision, raw=True) == b''
            assert request('/api/library/skills', create) == first
            assert request(path + '/revisions', second_request) == second
            assert request(path + '/revisions', incoming_request) == conflict_result
            assert request(path + '/delete', deletion_request) == deleted
            assert request(path + '/history') == history
            assert request('/api/devices/me', bearer=device['credential'])['deviceId'] == device['deviceId']
            request('/api/devices/' + device['deviceId'] + '/revoke', {})
            try:
                request('/api/devices/me', bearer=device['credential'])
                raise AssertionError('Revoked historical enrollment retained authority')
            except urllib.error.HTTPError as error:
                assert error.code == 401
            fresh_device = pair('Synthetic fresh recovery enrollment')
            assert fresh_device['deviceId'] != device['deviceId']
            assert request('/api/devices/me', bearer=fresh_device['credential'])['deviceId'] == fresh_device['deviceId']
            print('PASS stopped SQLite/full Library backup, fresh server login, exact historical/conflict/tombstone bytes, operation replay and credential recovery', flush=True)
        finally:
            for process in reversed(processes):
                stop(process)
            for log in logs:
                log.close()


if __name__ == '__main__':
    main()
