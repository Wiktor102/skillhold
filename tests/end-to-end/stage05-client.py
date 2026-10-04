#!/usr/bin/env python3
"""Stop or start one real fixture client without stopping its server or peer."""
import argparse
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import time

parser = argparse.ArgumentParser()
parser.add_argument('root', type=Path)
parser.add_argument('label', choices=['A', 'B'])
parser.add_argument('action', choices=['start', 'stop', 'restart'])
args = parser.parse_args()
root = args.root.resolve()
metadata = root / 'runtime.json'
runtime = json.loads(metadata.read_text())
device = next(item for item in runtime['devices'] if item['label'] == args.label)
repo = Path(__file__).resolve().parents[2]

def running():
    try:
        command = Path('/proc', str(device['pid']), 'cmdline').read_bytes()
        return b'Skillhold.Agent.dll' in command and str(root / args.label / 'config').encode() in command
    except FileNotFoundError:
        return False

if args.action in ['stop', 'restart'] and running():
    os.kill(device['pid'], signal.SIGTERM)
    for _ in range(50):
        if not running():
            break
        time.sleep(.1)
    if running():
        raise RuntimeError('Client did not stop; no new instance was started')
if args.action in ['start', 'restart']:
    if running():
        raise RuntimeError('Client is already running')
    dotnet = os.environ.get('DOTNET_HOST_PATH') or shutil.which('dotnet') or '/root/.local/share/dotnet-10/dotnet'
    with (root / ('agent-' + args.label + '.log')).open('ab') as log:
        process = subprocess.Popen([dotnet, str(repo / 'apps/agent/bin/Release/net10.0/Skillhold.Agent.dll'), 'run',
                                    '--config-root', str(root / args.label / 'config'), '--data-root', device['data']],
                                   cwd=repo, env=dict(os.environ, SKILLHOLD_TARGET_HOME=device['home']),
                                   stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
    device['pid'] = process.pid
    metadata.write_text(json.dumps(runtime))
    metadata.chmod(0o600)
    time.sleep(.5)
    if process.poll() is not None:
        raise RuntimeError('Client exited during startup; inspect owner-only agent log')
print('Fixture client ' + args.label + ' ' + args.action + ' completed')
