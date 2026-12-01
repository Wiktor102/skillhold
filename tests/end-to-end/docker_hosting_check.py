#!/usr/bin/env python3
"""Exercise the production Compose stack on disposable volumes and loopback TLS."""

import argparse
import base64
from contextlib import contextmanager
from http.client import HTTPSConnection
from http.cookiejar import CookieJar
import json
import os
from pathlib import Path
import re
import secrets
import socket
import ssl
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import (
    build_opener, HTTPCookieProcessor, HTTPSHandler, ProxyHandler, Request,
)
import uuid

REPO = Path(__file__).resolve().parents[2]
DEPLOY = REPO / 'deploy'
DATA = '/var/lib/skillhold'
BOOTSTRAP = '/run/secrets/skillhold-bootstrap'


def run(*command, timeout=60):
    return subprocess.run(command, cwd=REPO, check=True, text=True, timeout=timeout,
                          stdout=subprocess.PIPE).stdout.strip()


def create_tls(root):
    tls = root / 'tls'
    tls.mkdir()
    ca = ['-CA', str(root / 'ca.crt'), '-CAkey', str(root / 'ca.key')]
    options = dict(cwd=root, check=True, timeout=30, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    subprocess.run(['openssl', 'req', '-new', '-x509', '-nodes', '-days', '2',
                    '-newkey', 'rsa:2048', '-subj', '/CN=Skillhold fixture CA',
                    '-keyout', 'ca.key', '-out', 'ca.crt',
                    '-addext', 'basicConstraints=critical,CA:TRUE',
                    '-addext', 'keyUsage=critical,keyCertSign,cRLSign'], **options)
    subprocess.run(['openssl', 'req', '-new', '-nodes', '-newkey', 'rsa:2048',
                    '-subj', '/CN=localhost', '-keyout', str(tls / 'privkey.pem'),
                    '-out', 'leaf.csr'], **options)
    (root / 'tls-extensions.conf').write_text(
        'basicConstraints=critical,CA:FALSE\n'
        'keyUsage=critical,digitalSignature,keyEncipherment\n'
        'extendedKeyUsage=serverAuth\n'
        'subjectAltName=DNS:localhost,IP:127.0.0.1\n')
    subprocess.run(['openssl', 'x509', '-req', '-in', 'leaf.csr', '-days', '2', *ca,
                    '-CAcreateserial', '-extfile', 'tls-extensions.conf',
                    '-out', str(tls / 'fullchain.pem')], **options)
    (tls / 'privkey.pem').chmod(0o600)


class DockerFixture:
    def __init__(self, root, image):
        self.root = root
        self.image = image
        self.project = 'skillhold-test-' + uuid.uuid4().hex[:12]
        self.volume = self.project + '_data'
        self.ca = root / 'ca.crt'
        self.secret_file = root / 'bootstrap'
        self.bootstrap_secret = secrets.token_urlsafe(32)
        self.password = secrets.token_urlsafe(32)
        self.csrf = None
        self.env_file = root / 'compose.env'
        with socket.socket() as sock:
            sock.bind(('127.0.0.1', 0))
            self.port = sock.getsockname()[1]
        self.url = f'https://127.0.0.1:{self.port}'
        subnet = f'10.253.{secrets.randbelow(254) + 1}'
        self.settings = {
            'SKILLHOLD_IMAGE': image,
            'SKILLHOLD_PUBLIC_URL': self.url,
            'SKILLHOLD_ALLOWED_HOST': '127.0.0.1',
            'SKILLHOLD_HTTPS_BIND': '127.0.0.1',
            'SKILLHOLD_HTTPS_PORT': str(self.port),
            'SKILLHOLD_TLS_DIR': str(root / 'tls'),
            'SKILLHOLD_NGINX_CONFIG': str(root / 'nginx.conf'),
            'SKILLHOLD_PROXY_SUBNET': subnet + '.0/24',
            'SKILLHOLD_PROXY_IP': subnet + '.2',
            'SKILLHOLD_SERVER_IP': subnet + '.3',
            'SKILLHOLD_BOOTSTRAP_FILE': str(self.secret_file),
        }
        self.env_file.write_text(''.join(f'{key}={value}\n' for key, value in self.settings.items()))
        self.env_file.chmod(0o600)
        (root / 'nginx.conf').write_text(
            (DEPLOY / 'nginx.conf').read_text().replace('skillhold.example.invalid', '127.0.0.1'))
        create_tls(root)
        self.tls = ssl.create_default_context(cafile=str(self.ca))
        self.cookies = CookieJar()
        self.opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(self.cookies),
                                   HTTPSHandler(context=self.tls))

    def compose(self, *args, setup=False, timeout=120, merge_output=False):
        command = ['docker', 'compose', '--project-name', self.project,
                   '--env-file', str(self.env_file), '-f', str(DEPLOY / 'compose.yaml')]
        if setup:
            command.extend(['-f', str(DEPLOY / 'compose.setup.yaml')])
        # The fixture values must win over any exported deployment settings.
        environment = {name: value for name, value in os.environ.items() if name not in self.settings}
        return subprocess.run([*command, *args], cwd=REPO, env=environment, check=True,
                              text=True, timeout=timeout, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT if merge_output else None).stdout.strip()

    def container(self, service='server'):
        return self.compose('ps', '--all', '--quiet', service)

    def inspect(self, service='server'):
        return json.loads(run('docker', 'inspect', self.container(service)))[0]

    def exec(self, *args):
        return self.compose('exec', '-T', 'server', *args)

    def request(self, path, body=None, *, status=200, headers=None, raw=False):
        request_headers = {}
        if body is not None:
            request_headers['Content-Type'] = 'application/json'
        if self.csrf:
            request_headers['X-CSRF-Token'] = self.csrf
        request_headers.update(headers or {})
        request = Request(self.url + path, data=None if body is None else json.dumps(body).encode(),
                          headers=request_headers)
        try:
            response = self.opener.open(request, timeout=5)
        except HTTPError as error:
            response = error
        with response:
            expected = (status,) if isinstance(status, int) else status
            assert response.code in expected, f'{path} returned {response.code}; expected {expected}'
            data = response.read()
            return (data if raw else json.loads(data) if data else None), response.headers

    def ready(self):
        container = self.container()
        deadline = time.monotonic() + 55
        last_error = None
        while time.monotonic() < deadline:
            status, health = run('docker', 'inspect', '--format',
                                 '{{.State.Status}} {{.State.Health.Status}}', container).split()
            if status in ('exited', 'dead', 'restarting') or health == 'unhealthy':
                raise RuntimeError(f'Server entered {status}/{health} before readiness')
            if health == 'healthy':
                try:
                    return self.request('/api/auth/setup')[0]
                except (URLError, AssertionError) as error:
                    last_error = error
            time.sleep(.5)
        raise RuntimeError('Timed out waiting for Docker health and the TLS route') from last_error

    def up(self, *, setup=False, recreate=False):
        args = ['up', '-d', '--no-build']
        if recreate:
            args.append('--force-recreate')
        self.compose(*args, setup=setup, timeout=180)
        return self.ready()

    def write_bootstrap_file(self):
        self.secret_file.write_text(self.bootstrap_secret + '\n')
        self.secret_file.chmod(0o600)
        # Change the owner through the Docker engine to support mapped container UIDs.
        run('docker', 'run', '--rm', '--network', 'none', '--user', '0:0',
            '--mount', f'type=bind,source={self.secret_file},target={BOOTSTRAP}',
            '--entrypoint', 'sh', self.image, '-ec', 'chown 1654:1654 "$1" && chmod 0400 "$1"',
            'sh', BOOTSTRAP)

    def setup(self):
        response, headers = self.request('/api/setup', self.setup_body,
                                         headers={'X-Skillhold-Bootstrap': self.bootstrap_secret})
        self.csrf = response['csrfToken']
        return headers

    @property
    def setup_body(self):
        return {'bootstrapSecret': self.bootstrap_secret, 'password': self.password}

    def login(self):
        response, headers = self.request('/api/auth/login', {'password': self.password})
        self.csrf = response['csrfToken']
        assert response['isAuthenticated'] and self.csrf
        return headers


@contextmanager
def docker_fixture(image):
    run('docker', 'image', 'inspect', '--format', '{{.Id}}', image)
    with tempfile.TemporaryDirectory(prefix='skillhold-docker-') as name:
        fixture = DockerFixture(Path(name), image)
        try:
            yield fixture
        finally:
            fixture.compose('down', '--volumes', '--remove-orphans')


def check_deployment(fixture):
    server = fixture.inspect()
    assert not server['HostConfig']['PortBindings'], 'Server HTTP must stay on the Compose network'
    assert server['Config']['User'].split(':')[0] == '1654'
    assert fixture.exec('id', '-u') == '1654'
    assert fixture.exec('id', '-g') == '1654'
    data_mounts = [mount for mount in server['Mounts'] if mount['Destination'] == DATA]
    assert len(data_mounts) == 1 and data_mounts[0]['Type'] == 'volume'
    assert data_mounts[0]['Name'] == fixture.volume and data_mounts[0]['RW']
    for path in ('', '/authority.sqlite3', '/library', '/library-store', '/library-store/staging'):
        assert fixture.exec('stat', '-c', '%u:%g', DATA + path) == '1654:1654', path
    assert fixture.inspect('proxy')['NetworkSettings']['Ports']['443/tcp'] == [
        {'HostIp': '127.0.0.1', 'HostPort': str(fixture.port)}]

    healthcheck = server['Config']['Healthcheck']['Test']
    assert healthcheck[0] == 'CMD' and 'http://127.0.0.1:8080/health/ready' in healthcheck
    assert fixture.exec(*healthcheck[1:]) == ''
    probe = healthcheck[1]
    address, = (network['IPAddress'] for network in server['NetworkSettings']['Networks'].values())
    for path, peer, status in (('/health/ready', address, 404), ('/api/bootstrap', '127.0.0.1', 400)):
        output = fixture.exec('sh', '-ec', '"$@" 2>&1 || true', 'sh', probe, '-S', '-T', '3', '-O', '/dev/null',
                              '--header', 'Host: 127.0.0.1', '--header', 'X-Forwarded-Proto: https',
                              f'http://{peer}:8080{path}')
        assert re.search(rf'HTTP/\d\.\d {status}\b', output), f'Unexpected direct HTTP response for {path}'
    fixture.request('/health/ready', status=404, raw=True)
    fixture.request('/', headers={'Host': 'other.invalid'}, status=421, raw=True)

    bootstrap, _ = fixture.request('/api/bootstrap', headers={'X-Forwarded-Proto': 'http'})
    assert bootstrap['publicUrl'] == fixture.url and not bootstrap['isDevelopment']
    labels = server['Config']['Labels']
    assert labels['org.opencontainers.image.version'] == bootstrap['serverVersion']
    assert re.fullmatch(r'[0-9a-f]{40}', labels['org.opencontainers.image.revision'])
    dashboard, _ = fixture.request('/', raw=True)
    script = re.search(rb'src="(/assets/[^"\s]+\.js)"', dashboard)
    assert b'<div id="root"></div>' in dashboard and script
    bundle, headers = fixture.request(script.group(1).decode(), raw=True)
    assert 'javascript' in headers['Content-Type'] and bundle
    fixture.request('/api/development/packages', status=404, raw=True)
    fixture.exec('sh', '-ec', '! command -v node && ! command -v pnpm && ! command -v skillhold')


def check_bootstrap(fixture):
    fixture.request('/api/setup', fixture.setup_body,
                    headers={'X-Skillhold-Bootstrap': fixture.bootstrap_secret}, status=401)
    print('PASS dashboard, trusted TLS, production bootstrap, private HTTP and named volume', flush=True)

    fixture.write_bootstrap_file()
    assert fixture.up(setup=True, recreate=True)['isConfigured'] is False
    server = fixture.inspect()
    mounts = [mount for mount in server['Mounts'] if mount['Destination'] == BOOTSTRAP]
    assert len(mounts) == 1 and mounts[0]['Type'] == 'bind' and not mounts[0]['RW']
    assert fixture.exec('stat', '-c', '%u:%g %a', BOOTSTRAP) == '1654:1654 400'
    assert all(fixture.bootstrap_secret not in entry for entry in server['Config']['Env'])
    fixture.request('/api/setup', fixture.setup_body, status=401)
    fixture.request('/api/setup', fixture.setup_body,
                    headers={'X-Skillhold-Bootstrap': 'wrong-fixture-header'}, status=401)
    headers = fixture.setup()
    cookie = headers['Set-Cookie'].lower()
    assert cookie.startswith('__host-') and '; secure' in cookie and '; httponly' in cookie
    assert '; samesite=strict' in cookie and '; path=/' in cookie
    assert fixture.request('/api/auth/session')[0]['isAuthenticated']
    fixture.request('/api/auth/logout', {}, status=204)
    assert not fixture.request('/api/auth/session')[0]['isAuthenticated']
    fixture.login()
    print('PASS controlled bootstrap, protected secret mount, secure session and login', flush=True)


def check_websocket(fixture):
    hub = '/hubs/dashboard'
    negotiation, _ = fixture.request(hub + '/negotiate?negotiateVersion=1', {})
    path = hub + '?' + urlencode({'id': negotiation['connectionToken']})
    request = Request(fixture.url + path)
    fixture.cookies.add_cookie_header(request)
    connection = HTTPSConnection('127.0.0.1', fixture.port, context=fixture.tls, timeout=5)
    try:
        connection.request('GET', path, headers={
            'Cookie': request.get_header('Cookie'),
            'Connection': 'Upgrade',
            'Upgrade': 'websocket',
            'Sec-WebSocket-Version': '13',
            'Sec-WebSocket-Key': base64.b64encode(secrets.token_bytes(16)).decode(),
        })
        with connection.getresponse() as response:
            assert response.status == 101 and response.getheader('Upgrade').lower() == 'websocket'
    finally:
        connection.close()
    print('PASS authenticated dashboard WebSocket upgrade through TLS proxy', flush=True)


def check_persistence(fixture):
    def revision_files(asset):
        return [{'relativePath': name, 'contentBase64': base64.b64encode(value).decode()}
                for name, value in {
                    'SKILL.md': b'---\nname: docker-fixture\ndescription: Synthetic Docker fixture\n---\n',
                    'asset.bin': asset,
                }.items()]

    name = 'docker-fixture'
    asset = b'\x00\x01\xff\x80\r\n'
    first, _ = fixture.request('/api/library/skills', {
        'name': name, 'operationId': str(uuid.uuid4()), 'files': revision_files(b'first'),
    })
    path = '/api/library/skills/' + first['skillId']
    second, _ = fixture.request(path + '/revisions', {
        'name': name, 'operationId': str(uuid.uuid4()), 'files': revision_files(asset),
        'expectedBaseRevisionId': first['revisionId'],
    })
    history, _ = fixture.request(path + '/history')
    assert {revision['revisionId'] for revision in history['revisions']} == {
        first['revisionId'], second['revisionId'],
    }

    def check_saved():
        fixture.login()
        assert fixture.request(path + '/history')[0] == history
        assert fixture.request(path + '/files/asset.bin', raw=True)[0] == asset

    container = fixture.container()
    fixture.compose('stop', 'server', setup=True)
    state = fixture.inspect()['State']
    assert state['Status'] == 'exited' and state['ExitCode'] == 0 and not state['OOMKilled']
    logs = subprocess.run(['docker', 'logs', container], check=True, text=True, timeout=30,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT).stdout
    assert 'Application is shutting down' in logs
    assert fixture.bootstrap_secret not in logs and fixture.password not in logs
    fixture.request('/api/auth/setup', status=(502, 504), raw=True)

    fixture.compose('start', 'server', setup=True)
    assert fixture.ready()['isConfigured']
    assert fixture.container() == container
    check_saved()

    proxy = fixture.container('proxy')
    fixture.compose('up', '-d', '--no-build', '--force-recreate', 'server')
    assert fixture.ready()['isConfigured']
    assert fixture.container() != container and fixture.container('proxy') == proxy
    assert not any(mount['Destination'] == BOOTSTRAP for mount in fixture.inspect()['Mounts'])
    fixture.secret_file.unlink()
    check_saved()
    fixture.request('/api/setup', fixture.setup_body,
                    headers={'X-Skillhold-Bootstrap': fixture.bootstrap_secret}, status=409)
    print('PASS graceful stop, restart and recreation without the setup mount; account, history and bytes persist',
          flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True, help='Local Skillhold server image built from this checkout')
    args = parser.parse_args()
    with docker_fixture(args.image) as fixture:
        assert fixture.up()['isConfigured'] is False
        check_deployment(fixture)
        check_bootstrap(fixture)
        check_websocket(fixture)
        check_persistence(fixture)


if __name__ == '__main__':
    main()
