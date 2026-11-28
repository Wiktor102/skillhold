#!/usr/bin/env python3
"""Portable real server/two-client acceptance in synthetic, disposable homes.

Requires Release builds. Runs on native Windows and Linux using owned Popen
handles only. Does not register services, run a tray, or install personal skills.
"""
import argparse
import base64
from contextlib import closing
import http.cookiejar
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import uuid

REPO = Path(__file__).resolve().parents[2]
DOTNET = os.environ.get('DOTNET_HOST_PATH') or shutil.which('dotnet')


def wait(predicate, description, timeout=100):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = predicate()
            if result:
                return result
        except (OSError, ValueError, KeyError, sqlite3.OperationalError):
            pass
        time.sleep(.2)
    raise RuntimeError('Timed out: ' + description)


def operation(**values):
    return dict(operationId=str(uuid.uuid4()), **values)


def files(content):
    return [dict(relativePath=name, contentBase64=base64.b64encode(value).decode())
            for name, value in {'SKILL.md': content, 'asset.bin': bytes([0, 1, 128, 254, 255]),
                                'references/empty.txt': b''}.items()]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--primary-agent', type=Path, help='Release DLL for the first client')
    parser.add_argument('--peer-agent', type=Path, help='Release DLL for a genuinely different, protocol-compatible peer version')
    parser.add_argument('--keep-root', type=Path, help='Retain private fixture logs/state at a new directory')
    args = parser.parse_args()
    temporary = tempfile.TemporaryDirectory(prefix='skillhold-stage08-') if not args.keep_root else None
    root = Path(temporary.name) if temporary else args.keep_root.resolve()
    root.mkdir(parents=True, exist_ok=temporary is not None, mode=0o700)
    processes, logs = [], []
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        url = 'http://127.0.0.1:' + str(sock.getsockname()[1])
    secret, password = uuid.uuid4().hex * 2, 'Synthetic-' + uuid.uuid4().hex
    api = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    csrf = None

    def request(path, body=None, bearer=None, protocol='1', raw=False, timeout=40):
        headers = {'Content-Type': 'application/json'}
        if csrf:
            headers['X-CSRF-Token'] = csrf
        if bearer:
            headers.update(Authorization='Bearer ' + bearer)
            headers['X-Skillhold-Protocol'] = protocol
        if path == '/api/setup':
            headers['X-Skillhold-Bootstrap'] = secret
        with api.open(urllib.request.Request(url + path, None if body is None else json.dumps(body).encode(), headers), timeout=timeout) as response:
            payload = response.read()
            return payload if raw else json.loads(payload) if payload else None

    def launch(name, project, argv, env, assembly=None):
        log = (root / (name + '.log')).open('ab')
        logs.append(log)
        process = subprocess.Popen([DOTNET, str(assembly or REPO / f'apps/{project}/bin/Release/net10.0/Skillhold.{project.title()}.dll'), *argv],
                                   cwd=REPO, env=env, stdout=log, stderr=subprocess.STDOUT)
        processes.append(process)
        return process

    def stop(process):
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=15)

    env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', Authority__BootstrapSecret=secret,
               Authority__AllowInsecureCookies='true', Authority__DatabasePath=str(root / 'authority.sqlite3'),
               Library__StoreRoot=str(root / 'store'), Library__CanonicalRoot=str(root / 'canonical'))
    devices = []

    def start_client(device):
        log_path = root / ('agent-' + device['label'] + '.log')
        offset = log_path.stat().st_size if log_path.exists() else 0
        device['process'] = launch('agent-' + device['label'], 'agent', ['run', '--config-root', str(device['config']),
                                    '--data-root', str(device['data'])], dict(os.environ, SKILLHOLD_TARGET_HOME=str(device['home'])), args.peer_agent.resolve() if args.peer_agent and device['label'] == 'B' else args.primary_agent.resolve() if args.primary_agent else None)
        def reconciled():
            if device['process'].poll() is not None:
                raise RuntimeError('Fixture client exited before reconciliation')
            with log_path.open('rb') as log:
                log.seek(offset)
                output = log.read()
                return b'Sync complete:' in output or b'Sync offline' in output
        wait(reconciled, 'client opened durable state and reconciled ' + device['label'])

    def shared(device, skill_id):
        matches = list((device['data'] / 'shared').glob('*--' + skill_id.replace('-', '')))
        return matches[0] if len(matches) == 1 else None

    def has_bytes(device, skill_id, content):
        folder = shared(device, skill_id)
        return folder and (folder / 'SKILL.md').read_bytes() == content and (folder / 'asset.bin').read_bytes() == bytes([0, 1, 128, 254, 255]) and (folder / 'references/empty.txt').read_bytes() == b''

    def local_revision(device, skill_id):
        with closing(sqlite3.connect(device['data'] / 'state/sync.sqlite3', timeout=1)) as database:
            row = database.execute('SELECT applied_revision_id FROM local_skill_state WHERE skill_id=?', (skill_id,)).fetchone()
            return row[0] if row else None

    try:
        server = launch('server', 'server', ['--urls', url], env)
        wait(lambda: request('/api/setup/status'), 'server startup')
        csrf = request('/api/setup', {'bootstrapSecret': secret, 'password': password})['csrfToken']
        for label in ('A', 'B'):
            config, data, home = (root / label / name for name in ('config', 'data', 'home'))
            config.mkdir(parents=True)
            for path in ('.codex', '.agents/skills', '.claude/skills', '.cursor/skills', '.config/opencode/skills'):
                (home / path).mkdir(parents=True)
            local = home / '.cursor/skills' / ('local-' + label.lower())
            local.mkdir()
            local_bytes = ('---\nname: local-' + label.lower() + '\ndescription: Synthetic private fixture\n---\nPRIVATE-' + label + '\n').encode()
            (local / 'SKILL.md').write_bytes(local_bytes)
            assembly = args.peer_agent.resolve() if args.peer_agent and label == 'B' else args.primary_agent.resolve() if args.primary_agent else None
            pairing_process = launch('pair-' + label, 'agent', ['pair', '--server', url, '--allow-http', '--name', 'Synthetic ' + label,
                '--config-root', str(config), '--data-root', str(data)], dict(os.environ, SKILLHOLD_TARGET_HOME=str(home)), assembly)
            pairing = wait(lambda: next((item for item in request('/api/devices')['pairings'] if item['name'] == 'Synthetic ' + label), None), 'real client pairing challenge')
            request('/api/pairings/' + pairing['pairingId'] + '/approve', {})
            pairing_process.wait(timeout=30)
            assert pairing_process.returncode == 0
            # Production pairing stores the credential with DPAPI on Windows.
            claim = json.loads((config / 'device.json').read_text())
            (config / 'targets.json').write_text(json.dumps(dict(homeDirectory=str(home), environmentVariables={}, targetRootOverrides={}, additionalConsumedRoots={})))
            device = dict(label=label, config=config, data=data, home=home, claim=claim, local=local, local_bytes=local_bytes)
            devices.append(device)
            start_client(device)
        a, b = devices
        content = b'---\nname: shared-fixture\ndescription: Synthetic shared fixture\n---\nOriginal\r\n'
        created = request('/api/library/skills', operation(name='shared-fixture', files=files(content)))
        skill_id = created['skillId']
        skill_path = '/api/library/skills/' + skill_id
        for device in devices:
            wait(lambda: has_bytes(device, skill_id, content), 'complete shared bytes on ' + device['label'])
            prefix = '/api/devices/' + device['claim']['deviceId'] + '/deployment/'
            wait(lambda: any(target['targetId'] == 'agents' for target in request(prefix)['targets']), 'automatic destination discovery')
            wait(lambda: any(item['skillId'] == skill_id and item['status'] == 'applied' for item in request(prefix)['observed']), 'automatic delivery acknowledgement')
        print('PASS approved pairing, protocol-compatible enrollment and complete shared folder bytes', flush=True)
        def deployed(device):
            return device['home'] / '.agents/skills/shared-fixture/SKILL.md'

        def wait_for_target(device, expected, previous_revision, description):
            prefix = '/api/devices/' + device['claim']['deviceId'] + '/deployment/'
            revision, observation, target_state = None, {}, None

            def read_target():
                nonlocal target_state
                try:
                    matches = deployed(device).read_bytes() == expected
                except OSError as error:
                    target_state = f'{type(error).__name__} (errno={error.errno}, winerror={getattr(error, "winerror", None)})'
                    return False
                target_state = 'expected bytes' if matches else 'different bytes'
                return matches

            def applied():
                nonlocal revision, observation
                revision = local_revision(device, skill_id)
                if not revision or revision == previous_revision:
                    return None
                observation = next((item for item in request(prefix, timeout=1)['observed']
                                    if item['targetId'] == 'agents' and item['skillId'] == skill_id), {})
                # Opening a file in the old copy can block Windows from moving its directory.
                if observation.get('status') == 'applied' and observation.get('appliedRevisionId') == revision and read_target():
                    return revision

            try:
                return wait(applied, description + ' on ' + device['label'])
            except RuntimeError:
                if target_state is None:
                    read_target()
                try:
                    with closing(sqlite3.connect(device['data'] / 'state/sync.sqlite3', timeout=0)) as database:
                        outbox = database.execute(
                            'SELECT state, COUNT(*) FROM local_outbox WHERE skill_id=? GROUP BY state', (skill_id,)).fetchall()
                except sqlite3.Error:
                    outbox = 'unavailable'
                print(f'Target diagnostic for {device["label"]}: cache_revision={revision}, '
                      f'applied_revision={observation.get("appliedRevisionId")}, '
                      f'deployment={observation.get("status")}, deployment_error={observation.get("errorCode")}, '
                      f'target={target_state}, process_exit_code={device["process"].poll()}, outbox={outbox}', flush=True)
                raise

        for device in devices:
            wait(lambda: deployed(device).read_bytes() == content, 'automatic shared delivery ' + device['label'])
            assert (deployed(device).parent / 'asset.bin').read_bytes() == bytes([0, 1, 128, 254, 255])
            assert (deployed(device).parent / 'references/empty.txt').read_bytes() == b''
            assert not list((device['home'] / '.claude/skills').iterdir())
        edited = content.replace(b'Original', b'Copied filesystem edit')
        deployed(a).write_bytes(edited)
        wait(lambda: has_bytes(b, skill_id, edited), 'copy-mode edit uploaded and delivered')
        assert request(skill_path + '/files/SKILL.md', raw=True) == edited
        edited_revision = wait_for_target(b, edited, created['revisionId'], 'peer applied latest target copy before next edit')
        print('PASS target-copy filesystem edit reaches peer and canonical revision', flush=True)
        # Keep A running across a server outage so the durable outbox is observed
        # before terminating/restarting that process. No queue is fabricated by the test.
        stop(server)
        queued = content.replace(b'Original', b'Durable outage edit')
        (shared(a, skill_id) / 'SKILL.md').write_bytes(queued)
        def pending_outbox():
            with closing(sqlite3.connect(a['data'] / 'state/sync.sqlite3', timeout=1)) as database:
                return database.execute("SELECT COUNT(*) FROM local_outbox WHERE skill_id=? AND state IN ('Pending','InFlight','Failed') AND expected_base_revision_id IS NOT NULL", (skill_id,)).fetchone()[0]
        wait(pending_outbox, 'real outage edit durably queued')
        stop(a['process'])
        start_client(a)
        wait(pending_outbox, 'queue survives offline process restart')
        assert (shared(a, skill_id) / 'SKILL.md').read_bytes() == queued
        server = launch('server', 'server', ['--urls', url], env)
        wait(lambda: request('/api/setup/status'), 'server reconnect')
        csrf = request('/api/auth/login', {'password': password})['csrfToken']
        for device in devices:
            wait(lambda: has_bytes(device, skill_id, queued), 'durable outage edit delivered on ' + device['label'])
            wait_for_target(device, queued, edited_revision, 'outage revision applied to target')
        print('PASS real server outage, durable outbox, terminated client restart and reconnect', flush=True)
        # A stopped client's startup captures its edit before fetching B's newer revision.
        stop(a['process'])
        offline = content.replace(b'Original', b'Offline competing edit')
        (shared(a, skill_id) / 'SKILL.md').write_bytes(offline)
        online = content.replace(b'Original', b'Online competing edit')
        deployed(b).write_bytes(online)
        wait(lambda: request(skill_path + '/files/SKILL.md', raw=True) == online, 'online competing revision')
        start_client(a)
        conflict = wait(lambda: next((item for item in request('/api/library/conflicts')['conflicts'] if item['skillId'] == skill_id), None), 'durable concurrent conflict')
        assert (shared(a, skill_id) / 'SKILL.md').read_bytes() == offline
        stop(a['process'])
        start_client(a)
        assert (shared(a, skill_id) / 'SKILL.md').read_bytes() == offline
        current = request(skill_path)['skill']['revisionId']
        request('/api/library/conflicts/' + conflict['conflictId'] + '/resolve', operation(expectedBaseRevisionId=current, resolution=2, newSkillName='preserved-offline'))
        preserved = wait(lambda: next((item for item in request('/api/library/skills')['skills'] if item['name'] == 'preserved-offline'), None), 'keep-both preserved skill')
        for device in devices:
            wait(lambda: has_bytes(device, skill_id, online) and has_bytes(device, preserved['skillId'], offline), 'both conflicting versions preserved')
        print('PASS offline/concurrent conflict, process restart and keep-both resolution', flush=True)
        current = request(skill_path)['skill']['revisionId']
        renamed = request(skill_path + '/rename', operation(expectedBaseRevisionId=current, name='renamed-fixture'))
        for device in devices:
            wait(lambda: local_revision(device, skill_id) == renamed['revisionId'] and has_bytes(device, skill_id, online), 'stable identity rename revision')
        stop(a['process'])
        delete_competitor = content.replace(b'Original', b'Offline delete competitor')
        (shared(a, skill_id) / 'SKILL.md').write_bytes(delete_competitor)
        deleted = request(skill_path + '/delete', operation(expectedBaseRevisionId=renamed['revisionId']))
        wait(lambda: shared(b, skill_id) is None, 'online tombstone applied')
        start_client(a)
        deletion_conflict = wait(lambda: next((item for item in request('/api/library/conflicts')['conflicts'] if item['skillId'] == skill_id), None), 'offline edit versus tombstone conflict')
        assert request(skill_path)['skill']['isDeleted']
        assert (shared(a, skill_id) / 'SKILL.md').read_bytes() == delete_competitor
        request('/api/library/conflicts/' + deletion_conflict['conflictId'] + '/resolve', operation(expectedBaseRevisionId=deleted['revisionId'], resolution=2, newSkillName='preserved-delete-edit'))
        preserved_delete = wait(lambda: next((item for item in request('/api/library/skills')['skills'] if item['name'] == 'preserved-delete-edit'), None), 'delete competitor preserved separately')
        for device in devices:
            wait(lambda: shared(device, skill_id) is None and has_bytes(device, preserved_delete['skillId'], delete_competitor), 'tombstone and competing bytes preserved')
        assert request(skill_path)['skill']['isDeleted']
        print('PASS tombstone prevents offline resurrection and preserves competing edit as a separate skill', flush=True)
        request(skill_path + '/restore', operation(expectedBaseRevisionId=deleted['revisionId'], revisionId=renamed['revisionId']))
        for device in devices:
            wait(lambda: has_bytes(device, skill_id, online), 'restored complete folder')
        # Discovery registers personal metadata automatically, without importing or uploading bytes.
        prefix = '/api/devices/' + a['claim']['deviceId'] + '/deployment/'
        original = wait(lambda: next((item for item in request(prefix)['localSkills'] if item['name'] == 'local-a'), None), 'local inventory')
        assert original['kind'] == 'personal'
        assert Path(original['location']).samefile(a['local'])
        assert original['revisionId']
        other = request('/api/devices/' + b['claim']['deviceId'] + '/deployment/')
        assert not any(item['skillId'] == original['skillId'] for item in other['localSkills'])
        for device in devices:
            assert (device['local'] / 'SKILL.md').read_bytes() == device['local_bytes']
        assert not any(item['name'] == 'local-a' for item in request('/api/library/skills')['skills'])
        for path in (root / 'store').rglob('*'):
            if path.is_file():
                assert b'PRIVATE-A' not in path.read_bytes()
        # API-only synthetic enrollment supplies a transport token; real client
        # credentials stay protected in their config stores on both platforms.
        transport_pairing = request('/api/pairings', dict(name='Synthetic protocol check', platform='fixture', agentVersion='0.3.0',
            protocol=dict(minimum=1, maximum=1, preferred=1), capabilities=[]))
        request('/api/pairings/' + transport_pairing['pairingId'] + '/approve', {})
        transport_claim = request('/api/pairings/' + transport_pairing['pairingId'] + '/claim', {}, transport_pairing['pendingSecret'])
        before_transport = request('/api/devices/' + transport_claim['deviceId'])
        # Incompatible device transport must reject before mutation; current protocol remains healthy.
        try:
            request('/api/devices/me/deployment/', bearer=transport_claim['credential'], protocol='999')
        except urllib.error.HTTPError as error:
            assert error.code in (400, 409, 426)
        else:
            raise AssertionError('Incompatible protocol was accepted')
        assert request('/api/devices/' + transport_claim['deviceId']) == before_transport
        assert request('/api/devices/me/deployment/', bearer=transport_claim['credential'], protocol='1') is not None
        if args.peer_agent:
            versions = {item['deviceId']: item['agentVersion'] for item in request('/api/devices')['devices']}
            assert versions[a['claim']['deviceId']] != versions[b['claim']['deviceId']]
            print('PASS real compatible client version skew and incompatible protocol without enrollment side effects', flush=True)
        for device in devices:
            stop(device['process'])
        stop(server)
        server = launch('server', 'server', ['--urls', url], env)
        wait(lambda: request('/api/setup/status'), 'persisted server restart')
        csrf = request('/api/auth/login', {'password': password})['csrfToken']
        for device in devices:
            start_client(device)
            wait(lambda: has_bytes(device, skill_id, online) and has_bytes(device, preserved['skillId'], offline), 'durable restart bytes')
            assert device['process'].poll() is None
        print('PASS rename/delete/restore, local-only isolation, protocol rejection and durable server/client restart', flush=True)
        print('LIMIT native tray notifications, OS lifecycle, updater replacement and physical multi-machine operation are separate checks', flush=True)
    finally:
        for process in reversed(processes):
            stop(process)
        for log in logs:
            log.close()
        if temporary:
            temporary.cleanup()


if __name__ == '__main__':
    main()
