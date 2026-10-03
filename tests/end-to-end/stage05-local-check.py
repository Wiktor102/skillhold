#!/usr/bin/env python3
"""Verify local relay isolation against a running stage05-fixture.py root."""
import argparse
import base64
import http.cookiejar
import json
from pathlib import Path
import urllib.request
import time
import uuid

parser = argparse.ArgumentParser()
parser.add_argument('root', type=Path)
args = parser.parse_args()
runtime = json.loads((args.root / 'runtime.json').read_text())
client = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
csrf = None


def request(path, body=None):
    headers = {'Content-Type': 'application/json'}
    if csrf:
        headers['X-CSRF-Token'] = csrf
    data = None if body is None else json.dumps(body).encode()
    with client.open(urllib.request.Request(runtime['server'] + path, data, headers), timeout=40) as response:
        return json.loads(response.read())


csrf = request('/api/auth/login', {'password': runtime['password']})['csrfToken']
device = runtime['devices'][0]
prefix = '/api/devices/' + device['deviceId'] + '/deployment/'
state = request(prefix)
local = next((item for item in state['localSkills'] if item['name'] == 'local-fixture' and item['kind'] == 'managed'), None)
if local is None:
    original = next(item for item in state['localSkills'] if item['name'] == 'local-fixture' and item['kind'] == 'unmanaged')
    local = request(prefix + 'local-commands', {'operationId': str(uuid.uuid4()), 'action': 'import',
                    'skillId': original['skillId'], 'expectedRevisionId': original['revisionId']})
    assert local['status'] == 'ok'
read = request(prefix + 'local-commands', {'operationId': str(uuid.uuid4()), 'action': 'read', 'skillId': local['skillId']})
assert read['status'] == 'ok'
assert len(read['files']) == 3
for file in read['files']:
    if file['relativePath'] == 'asset.bin':
        assert base64.b64decode(file['contentBase64']) == bytes([0, 1, 128, 254, 255])
    if file['relativePath'] == 'notes.txt':
        file['contentBase64'] = base64.b64encode(b'Explicit local edit\r\n').decode()
edited = request(prefix + 'local-commands', {'operationId': str(uuid.uuid4()), 'action': 'edit',
                 'skillId': local['skillId'], 'expectedRevisionId': read['revisionId'], 'files': read['files']})
assert edited['status'] == 'ok'
other = request('/api/devices/' + runtime['devices'][1]['deviceId'] + '/deployment/')
assert not any(item['skillId'] == local['skillId'] for item in other['localSkills'])
assert (Path(device['home']) / '.cursor/skills/local-fixture/notes.txt').read_bytes() == b'Local supporting text\r\n'
promoted = request(prefix + 'local-commands', {'operationId': str(uuid.uuid4()), 'action': 'promote',
                   'skillId': local['skillId'], 'expectedRevisionId': edited['revisionId']})
assert promoted['status'] == 'ok'
other_shared = Path(runtime['devices'][1]['data']) / 'shared'
for _ in range(90):
    copies = list(other_shared.glob('*--' + promoted['skillId'].replace('-', '')))
    if copies:
        break
    time.sleep(1)
else:
    raise AssertionError('Promoted skill did not reach the second client')
assert (copies[0] / 'notes.txt').read_bytes() == b'Explicit local edit\r\n'
assert (copies[0] / 'asset.bin').read_bytes() == bytes([0, 1, 128, 254, 255])
evidence = args.root / 'local-evidence.json'
evidence.write_text(json.dumps({'localSkillId': local['skillId'], 'sharedSkillId': promoted['skillId']}))
evidence.chmod(0o600)
print('Real local import/read/edit/isolation/preserved original/promotion passed')
