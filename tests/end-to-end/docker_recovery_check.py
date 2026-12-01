#!/usr/bin/env python3
"""Exercise a real Linux companion, schema upgrade and historical Compose restore."""

import argparse
import base64
from contextlib import closing, contextmanager
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import time
import uuid

from docker_hosting_check import REPO, docker_fixture, run

PYTHON_IMAGE = 'python:3.14-slim-bookworm'
NAME = 'docker-recovery-fixture'
ASSET = b'\x00\x80\xff\r\n'
ORIGINAL = b'---\nname: docker-recovery-fixture\ndescription: Synthetic recovery fixture\n---\nInitial\r\n'
UPDATED = ORIGINAL.replace(b'Initial', b'Synced edit')
PENDING = ORIGINAL.replace(b'Initial', b'Pending during the outage')
SIBLINGS = ('.library-staging', '.library-projection-quarantine', '.library-delete-quarantine')


def wait(predicate, description, timeout=90):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = predicate()
            if result:
                return result
        except (FileNotFoundError, sqlite3.OperationalError):
            pass
        time.sleep(.25)
    raise RuntimeError(f'Timed out waiting for {description}')


def files(markdown):
    return [{'relativePath': name, 'contentBase64': base64.b64encode(value).decode()}
            for name, value in {'SKILL.md': markdown, 'asset.bin': ASSET, 'empty.txt': b''}.items()]


def mutation(**fields):
    return dict(operationId=str(uuid.uuid4()), **fields)


class Companion:
    def __init__(self, executable, root, fixture, name):
        self.executable = executable
        self.root = root
        self.fixture = fixture
        self.name = name
        self.config = root / 'config'
        self.data = root / 'data'
        self.home = root / 'home'
        self.config.mkdir(parents=True)
        (self.home / '.agents/skills').mkdir(parents=True)
        self.target = self.home / '.agents/skills' / NAME
        self.environment = dict(os.environ, SSL_CERT_FILE=str(fixture.ca),
                                SKILLHOLD_TARGET_HOME=str(self.home))
        (self.config / 'targets.json').write_text(json.dumps({'homeDirectory': str(self.home)}))

    @contextmanager
    def launch(self, *args):
        with (self.root / f'{args[0]}.log').open('ab') as log:
            process = subprocess.Popen([str(self.executable), *args, '--config-root', str(self.config),
                                        '--data-root', str(self.data)], env=self.environment,
                                       stdout=log, stderr=subprocess.STDOUT)
            try:
                yield process
            finally:
                if process.poll() is None:
                    process.terminate()
                    try:
                        process.wait(timeout=15)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait(timeout=10)
                        raise RuntimeError('Companion did not shut down after SIGTERM')

    def pair(self):
        with self.launch('pair', '--server', self.fixture.url, '--name', self.name) as process:
            def pairing():
                assert process.poll() is None, 'Companion exited before approval'
                devices, _ = self.fixture.request('/api/devices')
                return next((item for item in devices['pairings'] if item['name'] == self.name), None)

            pending = wait(pairing, 'native pairing challenge', timeout=35)
            self.fixture.request('/api/pairings/' + pending['pairingId'] + '/approve', {}, status=204)
            assert process.wait(timeout=35) == 0, 'Companion failed to claim enrollment'
        self.enrollment = json.loads((self.config / 'device.json').read_text())
        self.id = self.enrollment['deviceId']
        self.prefix = f'/api/devices/{self.id}/deployment/'

    def pending(self, skill_id):
        with closing(sqlite3.connect(f'{self.data}/state/sync.sqlite3', timeout=1)) as db:
            return db.execute('''
                SELECT operation_id FROM local_outbox
                WHERE skill_id = ? AND state IN ('Pending','InFlight','Failed')
                  AND expected_base_revision_id IS NOT NULL
            ''', (skill_id,)).fetchone()

    def working_tree(self, skill_id):
        return next((self.data / 'shared').glob('*--' + skill_id.replace('-', '')))

    def wait_applied(self, skill_id, content):
        def applied():
            if (self.target / 'SKILL.md').read_bytes() != content:
                return False
            state, _ = self.fixture.request(self.prefix)
            return next((item for item in state['observed'] if item['skillId'] == skill_id and
                         item['targetId'] == 'agents' and item['status'] == 'applied'), None)

        observation = wait(applied, 'real companion delivery and acknowledgement')
        assert (self.target / 'asset.bin').read_bytes() == ASSET
        assert (self.target / 'empty.txt').read_bytes() == b''
        return observation


def configure(fixture, **settings):
    fixture.settings.update(settings)
    fixture.env_file.write_text(''.join(f'{key}={value}\n' for key, value in fixture.settings.items()))


def volume_mount(name):
    return '--mount', f'type=volume,source={name},target=/data'


def backup_tool(root, volume, *args):
    return run('docker', 'run', '--rm', '--network', 'none', *volume_mount(volume),
               '--mount', f'type=bind,source={root},target=/backups',
               '--mount', f'type=bind,source={REPO}/scripts/server-backup.py,target=/backup.py,readonly',
               PYTHON_IMAGE, *args)


def make_backup(fixture, backup_root):
    assert fixture.inspect()['State']['Status'] == 'exited'
    run('docker', 'run', '--rm', '--network', 'none', '--user', '1654:1654',
        *volume_mount(fixture.volume), PYTHON_IMAGE, 'python', '-c',
        '''import pathlib, sys
for name in sys.argv[1:]:
    directory = pathlib.Path('/data', name)
    directory.mkdir(exist_ok=True, mode=0o700)
    (directory / 'synthetic.bin').write_bytes(b'\\x00\\xff')''', *SIBLINGS)
    backup_tool(backup_root, fixture.volume, 'python', '/backup.py', 'backup',
                '--server-stopped', '--database', '/data/authority.sqlite3', '--store', '/data/library-store',
                '--canonical', '/data/library', '--destination', '/backups/bundle')
    backup_tool(backup_root, fixture.volume, 'python', '/backup.py', 'verify',
                '--bundle', '/backups/bundle')


def restore_backup(fixture, backup_root):
    fixture.compose('create', 'server')
    assert fixture.inspect()['State']['Status'] == 'created'
    backup_tool(backup_root, fixture.volume, 'sh', '-ec', '''
        test -z "$(ls -A /data)"
        python /backup.py restore --bundle /backups/bundle --destination /data/restored
        chown -R 1654:1654 /data/restored
        chown 1654:1654 /data
        chmod 0700 /data
        for entry in /data/restored/* /data/restored/.[!.]*; do
            if [ -e "$entry" ]; then mv -- "$entry" /data/; fi
        done
        rmdir /data/restored
    ''')
    run('docker', 'run', '--rm', '--network', 'none', '--user', '1654:1654',
        *volume_mount(fixture.volume), PYTHON_IMAGE, 'python', '-c',
        '''import pathlib, sqlite3, sys
for name in sys.argv[1:]:
    assert pathlib.Path('/data', name, 'synthetic.bin').read_bytes() == b'\\x00\\xff'
with sqlite3.connect('file:/data/authority.sqlite3?mode=rw', uri=True) as db:
    tables = {name for (name,) in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'")}
    assert {'browser_sessions', 'pending_pairings'} <= tables
    db.execute('DELETE FROM browser_sessions')
    db.execute('DELETE FROM pending_pairings')''', *SIBLINGS)


def assert_startup_refused(fixture, image, message):
    assert fixture.inspect()['State']['Status'] == 'exited'
    configure(fixture, SKILLHOLD_IMAGE=image)
    try:
        fixture.compose('run', '--no-deps', '--rm', 'server', timeout=60)
    except subprocess.CalledProcessError:
        print(message, flush=True)
        return
    raise AssertionError('The incompatible container started')


def exercise(args, before, backup_root):
    before.write_bootstrap_file()
    before.up(setup=True)
    before.setup()
    before.up(recreate=True)
    before.secret_file.unlink()
    before.login()
    original_version = before.request('/api/bootstrap')[0]['serverVersion']
    client = Companion(args.agent, before.root / 'old-client', before, 'Synthetic original Linux')
    client.pair()
    with client.launch('run'):
        created, _ = before.request('/api/library/skills', mutation(name=NAME, files=files(ORIGINAL)))
        skill_id = created['skillId']
        path = '/api/library/skills/' + skill_id
        client.wait_applied(skill_id, ORIGINAL)
        (client.target / 'SKILL.md').write_bytes(UPDATED)
        wait(lambda: before.request(path + '/files/SKILL.md', raw=True)[0] == UPDATED, 'native edit upload')
        observation = client.wait_applied(skill_id, UPDATED)
        desired = before.request(client.prefix)[0]['desired']
        assert any(item['skillId'] == skill_id and item['targetId'] == 'agents' for item in desired)
        history, _ = before.request(path + '/history')
        assert len(history['revisions']) == 2
        print('PASS native Linux pairing, complete download and edit upload through production TLS', flush=True)

        before.compose('stop', 'proxy', 'server')
        (client.working_tree(skill_id) / 'SKILL.md').write_bytes(PENDING)
        wait(lambda: client.pending(skill_id), 'real offline edit in the durable outbox')

    with client.launch('run'):
        wait(lambda: client.pending(skill_id), 'durable outbox after Linux companion restart')
        assert (client.working_tree(skill_id) / 'SKILL.md').read_bytes() == PENDING
    make_backup(before, backup_root)
    pending_export = backup_root / 'client-export'
    shutil.copytree(client.working_tree(skill_id), pending_export)
    assert (pending_export / 'SKILL.md').read_bytes() == PENDING

    assert_startup_refused(before, args.failing_image, 'PASS invalid fixture migration causes nonzero container startup')
    configure(before, SKILLHOLD_IMAGE=args.image)
    before.up(recreate=True)
    assert before.request(path + '/history')[0] == history
    deployment = before.request(client.prefix)[0]
    assert deployment['desired'] == desired
    assert deployment['observed'][0]['appliedRevisionId'] == observation['appliedRevisionId']
    before.compose('stop', 'proxy', 'server')

    configure(before, SKILLHOLD_IMAGE=args.upgrade_image)
    before.up(recreate=True)
    assert before.request('/api/bootstrap')[0]['serverVersion'] != original_version
    assert before.request(path + '/history')[0] == history
    assert before.request(client.prefix)[0]['desired'] == desired
    with client.launch('run'):
        wait(lambda: before.request(path + '/files/SKILL.md', raw=True)[0] == PENDING,
             'pre-upgrade offline edit uploads after successful upgrade')
        client.wait_applied(skill_id, PENDING)
    assert client.pending(skill_id) is None
    assert json.loads((client.config / 'device.json').read_text())['deviceId'] == client.id
    before.request('/api/devices/' + client.id + '/revoke', {}, status=204)
    before.compose('stop', 'proxy', 'server')
    assert_startup_refused(before, args.image, 'PASS previous image refuses the newer applied schema')
    print('PASS upgrade preserves owner session, history, device authority and queued native edit', flush=True)
    return client, path, history


def recover(args, before, client, path, history, backup_root):
    # Use the same HTTPS authority and retain old cookies to test their invalidation.
    with docker_fixture(args.image) as restored:
        restored.url, restored.port, restored.ca = before.url, before.port, before.ca
        restored.opener, restored.password = before.opener, before.password
        configure(restored, SKILLHOLD_PUBLIC_URL=before.url, SKILLHOLD_HTTPS_PORT=before.port,
                  SKILLHOLD_TLS_DIR=before.settings['SKILLHOLD_TLS_DIR'])
        restore_backup(restored, backup_root)
        restored.up()
        assert not restored.request('/api/auth/session')[0]['isAuthenticated']
        restored.login()
        assert restored.request(path + '/history')[0] == history
        assert restored.request(path + '/files/SKILL.md', raw=True)[0] == UPDATED
        assert restored.request(path + '/files/asset.bin', raw=True)[0] == ASSET
        headers = {'Authorization': 'Bearer ' + client.enrollment['credential'], 'X-Skillhold-Protocol': '1'}
        assert restored.request('/api/devices/me', headers=headers)[0]['deviceId'] == client.id
        restored.request('/api/devices/' + client.id + '/revoke', {}, status=204)
        restored.request('/api/devices/me', status=401, headers=headers)

        fresh = Companion(args.agent, restored.root / 'new-client', restored, 'Synthetic recovered Linux')
        fresh.pair()
        assert fresh.id != client.id and client.config.is_dir() and client.data.is_dir()
        skill_id = path.rsplit('/', 1)[-1]
        with fresh.launch('run'):
            fresh.wait_applied(skill_id, UPDATED)
            exported = (backup_root / 'client-export/SKILL.md').read_bytes()
            current, _ = restored.request(path)
            restored.request(path + '/revisions', mutation(name=NAME, files=files(exported),
                             expectedBaseRevisionId=current['skill']['revisionId']))
            fresh.wait_applied(skill_id, PENDING)
        print('PASS stopped backup, fresh volume, historical authority invalidation, re-enrollment and edit recovery',
              flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--failing-image', required=True, help='Server image with invalid fixture migration')
    parser.add_argument('--upgrade-image', required=True, help='New server version with a valid fixture migration')
    parser.add_argument('--agent', required=True, type=Path, help='Self-contained native Linux agent executable')
    args = parser.parse_args()
    args.agent = args.agent.resolve(strict=True)
    with docker_fixture(args.image) as fixture:
        backup_root = fixture.root / 'backup'
        backup_root.mkdir(mode=0o700)
        client, path, history = exercise(args, fixture, backup_root)
        recover(args, fixture, client, path, history, backup_root)


if __name__ == '__main__':
    main()
