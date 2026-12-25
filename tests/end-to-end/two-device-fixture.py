#!/usr/bin/env python3
"""Start isolated real server + two foreground clients for browser checks.
Requires Release assemblies and restored Node workspace. Runtime credentials never leave
an owner-only temporary root. Stop with Ctrl-C; --keep preserves runtime evidence.
"""
import argparse, http.cookiejar, json, os, pathlib, shutil, signal, subprocess, tempfile, time, urllib.request, uuid

REPO = pathlib.Path(__file__).resolve().parents[2]
DOTNET = os.environ.get('DOTNET_HOST_PATH') or shutil.which('dotnet') or '/root/.local/share/dotnet-10/dotnet'
SERVER = 'http://127.0.0.1:5155'


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--keep', action='store_true')
    parser.add_argument('--resume', type=pathlib.Path)
    parser.add_argument('--web-port', type=int, default=5175)
    args = parser.parse_args()
    root = args.resume.resolve() if args.resume else pathlib.Path(tempfile.mkdtemp(prefix='skillhold-two-device-'))
    prior = json.loads((root / 'runtime.json').read_text()) if args.resume else None
    os.chmod(root, 0o700)
    processes = []
    password = prior['password'] if prior else 'Fixture-only-' + uuid.uuid4().hex
    bootstrap = uuid.uuid4().hex + uuid.uuid4().hex
    jar = http.cookiejar.CookieJar()
    client = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))
    csrf = None

    def request(path, body=None, bearer=None, headers=None):
        extra = dict(headers or {})
        if body is not None:
            extra['Content-Type'] = 'application/json'
            if csrf:
                extra['X-CSRF-Token'] = csrf
        if bearer:
            extra['Authorization'] = 'Bearer ' + bearer
            extra['X-Skillhold-Protocol'] = '1'
        req = urllib.request.Request(SERVER + path, None if body is None else json.dumps(body).encode(), extra)
        with client.open(req, timeout=30) as response:
            raw = response.read()
            return json.loads(raw) if raw else None

    def launch(name, argv, env):
        log = open(root / (name + '.log'), 'ab')
        process = subprocess.Popen(argv, cwd=REPO, env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        processes.append(process)
        return process

    try:
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT='Development', Authority__DatabasePath=str(root / 'authority.sqlite3'),
                   Authority__BootstrapSecret=bootstrap, Authority__AllowInsecureCookies='true',
                   Library__StoreRoot=str(root / 'store'))
        server = launch('server', [DOTNET, str(REPO / 'apps/server/bin/Release/net10.0/Skillhold.Server.dll'), '--urls', SERVER], env)
        for _ in range(100):
            try:
                request('/api/setup/status')
                break
            except Exception:
                if server.poll() is not None:
                    raise RuntimeError('Server exited; inspect owner-only server.log')
                time.sleep(.2)
        else:
            raise RuntimeError('Server did not become ready')
        session = request('/api/auth/login', {'password': password}) if prior else request('/api/setup', {'bootstrapSecret': bootstrap, 'password': password}, headers={'X-Skillhold-Bootstrap': bootstrap})
        csrf = session['csrfToken']
        devices = []
        for label in ['A', 'B']:
            config = root / label / 'config'
            data = root / label / 'data'
            home = root / label / 'home'
            if not prior:
                config.mkdir(parents=True, mode=0o700)
                for path in ['.codex', '.agents/skills', '.claude/skills', '.cursor/skills', '.config/opencode/skills']:
                    (home / path).mkdir(parents=True)
                fixture = home / '.cursor/skills/local-fixture'
                fixture.mkdir()
                (fixture / 'SKILL.md').write_text('---\nname: local-fixture\ndescription: Synthetic machine-local fixture\n---\n# Local fixture\n')
                (fixture / 'notes.txt').write_bytes(b'Local supporting text\r\n')
                (fixture / 'asset.bin').write_bytes(bytes([0, 1, 128, 254, 255]))
                pairing = request('/api/pairings', {'name': 'Fixture ' + label, 'platform': 'linux-x64', 'agentVersion': '0.3.0',
                             'protocol': {'minimum': 1, 'maximum': 1, 'preferred': 1}, 'capabilities': ['shared-library-sync-v1', 'durable-outbox-v1']})
                request('/api/pairings/' + pairing['pairingId'] + '/approve', {})
                claim = request('/api/pairings/' + pairing['pairingId'] + '/claim', {}, pairing['pendingSecret'])
                device = dict(serverUri=SERVER, deviceId=claim['deviceId'], deviceName='Fixture ' + label, credential=claim['credential'],
                              credentialExpiresAt=claim['credentialExpiresAt'], protocolVersion=claim['negotiatedProtocol'], allowInsecureHttp=True)
                config_file = config / 'device.json'
                config_file.write_text(json.dumps(device))
                config_file.chmod(0o600)
                (config / 'targets.json').write_text(json.dumps({'homeDirectory': str(home), 'environmentVariables': {},
                     'targetRootOverrides': {}, 'additionalConsumedRoots': {}}))
            else:
                device = json.loads((config / 'device.json').read_text())
                claim = {'deviceId': device['deviceId']}
            agent = launch('agent-' + label, [DOTNET, str(REPO / 'apps/agent/bin/Release/net10.0/Skillhold.Agent.dll'), 'run',
                           '--config-root', str(config), '--data-root', str(data)], dict(os.environ, SKILLHOLD_TARGET_HOME=str(home)))
            devices.append({'label': label, 'deviceId': claim['deviceId'], 'pid': agent.pid, 'home': str(home), 'data': str(data)})
        web = launch('web', ['pnpm', '--filter', '@skillhold/web', 'dev', '--port', str(args.web_port), '--strictPort'], dict(os.environ, VITE_API_PROXY_TARGET=SERVER))
        runtime = root / 'runtime.json'
        runtime.write_text(json.dumps({'root': str(root), 'password': password, 'csrfToken': csrf, 'devices': devices,
                                      'fixturePid': os.getpid(), 'serverPid': server.pid, 'webPid': web.pid, 'server': SERVER, 'web': 'http://127.0.0.1:' + str(args.web_port)}))
        runtime.chmod(0o600)
        print('Fixture ready: ' + str(root), flush=True)
        while True:
            time.sleep(2)
            if server.poll() is not None or web.poll() is not None:
                raise RuntimeError('Fixture process exited; inspect owner-only logs')
    except KeyboardInterrupt:
        pass
    finally:
        # Lifecycle helpers may have replaced the originally launched agents.
        # Only signal the current PID when its command line matches this root.
        metadata = root / 'runtime.json'
        if metadata.exists():
            latest = json.loads(metadata.read_text())
            for device in latest.get('devices', []):
                pid = device.get('pid')
                try:
                    command = pathlib.Path('/proc', str(pid), 'cmdline').read_bytes()
                    expected_config = str(root / device['label'] / 'config').encode()
                    if b'Skillhold.Agent.dll' in command and expected_config in command:
                        os.killpg(pid, signal.SIGTERM)
                except (FileNotFoundError, ProcessLookupError):
                    pass
        for process in reversed(processes):
            try:
                os.killpg(process.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
        for process in processes:
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                pass
            # Vite can outlive the pnpm process that started it and keep the port.
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        if not args.keep and not args.resume:
            shutil.rmtree(root)


if __name__ == '__main__':
    main()
