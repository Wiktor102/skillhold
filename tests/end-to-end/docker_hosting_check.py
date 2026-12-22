#!/usr/bin/env python3
"""Check Compose hosting: owner setup, HTTPS proxy, recreation, backup and restore.

Usage: docker_hosting_check.py IMAGE. Uses disposable projects, volumes and TLS files.
"""
import base64
from http.client import HTTPSConnection
from http.cookiejar import CookieJar
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
from urllib.error import HTTPError
from urllib.request import build_opener, HTTPCookieProcessor, HTTPSHandler, ProxyHandler, Request
import uuid

REPO = Path(__file__).resolve().parents[2]
PYTHON_IMAGE = 'python:3.14-slim-bookworm@sha256:23c59390fc717bf09f9336908199a0ae75d9c4264bf296123f94ad772fea3b52'
HOST = 'skillhold.example.invalid'
DATA = '/var/lib/skillhold/data'
SECRET, PASSWORD = secrets.token_urlsafe(32), secrets.token_urlsafe(32)


def run(*command, check=True, **options):
    result = subprocess.run([str(part) for part in command], text=True, timeout=180,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, **options)
    if check and result.returncode:
        raise RuntimeError(f'{command[:4]} failed:\n{result.stdout}')
    return result.stdout.strip()


class Deployment:
    def __init__(self, root, image):
        self.directory = root / 'deploy'
        shutil.copytree(REPO / 'deploy', self.directory)
        (self.directory / 'tls').mkdir()
        certificate = self.directory / 'tls/fullchain.pem'
        run('openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '2', '-subj', '/CN=fixture',
            '-addext', 'subjectAltName=IP:127.0.0.1', '-addext', 'keyUsage=critical,digitalSignature,keyCertSign',
            '-keyout', self.directory / 'tls/privkey.pem', '-out', certificate)
        with socket.socket() as sock:
            sock.bind(('127.0.0.1', 0))
            self.port = sock.getsockname()[1]
        self.env = dict(os.environ, SKILLHOLD_IMAGE=image, SKILLHOLD_ALLOWED_HOST=HOST,
                        SKILLHOLD_HTTPS_BIND='127.0.0.1', SKILLHOLD_HTTPS_PORT=str(self.port),
                        SKILLHOLD_SUBNET=f'10.253.{secrets.randbelow(256)}',
                        SKILLHOLD_BOOTSTRAP_FILE=str(root / 'bootstrap'))
        self.new_project()
        self.tls = ssl.create_default_context(cafile=certificate)
        self.cookies, self.csrf = CookieJar(), None
        self.opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(self.cookies), HTTPSHandler(context=self.tls))

    def new_project(self):
        self.env['COMPOSE_PROJECT_NAME'] = 'skillhold-test-' + uuid.uuid4().hex[:12]

    def compose(self, *args, **options):
        return run('docker', 'compose', *args, cwd=self.directory, env=self.env, **options)

    def inspect(self):
        return json.loads(run('docker', 'inspect', self.compose('ps', '--all', '--quiet', 'server')))[0]

    def request(self, path, body=None, status=(200,), raw=False, **headers):
        headers = {'Host': HOST, 'Content-Type': 'application/json', 'X-CSRF-Token': self.csrf or '',
                   **{name.replace('_', '-'): value for name, value in headers.items()}}
        request = Request(f'https://127.0.0.1:{self.port}{path}', None if body is None else json.dumps(body).encode(), headers)
        try:
            response = self.opener.open(request, timeout=15)
        except HTTPError as error:
            response = error
        with response:
            content = response.read()
            assert response.status in status, f'{path} returned {response.status}, expected {status}'
            return content if raw else json.loads(content) if content else None

    def login(self):
        self.csrf = self.request('/api/auth/login', {'password': PASSWORD})['csrfToken']

    def backup_tool(self, backups, script):
        run('docker', 'run', '--rm', '--network', 'none',
            '--volumes-from', self.compose('ps', '--all', '--quiet', 'server'),
            '--mount', f'type=bind,source={backups},target=/backups',
            '--mount', f'type=bind,source={REPO}/scripts/server-backup.py,target=/backup.py,readonly',
            '--workdir', '/var/lib/skillhold', PYTHON_IMAGE, 'sh', '-ec', script)


def check_proxy(stack):
    assert stack.compose('exec', '-T', 'server', 'id', '-u') == '1654'
    assert stack.request('/', raw=True).count(b'<div id="root"></div>') == 1
    labels = stack.inspect()['Config']['Labels']
    assert stack.request('/api/bootstrap')['serverVersion'] == labels['org.opencontainers.image.version']
    stack.request('/', status=(400,), raw=True, Host='127.0.0.1')
    # The server must not trust forwarded HTTPS from a container other than nginx.
    direct = stack.compose('exec', '-T', 'server', 'wget', '-Y', 'off', '-T', '3', '-O', '/dev/null',
                           '--header', 'X-Forwarded-Proto: https', '--header', 'Host: ' + HOST,
                           'http://server:8080/api/bootstrap', check=False)
    assert ' 400 ' in direct, direct
    print('PASS dashboard over HTTPS; other hosts and direct HTTP refused', flush=True)


def check_setup(stack, secret_file):
    setup = {'bootstrapSecret': SECRET, 'password': PASSWORD}
    stack.request('/api/setup', setup, status=(401,), X_Skillhold_Bootstrap=SECRET)
    secret_file.write_text(SECRET + '\n')
    run('docker', 'run', '--rm', '--network', 'none', '--mount', f'type=bind,source={secret_file},target=/secret',
        PYTHON_IMAGE, 'sh', '-ec', 'chown 1654:1654 /secret; chmod 0400 /secret')
    stack.compose('-f', 'compose.yaml', '-f', 'compose.setup.yaml', 'up', '-d', '--wait')
    assert SECRET not in json.dumps(stack.inspect())
    stack.csrf = stack.request('/api/setup', setup, X_Skillhold_Bootstrap=SECRET)['csrfToken']
    assert all(cookie.name.startswith('__Host-') and cookie.secure for cookie in stack.cookies)

    stack.compose('up', '-d', '--wait', '--force-recreate', 'server')
    assert not [mount for mount in stack.inspect()['Mounts'] if mount['Type'] == 'bind']
    stack.login()
    print('PASS owner setup from a protected file, detached afterwards', flush=True)


def check_websocket(stack):
    token = stack.request('/hubs/dashboard/negotiate?negotiateVersion=1', {})['connectionToken']
    connection = HTTPSConnection('127.0.0.1', stack.port, context=stack.tls, timeout=10)
    connection.request('GET', '/hubs/dashboard?id=' + token, headers={
        'Host': HOST, 'Cookie': '; '.join(f'{cookie.name}={cookie.value}' for cookie in stack.cookies),
        'Connection': 'Upgrade', 'Upgrade': 'websocket', 'Sec-WebSocket-Version': '13',
        'Sec-WebSocket-Key': base64.b64encode(secrets.token_bytes(16)).decode()})
    assert connection.getresponse().status == 101
    connection.close()
    print('PASS dashboard WebSocket through nginx', flush=True)


def check_recovery(stack, backups):
    contents = {'SKILL.md': b'---\nname: docker-fixture\ndescription: Synthetic fixture\n---\n', 'asset.bin': b'\x00\xff\r\n'}
    skill = stack.request('/api/library/skills', {
        'name': 'docker-fixture', 'operationId': str(uuid.uuid4()),
        'files': [{'relativePath': name, 'contentBase64': base64.b64encode(value).decode()}
                  for name, value in contents.items()]})
    path = '/api/library/skills/' + skill['skillId']
    history = stack.request(path + '/history')

    def check_saved():
        assert stack.request(path + '/history') == history
        assert stack.request(path + '/files/asset.bin', raw=True) == contents['asset.bin']

    stack.compose('stop', 'server')
    assert stack.inspect()['State']['ExitCode'] == 0
    logs = stack.compose('logs', 'server')
    assert SECRET not in logs and PASSWORD not in logs
    stack.request('/', status=(502, 504), raw=True)
    stack.backup_tool(backups, f'''
        python /backup.py backup --server-stopped --database {DATA}/authority.sqlite3 \\
            --store {DATA}/library-store --destination /backups/bundle
        python /backup.py verify --bundle /backups/bundle
        chown -R {os.getuid()} /backups/bundle  # Lets an unprivileged runner clean up.''')
    stack.compose('up', '-d', '--wait', '--force-recreate', 'server')
    check_saved()
    print('PASS graceful stop, offline backup and recreation keep the session, history and bytes', flush=True)

    original = stack.env['COMPOSE_PROJECT_NAME']
    stack.compose('down')
    stack.new_project()
    try:
        stack.compose('create', 'server')
        stack.backup_tool(backups, '''
            python /backup.py restore --bundle /backups/bundle --destination restoring
            python -m sqlite3 restoring/authority.sqlite3 "DELETE FROM browser_sessions"
            python -m sqlite3 restoring/authority.sqlite3 "DELETE FROM pending_pairings"
            chown -R 1654:1654 restoring
            mv -T restoring data''')
        stack.compose('up', '-d', '--wait')
        assert not stack.request('/api/auth/session')['isAuthenticated']
        stack.login()
        check_saved()
    finally:
        stack.compose('down', '--volumes')
        stack.env['COMPOSE_PROJECT_NAME'] = original
    print('PASS restore into a fresh volume signs out old sessions and keeps the library', flush=True)


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    with tempfile.TemporaryDirectory(prefix='skillhold-docker-') as name:
        root = Path(name)
        (root / 'backups').mkdir(mode=0o700)
        stack = Deployment(root, sys.argv[1])
        try:
            stack.compose('up', '-d', '--wait')
            check_proxy(stack)
            check_setup(stack, root / 'bootstrap')
            check_websocket(stack)
            check_recovery(stack, root / 'backups')
        except BaseException:
            print(stack.compose('logs', '--tail', '40', check=False), file=sys.stderr)
            raise
        finally:
            stack.compose('down', '--volumes')


if __name__ == '__main__':
    main()
