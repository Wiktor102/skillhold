#!/bin/sh
# Disposable hosted-installer coverage.  This deliberately does not contact a
# real release host or a real user systemd manager.
set -eu
umask 077

# Root companion cases verify real filesystem ownership, including ancestors.
# Run the complete disposable suite as root; mocking id cannot establish that.
if [ "$(python3 -c 'import os; print(os.getuid())')" != 0 ]; then
    printf '%s\n' 'test-install: root ownership coverage requires root; run sudo -n env TMPDIR=/tmp sh tests/install/test-install.sh' >&2
    exit 1
fi

REPO_ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd -P)
INSTALLER=$REPO_ROOT/install/install.sh
ROOT=$(mktemp -d "${TMPDIR:-/tmp}/skillhold-install-test.XXXXXX")
SKILLHOLD_SYSTEMD_SYSTEM_DIR=$ROOT/unexpected-system-units
export SKILLHOLD_SYSTEMD_SYSTEM_DIR
SERVER_PID=
HTTP_SERVER_PID=

cleanup() {
    if [ -n "${SERVER_PID:-}" ]; then
        kill "$SERVER_PID" 2>/dev/null || true
    fi
    if [ -n "${HTTP_SERVER_PID:-}" ]; then
        kill "$HTTP_SERVER_PID" 2>/dev/null || true
    fi
    rm -rf "$ROOT"
}
trap cleanup EXIT HUP INT TERM

fail() {
    printf '%s\n' "test-install: $*" >&2
    exit 1
}

assert_file() { [ -f "$1" ] || fail "expected file: $1"; }
assert_dir() { [ -d "$1" ] || fail "expected directory: $1"; }
assert_link() { [ -L "$1" ] || fail "expected symbolic link: $1"; }

ORIGIN=$ROOT/origin
CLIENT_PACKAGE=$ORIGIN/client-package
SERVER_PACKAGE=$ORIGIN/server-package
mkdir -p "$CLIENT_PACKAGE/bin" "$SERVER_PACKAGE/bin/wwwroot"
printf '%s\n' '#!/bin/sh' 'printf "%s\n" fake-agent' > "$CLIENT_PACKAGE/bin/Skillhold.Agent"
printf '%s\n' '#!/bin/sh' 'printf "%s\n" fake-server' > "$SERVER_PACKAGE/bin/Skillhold.Server"
printf '%s\n' '<html>synthetic</html>' > "$SERVER_PACKAGE/bin/wwwroot/index.html"
chmod 755 "$CLIENT_PACKAGE/bin/Skillhold.Agent" "$SERVER_PACKAGE/bin/Skillhold.Server"
tar -C "$CLIENT_PACKAGE" -czf "$ORIGIN/Skillhold.Agent-linux-x64.tar.gz" bin
tar -C "$SERVER_PACKAGE" -czf "$ORIGIN/Skillhold.Server-linux-x64.tar.gz" bin

openssl genrsa -out "$ROOT/signing-key.pem" 3072 2>/dev/null
openssl rsa -in "$ROOT/signing-key.pem" -pubout -out "$ROOT/public-key.pem" 2>/dev/null
# Exercise production trust selection without bypassing the installer's root guard.
python3 - "$INSTALLER" "$ROOT/functions.sh" <<'PYFIX'
import pathlib
import re
import sys
source = pathlib.Path(sys.argv[1]).read_text()
names = ["die", "is_number", "reject_newline", "absolute_path", "resolve_public_key"]
pathlib.Path(sys.argv[2]).write_text("\n".join(
    re.search(r"^" + name + r"\(\) \{\n.*?^\}", source, re.M | re.S)[0]
    for name in names))
PYFIX
mkdir -p "$ROOT/trust" "$ROOT/key-temp"
printf '%s\n' invalid-ambient-key > "$ROOT/trust/release-public-key.pem"
ROOT="$ROOT" sh -eu <<'SHFIX'
. "$ROOT/functions.sh"
DEVELOPMENT=0
PUBLIC_KEY_EXPLICIT=0
PUBLIC_KEY_FILE=$ROOT/trust/release-public-key.pem
SCRIPT_DIR=$ROOT
TMP_DIR=$ROOT/key-temp
UNCONFIGURED_KEY_MARKER=unconfigured
EMBEDDED_RELEASE_PUBLIC_KEY=$(cat "$ROOT/public-key.pem")
resolve_public_key
cmp "$PUBLIC_KEY_FILE" "$ROOT/public-key.pem"
PUBLIC_KEY_FILE=
resolve_public_key
cmp "$PUBLIC_KEY_FILE" "$ROOT/public-key.pem"
PUBLIC_KEY_EXPLICIT=1
PUBLIC_KEY_FILE=$ROOT/public-key.pem
if (resolve_public_key) >/dev/null 2>"$ROOT/external-key.err"; then
    die "external key was accepted without development trust"
fi
DEVELOPMENT=1
PUBLIC_KEY_EXPLICIT=1
PUBLIC_KEY_FILE=$ROOT/public-key.pem
EMBEDDED_RELEASE_PUBLIC_KEY=invalid-embedded-key
resolve_public_key
[ "$PUBLIC_KEY_FILE" = "$ROOT/public-key.pem" ]
SHFIX

openssl req -x509 -newkey rsa:2048 -nodes -keyout "$ROOT/tls.key" -out "$ROOT/tls.crt" \
    -days 1 -subj /CN=127.0.0.1 >/dev/null 2>&1

CLIENT_HASH=$(sha256sum "$ORIGIN/Skillhold.Agent-linux-x64.tar.gz" | awk '{print $1}')
CLIENT_SIZE=$(wc -c < "$ORIGIN/Skillhold.Agent-linux-x64.tar.gz" | tr -d ' ')
SERVER_HASH=$(sha256sum "$ORIGIN/Skillhold.Server-linux-x64.tar.gz" | awk '{print $1}')
SERVER_SIZE=$(wc -c < "$ORIGIN/Skillhold.Server-linux-x64.tar.gz" | tr -d ' ')
python3 - "$ORIGIN/release.json" "$CLIENT_HASH" "$CLIENT_SIZE" "$SERVER_HASH" "$SERVER_SIZE" <<'PY'
import json
import pathlib
import sys

pathlib.Path(sys.argv[1]).write_text(json.dumps({
    "schemaVersion": 1,
    "version": "0.6.0",
    "publishedAt": "2026-10-04T00:00:00Z",
    "protocol": {"minimum": 1, "maximum": 1},
    "trust": "development",
    "artifacts": [
        {
            "component": "client", "platform": "linux", "architecture": "x64",
            "fileName": "Skillhold.Agent-linux-x64.tar.gz",
            "sha256": sys.argv[2], "sizeBytes": int(sys.argv[3]),
        },
        {
            "component": "server", "platform": "linux", "architecture": "x64",
            "fileName": "Skillhold.Server-linux-x64.tar.gz",
            "sha256": sys.argv[4], "sizeBytes": int(sys.argv[5]),
        },
        {
            "component": "client", "platform": "windows", "architecture": "x64",
            "fileName": "Skillhold.Agent-windows-x64.msix",
            "sha256": "0" * 64, "sizeBytes": 1,
        },
    ],
}, separators=(",", ":")))
PY
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/release.json" |
    openssl base64 -A > "$ORIGIN/release.sig"

# A pinned release lives below ORIGIN/VERSION and has a distinct archive so a
# test accidentally using the root catalog cannot pass.
PINNED_PACKAGE=$ORIGIN/pinned-client-package
mkdir -p "$PINNED_PACKAGE/bin" "$ORIGIN/0.6.0"
printf '%s\n' '#!/bin/sh' 'printf "%s\n" pinned-agent' > "$PINNED_PACKAGE/bin/Skillhold.Agent"
chmod 755 "$PINNED_PACKAGE/bin/Skillhold.Agent"
tar -C "$PINNED_PACKAGE" -czf "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" bin
PINNED_HASH=$(sha256sum "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" | awk '{print $1}')
PINNED_SIZE=$(wc -c < "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" | tr -d ' ')
python3 - "$ORIGIN/0.6.0/release.json" "$PINNED_HASH" "$PINNED_SIZE" <<'PY'
import json
import pathlib
import sys

pathlib.Path(sys.argv[1]).write_text(json.dumps({
    "schemaVersion": 1,
    "version": "0.6.0",
    "publishedAt": "2026-10-04T00:00:00Z",
    "protocol": {"minimum": 1, "maximum": 1},
    "trust": "development",
    "artifacts": [{
        "component": "client", "platform": "linux", "architecture": "x64",
        "fileName": "Skillhold.Agent-pinned.tar.gz",
        "sha256": sys.argv[2], "sizeBytes": int(sys.argv[3]),
    }],
}, separators=(",", ":")))
PY
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/0.6.0/release.json" |
    openssl base64 -A > "$ORIGIN/0.6.0/release.sig"

cat > "$ROOT/https-server.py" <<'PY'
import http.server
import pathlib
import ssl
import sys

root = pathlib.Path(sys.argv[1])
port = int(sys.argv[2])

class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=str(root), **kwargs)

    # Like GitHub Releases, answer every release address with a redirect to a signed link.
    def do_GET(self):
        if self.path.startswith("/signed/"):
            self.path = self.path.removeprefix("/signed").partition("?")[0]
            return super().do_GET()
        location = f"https://{self.headers['Host']}/signed{self.path}"
        if self.path.startswith("/to-http/"):
            _, _, http_port, path = self.path.split("/", 3)
            location = f"http://127.0.0.1:{http_port}/{path}"
        elif self.path.startswith("/endless/"):
            location = f"https://{self.headers['Host']}/endless/release.json"
        self.send_response(302)
        self.send_header("Location", location + "?signature=synthetic-secret")
        self.send_header("Content-Length", "0")
        self.end_headers()

server = http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler)
context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
context.load_cert_chain(sys.argv[3], sys.argv[4])
server.socket = context.wrap_socket(server.socket, server_side=True)
server.serve_forever()
PY

PORT=$(python3 - <<'PY'
import socket
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    print(sock.getsockname()[1])
PY
)
python3 "$ROOT/https-server.py" "$ORIGIN" "$PORT" "$ROOT/tls.crt" "$ROOT/tls.key" \
    > "$ROOT/http.log" 2>&1 &
SERVER_PID=$!
sleep 1
ORIGIN_URL=https://127.0.0.1:$PORT

run_client() {
    HOME="$ROOT/home" XDG_CONFIG_HOME="$ROOT/home/config" XDG_DATA_HOME="$ROOT/home/data" \
        SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" "$@"
}

run_server() {
    HOME="$ROOT/home" XDG_CONFIG_HOME="$ROOT/home/config" XDG_DATA_HOME="$ROOT/home/data" \
        SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" "$@"
}

mkdir -p "$ROOT/home"

# An unconfigured source copy must fail closed before it can fetch an artifact.
# Root is allowed only for explicit disposable development fixtures, so the
# root guard is the expected earlier failure in that environment.
if [ "$(id -u)" = 0 ]; then
    if HOME="$ROOT/home" SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" install --development --origin "$ORIGIN_URL" \
        >/dev/null 2>"$ROOT/no-key.err"; then
        fail "an installer without a pinned key unexpectedly succeeded"
    fi
    grep -F 'explicit local --public-key' "$ROOT/no-key.err" >/dev/null || fail "root fixture key error was not actionable"
else
    if HOME="$ROOT/home" SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" install --origin "$ORIGIN_URL" \
        >/dev/null 2>"$ROOT/no-key.err"; then
        fail "an installer without a pinned key unexpectedly succeeded"
    fi
    grep -F 'no pinned release public key' "$ROOT/no-key.err" >/dev/null || fail "missing-key error was not actionable"
fi

if [ "$(id -u)" = 0 ]; then
    if HOME="$ROOT/home" SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" install --public-key "$ROOT/public-key.pem" \
        --origin "$ORIGIN_URL" --no-start >/dev/null 2>"$ROOT/root-refusal.err"; then
        fail "root installation was not refused"
    fi
    grep -F 'refusing an ordinary installation as root' "$ROOT/root-refusal.err" >/dev/null || fail "root refusal missing"
fi

# Development trust requires an explicit local key and the development switch.
if [ "$(id -u)" = 0 ]; then
    :
elif run_client install --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" >/dev/null 2>"$ROOT/no-dev.err"; then
    fail "development manifest was accepted without --development"
else
    grep -F 'external public keys require --development' "$ROOT/no-dev.err" >/dev/null || fail "development rejection missing"
fi

PINNED_APP=$ROOT/pinned-app
run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --release-version 0.6.0 --install-root "$PINNED_APP" \
    --config-root "$ROOT/pinned-config" --data-root "$ROOT/pinned-data" \
    --systemd-user-dir "$ROOT/pinned-units" --no-start >/dev/null 2>"$ROOT/pinned.err"
[ "$("$PINNED_APP/current/bin/Skillhold.Agent" --version)" = pinned-agent ] ||
    fail "pinned release did not use its versioned manifest and artifact directory"

# The hosted script must remain standalone when read from stdin. Its embedded
# fingerprint implementation also rejects oversized sparse files before reading.
PIPE_APP=$ROOT/piped-app
cat "$INSTALLER" | HOME="$ROOT/home" XDG_CONFIG_HOME="$ROOT/home/config" XDG_DATA_HOME="$ROOT/home/data" \
    SKILLHOLD_NO_SYSTEMD=1 sh -s -- install --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$PIPE_APP" \
    --config-root "$ROOT/piped-config" --data-root "$ROOT/piped-data" \
    --systemd-user-dir "$ROOT/piped-units" --no-start >"$ROOT/piped.out" 2>"$ROOT/piped.err"
assert_file "$PIPE_APP/current/bin/Skillhold.Agent"
grep -F 'bootstrap was piped' "$ROOT/piped.err" >/dev/null || fail "piped bootstrap was not exercised"
run_piped_lifecycle() {
    run_client "$@" --install-root "$PIPE_APP" --config-root "$ROOT/piped-config" \
        --data-root "$ROOT/piped-data" --systemd-user-dir "$ROOT/piped-units" --no-start
}
run_piped_lifecycle repair >/dev/null 2>"$ROOT/piped-repair.err"
truncate -s 2147483649 "$PIPE_APP/current/oversized-fixture"
if run_piped_lifecycle repair >/dev/null 2>"$ROOT/oversized-repair.err"; then
    fail "repair accepted an oversized release"
fi
grep -F 'too many files or bytes' "$ROOT/oversized-repair.err" >/dev/null || fail "repair size bound missing"
if run_piped_lifecycle install --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" >/dev/null 2>"$ROOT/oversized-install.err"; then
    fail "reinstall accepted an oversized release"
fi
grep -F 'too many files or bytes' "$ROOT/oversized-install.err" >/dev/null || fail "reinstall size bound missing"
run_piped_lifecycle uninstall >/dev/null 2>"$ROOT/oversized-uninstall.err"
assert_file "$PIPE_APP/releases/0.6.0/oversized-fixture"
grep -F 'too many files or bytes' "$ROOT/oversized-uninstall.err" >/dev/null || fail "uninstall size bound missing"
rm "$PIPE_APP/current/oversized-fixture"
run_piped_lifecycle uninstall >/dev/null 2>"$ROOT/piped-uninstall.err"
[ ! -e "$PIPE_APP" ] || fail "verified piped release survived uninstall"

run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --no-start >"$ROOT/client-install.out" 2>"$ROOT/client-install.err"
CLIENT_DATA=$ROOT/home/data/skillhold
CLIENT_CONFIG=$ROOT/home/config/skillhold
CLIENT_APP=$CLIENT_DATA/app
assert_file "$CLIENT_APP/releases/0.6.0/bin/Skillhold.Agent"
assert_link "$CLIENT_APP/current"
assert_file "$ROOT/home/config/systemd/user/skillhold-agent.service"
grep -F -- '--config-root' "$ROOT/home/config/systemd/user/skillhold-agent.service" >/dev/null || fail "client unit has no explicit config root"
grep -F -- '--data-root' "$ROOT/home/config/systemd/user/skillhold-agent.service" >/dev/null || fail "client unit has no explicit data root"
# Repair must not register an executable outside this installation, nested
# below a version, or in an unmarked version directory.
ORIGINAL_CURRENT=$(readlink "$CLIENT_APP/current")
mkdir -p "$ROOT/foreign/bin" "$CLIENT_APP/releases/unmarked/bin" "$CLIENT_APP/releases/0.6.0/nested/bin"
for candidate in "$ROOT/foreign" "$CLIENT_APP/releases/unmarked" "$CLIENT_APP/releases/0.6.0/nested"; do
    cp "$CLIENT_APP/current/bin/Skillhold.Agent" "$candidate/bin/Skillhold.Agent"
done
UNIT_BEFORE=$(sha256sum "$ROOT/home/config/systemd/user/skillhold-agent.service")
for candidate in "$ROOT/foreign" "$CLIENT_APP/releases/unmarked" "$CLIENT_APP/releases/0.6.0/nested"; do
    rm "$CLIENT_APP/current"
    ln -s "$candidate" "$CLIENT_APP/current"
    if run_client repair --no-start >/dev/null 2>"$ROOT/unsafe-repair.err"; then
        fail "repair registered an unsafe active release: $candidate"
    fi
    [ "$(sha256sum "$ROOT/home/config/systemd/user/skillhold-agent.service")" = "$UNIT_BEFORE" ] ||
        fail "unsafe repair rewrote the unit"
done
rm "$CLIENT_APP/current"
ln -s "$ORIGINAL_CURRENT" "$CLIENT_APP/current"
rm -rf "$CLIENT_APP/releases/unmarked" "$CLIENT_APP/releases/0.6.0/nested"

run_client repair --no-start >"$ROOT/repair.out" 2>"$ROOT/repair.err"
grep -F 'repaired the skillhold-agent.service registration' "$ROOT/repair.out" >/dev/null || fail "repair did not complete"
HOME="$ROOT/home" XDG_CONFIG_HOME="$ROOT/home/config" XDG_DATA_HOME="$ROOT/home/data" \
    SKILLHOLD_NO_SYSTEMD=1 "$CLIENT_APP/bin/skillhold-install" status --no-systemd >"$ROOT/helper-status.out"
grep -F 'Component: client' "$ROOT/helper-status.out" >/dev/null || fail "retained lifecycle helper did not run"

# An available disposable user manager records actual lifecycle calls. Pairing
# is performed by the package fixture, so no real device is enrolled.
mkdir -p "$ROOT/mock-bin"
cat > "$ROOT/mock-bin/systemctl" <<'SHMOCK'
#!/bin/sh
printf '%s\n' "$*" >> "$SYSTEMCTL_LOG"
for unit do :; done
# A genuinely unavailable manager cannot answer activity queries either.
if [ "${SYSTEMCTL_MANAGER_UNAVAILABLE:-0}" = 1 ]; then
    printf '%s\n' 'Failed to connect to bus: No medium found' >&2
    exit 1
fi
case "$*" in
    *FragmentPath,DropInPaths*)
        SYSTEMCTL_SHOW_ARGS="$*" python3 - "$SYSTEMCTL_UNIT_DIR/$unit" <<'PYSHOW'
import os, pathlib, shlex, sys
p = pathlib.Path(sys.argv[1])
lines = p.read_text().splitlines()
def show_quote(value):
    if not any(c.isspace() or c in '"\\`$' or ord(c) < 32 or ord(c) == 127 for c in value):
        return value
    escaped = []
    for c in value:
        if c in '"\\`$': escaped.append('\\' + c)
        elif ord(c) < 32 or ord(c) == 127: escaped.append('\\%03o' % ord(c))
        else: escaped.append(c)
    return '"' + ''.join(escaped) + '"'
print('FragmentPath=' + str(p))
if '--all' in os.environ['SYSTEMCTL_SHOW_ARGS'].split() or os.environ.get('SYSTEMCTL_DROPINS'):
    print('DropInPaths=' + os.environ.get('SYSTEMCTL_DROPINS',''))
print('User=' + os.environ.get('SYSTEMCTL_EFFECTIVE_USER', 'root'))
environment = [shlex.split(line.split('=',1)[1])[0].replace('%%', '%') for line in lines if line.startswith('Environment=')]
print('Environment=' + os.environ.get('SYSTEMCTL_EFFECTIVE_ENVIRONMENT', ' '.join(show_quote(item) for item in environment)))
if os.environ.get('SYSTEMCTL_ENVIRONMENT_FILES'):
    print('EnvironmentFiles=' + os.environ['SYSTEMCTL_ENVIRONMENT_FILES'])
if '--all' in os.environ['SYSTEMCTL_SHOW_ARGS'].split():
    for key in ('PassEnvironment','UnsetEnvironment'): print(key + '=')
if os.environ.get('SYSTEMCTL_DUPLICATE_PROPERTY'): print('User=root')
argv = [item.replace('%%', '%') for item in shlex.split(next(line.split('=',1)[1] for line in lines if line.startswith('ExecStart=')))]
argv[0] = os.environ.get('SYSTEMCTL_EFFECTIVE_EXECUTABLE', argv[0])
print('ExecStart={ path=' + argv[0] + ' ; argv[]=' + ' '.join(argv) + ' ; ignore_errors=no ; }')
PYSHOW
        exit 0 ;;
    *FragmentPath*) printf '%s/%s\n' "$SYSTEMCTL_UNIT_DIR" "$unit"; exit 0 ;;
    *is-active*) printf '%s\n' "${SYSTEMCTL_ACTIVE_STATE:-inactive}"; exit 3 ;;
    *is-enabled*) printf '%s\n' "${SYSTEMCTL_ENABLED_STATE:-disabled}"; exit 1 ;;
    *show-environment*) exit "${SYSTEMCTL_AVAILABLE_EXIT:-0}" ;;
    *daemon-reload*) exit "${SYSTEMCTL_RELOAD_EXIT:-0}" ;;
    *'stop skillhold-agent.service'*)
        if [ -n "${SYSTEMCTL_REFRESH_APP:-}" ]; then
            ln -s "$SYSTEMCTL_REFRESH_APP/releases/0.7.0-dev.changed" "$SYSTEMCTL_REFRESH_APP/current.switch"
            mv -fT "$SYSTEMCTL_REFRESH_APP/current.switch" "$SYSTEMCTL_REFRESH_APP/current"
        fi
        if [ -n "${SYSTEMCTL_RACE_STATE:-}" ]; then
            printf '%s\n' '{"state":"restarting"}' > "$SYSTEMCTL_RACE_STATE/update-journal.json"
        fi
        exit "${SYSTEMCTL_STOP_EXIT:-0}" ;;
    *'stop skillhold-updater.service'*)
        if [ -n "${SYSTEMCTL_HELPER_RACE_STATE:-}" ]; then
            printf '%s\n' '{"state":"rolling-back"}' > "$SYSTEMCTL_HELPER_RACE_STATE/update-journal.json"
        fi ;;

esac
exit 0
SHMOCK
# The manager fixture represents a non-root enrolled user, including when the
# test runner itself is root. Production root protection remains tested above.
cat > "$ROOT/mock-bin/id" <<'SHID'
#!/bin/sh
if [ "$*" = -u ]; then
    printf '%s\n' 1000
else
    /usr/bin/id "$@"
fi
SHID
chmod 755 "$ROOT/mock-bin/systemctl" "$ROOT/mock-bin/id"
run_lifecycle() {
    HOME="$ROOT/home" XDG_CONFIG_HOME="$ROOT/home/config" XDG_DATA_HOME="$ROOT/home/data" \
        PATH="$ROOT/mock-bin:$PATH" SYSTEMCTL_LOG="$ROOT/systemctl.log" SKILLHOLD_NO_SYSTEMD=0 \
        "$INSTALLER" "$@"
}
# Empty discovery overrides use defaults and remain omitted after reload.
XDG_CONFIG_HOME= XDG_DATA_HOME= CODEX_HOME= CLAUDE_CONFIG_DIR= OPENCODE_CONFIG_DIR= OPENCODE_CONFIG= XDG_STATE_HOME= \
    HOME="$ROOT/home" PATH="$ROOT/mock-bin:$PATH" SYSTEMCTL_LOG="$ROOT/systemctl.log" SKILLHOLD_NO_SYSTEMD=0 \
    "$INSTALLER" install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --install-root "$ROOT/empty-app" --config-root "$ROOT/empty-config" \
    --data-root "$ROOT/empty-data" --systemd-user-dir "$ROOT/empty-units" --no-start >/dev/null
run_lifecycle repair --install-root "$ROOT/empty-app" --no-start >/dev/null
python3 - "$ROOT/empty-app/install-context.json" "$ROOT/empty-units/skillhold-agent.service" <<'PYEMPTY'
import json, pathlib, sys
v = json.load(open(sys.argv[1]))
assert v['environment']['PATH']
assert set(v['environment']) == {'PATH'}
unit = pathlib.Path(sys.argv[2]).read_text()
assert 'Environment="PATH=' in unit
assert 'Environment="XDG_CONFIG_HOME=' not in unit
assert 'Environment="CODEX_HOME=' not in unit
PYEMPTY

# A fresh unavailable-manager failure leaves no state and permits foreground retry.
if SYSTEMCTL_MANAGER_UNAVAILABLE=1 run_lifecycle install --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/fresh-app" \
    --config-root "$ROOT/fresh-config" --data-root "$ROOT/fresh-data" \
    --systemd-user-dir "$ROOT/fresh-units" >/dev/null 2>"$ROOT/fresh.err"; then fail "fresh unavailable manager succeeded"; fi
grep -F 'no install state has been written. Retry with --no-systemd' "$ROOT/fresh.err" >/dev/null || fail "fresh fallback advice missing"
for path in "$ROOT/fresh-app" "$ROOT/fresh-config" "$ROOT/fresh-data" "$ROOT/fresh-units"; do
    [ ! -e "$path" ] && [ ! -L "$path" ] || fail "fresh preflight wrote install artifacts"
done
SYSTEMCTL_MANAGER_UNAVAILABLE=1 run_lifecycle install --no-systemd --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/fresh-app" \
    --config-root "$ROOT/fresh-config" --data-root "$ROOT/fresh-data" \
    --systemd-user-dir "$ROOT/fresh-units" >/dev/null
python3 - "$ROOT/fresh-app/install-context.json" <<'PYFRESH'
import json, sys
v = json.load(open(sys.argv[1]))
assert v['scope'] == 'none' and v['registrationComplete']
PYFRESH

# An incomplete first installation can fall back only after manager verification.
# Unavailable-manager errors provide no evidence that registration is absent.
if SYSTEMCTL_RELOAD_EXIT=1 run_lifecycle install --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/retry-app" \
    --config-root "$ROOT/retry-config" --data-root "$ROOT/retry-data" \
    --systemd-user-dir "$ROOT/retry-units" >/dev/null 2>"$ROOT/retry.err"; then fail "failed daemon-reload succeeded"; fi
grep -F 'daemon-reload failed' "$ROOT/retry.err" >/dev/null || fail "late registration failure missing"
RETRY_CONTEXT_BEFORE=$(sha256sum "$ROOT/retry-app/install-context.json")
if SYSTEMCTL_MANAGER_UNAVAILABLE=1 run_lifecycle install --no-systemd --install-root "$ROOT/retry-app" >/dev/null 2>&1; then fail "fallback bypassed unavailable manager"; fi
[ "$(sha256sum "$ROOT/retry-app/install-context.json")" = "$RETRY_CONTEXT_BEFORE" ] || fail "unverified fallback changed context"
printf '%s\n' synthetic-enrollment > "$ROOT/retry-config/device.json"
if run_lifecycle install --no-systemd --install-root "$ROOT/retry-app" >/dev/null 2>&1; then fail "fallback bypassed prior enrollment"; fi
rm "$ROOT/retry-config/device.json"
if SYSTEMCTL_ACTIVE_STATE=active run_lifecycle install --no-systemd --install-root "$ROOT/retry-app" >/dev/null 2>&1; then fail "fallback bypassed active service"; fi
if SYSTEMCTL_ENABLED_STATE=enabled run_lifecycle install --no-systemd --install-root "$ROOT/retry-app" >/dev/null 2>&1; then fail "fallback bypassed enabled service"; fi
run_lifecycle install --no-systemd --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/retry-app" >/dev/null
python3 - "$ROOT/retry-app/install-context.json" <<'PYRETRY'
import json, sys
v = json.load(open(sys.argv[1]))
assert v['scope'] == 'none' and v['registrationComplete']
PYRETRY

# Explicit root ownership uses the mocked system manager, independently of HTTP
# and development trust. No host account or system unit is touched.
mkdir -p "$ROOT/root-bin" "$ROOT/root-home"
cp "$ROOT/mock-bin/systemctl" "$ROOT/root-bin/systemctl"
run_root() {
    HOME="$ROOT/root-home/" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
        SKILLHOLD_NO_SYSTEMD=0 SYSTEMCTL_UNIT_DIR="$ROOT/root-units" "$INSTALLER" "$@"
}
: > "$ROOT/root-systemctl.log"
run_root install --allow-root --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/root-app" \
    --config-root "$ROOT/root-config" --data-root "$ROOT/root-data" \
    --systemd-system-dir "$ROOT/root-units" >/dev/null
# A packaged production bootstrap permits root only through the separate opt-in.
mkdir -p "$ORIGIN/root-production" "$ROOT/root-production-package/bin/updater"
cp "$CLIENT_PACKAGE/bin/Skillhold.Agent" "$ROOT/root-production-package/bin/Skillhold.Agent"
printf '%s\n' '#!/bin/sh' 'exit 0' > "$ROOT/root-production-package/bin/updater/Skillhold.Updater"
chmod 755 "$ROOT/root-production-package/bin/updater/Skillhold.Updater"
tar -C "$ROOT/root-production-package" -czf "$ORIGIN/root-production/Skillhold.Agent-linux-x64.tar.gz" bin
python3 - "$ORIGIN/release.json" "$ORIGIN/root-production" "$INSTALLER" "$ROOT/public-key.pem" "$ROOT/root-production-install.sh" <<'PYROOTPROD'
import hashlib, json, pathlib, sys
original, directory, installer, key, output = map(pathlib.Path, sys.argv[1:])
v = json.loads(original.read_text())
v['trust'] = 'production'
archive = directory / 'Skillhold.Agent-linux-x64.tar.gz'
a = next(a for a in v['artifacts'] if a['component'] == 'client')
a.update(sha256=hashlib.sha256(archive.read_bytes()).hexdigest(), sizeBytes=archive.stat().st_size)
(directory / 'release.json').write_text(json.dumps(v))
output.write_text(installer.read_text().replace('__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__', key.read_text().strip()))
PYROOTPROD
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 \
    "$ORIGIN/root-production/release.json" | openssl base64 -A > "$ORIGIN/root-production/release.sig"
# A failed root registration must not turn its shared system directory into
# foreground output. Both companion registrations and unrelated files survive.
mkdir -p "$ROOT/root-partial-units"
chmod 755 "$ROOT/root-partial-units"
printf '%s\n' unrelated-unit > "$ROOT/root-partial-units/unrelated.service"
run_root_partial() {
    HOME="$ROOT/root-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-partial-systemctl.log" \
        SYSTEMCTL_UNIT_DIR="$ROOT/root-partial-units" sh "$ROOT/root-production-install.sh" install \
        --allow-root --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL/root-production" \
        --install-root "$ROOT/root-partial-app" --config-root "$ROOT/root-partial-config" \
        --data-root "$ROOT/root-partial-data" "$@"
}
if SYSTEMCTL_RELOAD_EXIT=1 run_root_partial --systemd-system-dir "$ROOT/root-partial-units" \
    >/dev/null 2>"$ROOT/root-partial.err"; then fail "root partial registration succeeded"; fi
grep -F 'daemon-reload failed' "$ROOT/root-partial.err" >/dev/null || fail "root partial failure missed registration"
cp -pR "$ROOT/root-partial-units" "$ROOT/root-partial-units.saved"
cp -p "$ROOT/root-partial-config/update-config.json" "$ROOT/root-partial-update.saved"
printf '%s\n' synthetic-pending-edit > "$ROOT/root-partial-data/preserved"
: > "$ROOT/root-partial-systemctl.log"
run_root_partial --no-systemd >/dev/null 2>"$ROOT/root-partial-foreground.err"
python3 - "$ROOT/root-partial-app" "$ROOT/root-partial-units" <<'PYROOTPARTIAL'
import json, pathlib, stat, sys
root, shared = map(pathlib.Path, sys.argv[1:])
v = json.loads((root / 'install-context.json').read_text())
assert v['scope'] == 'none' and v['registrationComplete'] and v['allowRoot']
assert v['unitDirectory'] == str(root / 'foreground-units')
assert stat.S_IMODE(shared.stat().st_mode) == 0o755
assert stat.S_IMODE(pathlib.Path(v['unitDirectory']).stat().st_mode) == 0o700
unit = pathlib.Path(v['unitDirectory']) / 'skillhold-agent.service'
assert stat.S_IMODE(unit.stat().st_mode) == 0o600
assert 'User=root' not in unit.read_text()
assert not (unit.parent / 'skillhold-updater.service').exists()
PYROOTPARTIAL
diff -r "$ROOT/root-partial-units.saved" "$ROOT/root-partial-units" || fail "foreground fallback changed shared unit contents"
cmp "$ROOT/root-partial-update.saved" "$ROOT/root-partial-config/update-config.json" || fail "foreground fallback changed retained updater configuration"
grep -Fx synthetic-pending-edit "$ROOT/root-partial-data/preserved" >/dev/null || fail "foreground fallback changed pending data"
for unit in skillhold-agent.service skillhold-updater.service; do
    for operation in is-active is-enabled; do
        grep -Fx -- "--system $operation $unit" "$ROOT/root-partial-systemctl.log" >/dev/null || fail "fallback did not verify $unit $operation"
    done
done
if grep -E -- '--(system|user) (start|stop|restart|enable|disable|daemon-reload)' "$ROOT/root-partial-systemctl.log" >/dev/null; then
    fail "foreground fallback changed manager registration"
fi
grep -F 'no background service was started' "$ROOT/root-partial-foreground.err" >/dev/null || fail "partial foreground startup was dishonest"
# Retained helpers must keep using the private foreground context on repair.
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-partial-systemctl.log" \
    "$ROOT/root-partial-app/bin/skillhold-install" repair >/dev/null 2>&1
diff -r "$ROOT/root-partial-units.saved" "$ROOT/root-partial-units" || fail "foreground repair changed shared registrations"

# Precreated empty roots are fresh in both scopes, including signed HTTPS root
# installs. A missing manager must not strand a foreground retry with context.
for empty_scope in user root; do
    empty_prefix=$ROOT/precreated-$empty_scope
    mkdir "$empty_prefix-app"
    if [ "$empty_scope" = root ]; then
        empty_home=$ROOT/root-home
        empty_bin=$ROOT/root-bin
        empty_scope_args="--allow-root --systemd-system-dir"
    else
        empty_home=$ROOT/home
        empty_bin=$ROOT/mock-bin
        empty_scope_args=--systemd-user-dir
    fi
    run_precreated() {
        HOME="$empty_home" PATH="$empty_bin:$PATH" SYSTEMCTL_LOG="$empty_prefix-systemctl.log" \
            SYSTEMCTL_UNIT_DIR="$empty_prefix-units" SKILLHOLD_NO_SYSTEMD=0 \
            SYSTEMCTL_MANAGER_UNAVAILABLE=1 sh "$ROOT/root-production-install.sh" install \
            $empty_scope_args "$empty_prefix-units" --ca-file "$ROOT/tls.crt" \
            --origin "$ORIGIN_URL/root-production" --install-root "$empty_prefix-app" \
            --config-root "$empty_prefix-config" --data-root "$empty_prefix-data" "$@"
    }
    if run_precreated >/dev/null 2>"$empty_prefix.err"; then
        fail "$empty_scope precreated root ignored unavailable manager"
    fi
    grep -F 'no install state has been written. Retry with --no-systemd' "$empty_prefix.err" >/dev/null ||
        fail "$empty_scope precreated root lacks foreground retry advice"
    python3 - "$empty_prefix-app" <<'PYPRECREATED'
import pathlib, sys
assert not list(pathlib.Path(sys.argv[1]).iterdir())
PYPRECREATED
    for path in "$empty_prefix-config" "$empty_prefix-data" "$empty_prefix-units"; do
        [ ! -e "$path" ] && [ ! -L "$path" ] || fail "$empty_scope preflight wrote lifecycle state"
    done
    run_precreated --no-systemd >/dev/null
    python3 - "$empty_prefix-app/install-context.json" <<'PYPRECREATEDCONTEXT'
import json, sys
v = json.load(open(sys.argv[1]))
assert v['scope'] == 'none' and v['registrationComplete']
PYPRECREATEDCONTEXT
    if grep -E 'daemon-reload|enable|start|stop' "$empty_prefix-systemctl.log" >/dev/null; then
        fail "$empty_scope foreground retry called lifecycle manager"
    fi

    # Nonempty unowned roots remain protected, including hidden user files.
    empty_prefix=$ROOT/unowned-$empty_scope
    mkdir "$empty_prefix-app"
    printf '%s\n' synthetic-user-data > "$empty_prefix-app/.keep"
    if run_precreated --no-systemd >/dev/null 2>"$empty_prefix.err"; then
        fail "$empty_scope adopted nonempty unowned root"
    fi
    grep -F 'non-empty and not owned by Skillhold' "$empty_prefix.err" >/dev/null ||
        fail "$empty_scope unowned root refusal missing"
    [ "$(cat "$empty_prefix-app/.keep")" = synthetic-user-data ] || fail "$empty_scope changed unowned data"
    [ ! -e "$empty_prefix-app/.skillhold-install-root" ] || fail "$empty_scope marked unowned root"
done
HOME="$ROOT/root-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" sh "$ROOT/root-production-install.sh" install \
    --allow-root --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL/root-production" \
    --install-root "$ROOT/root-production-app" --config-root "$ROOT/root-production-config" \
    --data-root "$ROOT/root-production-data" --systemd-system-dir "$ROOT/root-production-units" >/dev/null
for unit in skillhold-agent.service skillhold-updater.service; do
    grep -Fx 'User=root' "$ROOT/root-production-units/$unit" >/dev/null || fail "production unit lacks root account"
    grep -Fx "Environment=\"HOME=$ROOT/root-home\"" "$ROOT/root-production-units/$unit" >/dev/null || fail "production unit lacks HOME"
    grep -Fx 'After=network.target' "$ROOT/root-production-units/$unit" >/dev/null || fail "system unit has wrong ordering"
    if command -v systemd-analyze >/dev/null 2>&1; then
        systemd-analyze verify "$ROOT/root-production-units/$unit" > "$ROOT/unit-verify.out" 2>&1 || fail "system unit failed offline verification"
    fi
done
python3 - "$ROOT/root-production-config/update-config.json" "$ROOT/root-home" <<'PYROOTMETA'
import json, pathlib, sys
v = json.loads(pathlib.Path(sys.argv[1]).read_text())
assert v['lifecycle'] == 'systemd-system' and v['accountHome'] == sys.argv[2]
assert pathlib.Path(v['stateRoot']).is_dir()
PYROOTMETA
# Field order is irrelevant, and context values are never evaluated as shell.
python3 - "$ROOT/root-production-app/install-context.json" "$ROOT/context-executed" <<'PYFIELDS'
import json, pathlib, sys
path = pathlib.Path(sys.argv[1])
value = json.loads(path.read_text())
value['environment']['OPENCODE_CONFIG'] = '$(touch ' + sys.argv[2] + ')'
path.write_text(json.dumps(dict(reversed(list(value.items())))))
PYFIELDS
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" "$ROOT/root-production-app/bin/skillhold-install" status >/dev/null
[ ! -e "$ROOT/context-executed" ] || fail "executed context data"
python3 - "$ROOT/root-production-app/install-context.json" <<'PYRESTOREFIELD'
import json, pathlib, sys
path = pathlib.Path(sys.argv[1])
value = json.loads(path.read_text())
del value['environment']['OPENCODE_CONFIG']
path.write_text(json.dumps(value))
PYRESTOREFIELD
# A stale fixed-name temporary file never blocks context replacement.
printf '%s\n' interrupted > "$ROOT/root-production-app/install-context.tmp"
python3 - "$INSTALLER" "$ROOT/context-write-failure" <<'PYWRITEFAIL'
import json, os, pathlib, sys
source = pathlib.Path(sys.argv[1]).read_text()
root = pathlib.Path(sys.argv[2])
root.mkdir(mode=0o700)
path = root / 'install-context.json'
path.write_text('{"registrationComplete":true}')
path.chmod(0o600)
before = path.read_bytes()
body = source.split('write_install_context() {',1)[1].split("<<'PYCONTEXT'\n",1)[1].split('\nPYCONTEXT',1)[0]
sys.argv = ['context', str(root), str(root), str(root), str(root), str(root), 'none', str(os.getuid()), os.environ['PATH'], '0', '', source.split("CONTEXT_ENVIRONMENT_NAMES='",1)[1].split("'",1)[0]]
original = pathlib.Path.replace
def fail_replace(self, target):
    assert self.stat().st_mode & 0o077 == 0
    raise OSError('synthetic replacement failure')
pathlib.Path.replace = fail_replace
try:
    try: exec(compile(body, '<context-writer>', 'exec'), {})
    except OSError: pass
    else: raise AssertionError('replacement unexpectedly succeeded')
finally:
    pathlib.Path.replace = original
assert path.read_bytes() == before
assert not list(root.glob('.install-context-*'))
PYWRITEFAIL
ROOT_PRODUCTION_PATH=$(sed -n '/Environment="PATH=/p' "$ROOT/root-production-units/skillhold-agent.service")
for operation in install repair; do
    HOME="$ROOT/other-home" PATH="$ROOT/root-bin:/usr/bin:/bin" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
        SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" sh "$ROOT/root-production-install.sh" "$operation" \
        --install-root "$ROOT/root-production-app" --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL/root-production" --no-start >/dev/null
    [ "$(sed -n '/Environment="PATH=/p' "$ROOT/root-production-units/skillhold-agent.service")" = "$ROOT_PRODUCTION_PATH" ] || fail "refresh changed intended PATH"
done
# A conflicting recovery fragment prevents even stopping the agent.
cp "$ROOT/root-production-units/skillhold-updater.service" "$ROOT/updater.saved"
sed '/^\[Service\]/a\User=nobody' "$ROOT/updater.saved" > "$ROOT/root-production-units/skillhold-updater.service"
: > "$ROOT/root-systemctl.log"
if HOME="$ROOT/root-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" "$ROOT/root-production-app/bin/skillhold-install" stop >/dev/null 2>&1; then
    fail "agent stop accepted conflicting recovery service"
fi
if grep -E -- '--system (start|stop|restart|enable|disable)' "$ROOT/root-systemctl.log" >/dev/null; then
    fail "mutated a root service before checking its companion"
fi
cp "$ROOT/updater.saved" "$ROOT/root-production-units/skillhold-updater.service"
rm "$ROOT/root-production-units/skillhold-updater.service"
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" "$ROOT/root-production-app/bin/skillhold-install" repair >/dev/null
assert_file "$ROOT/root-production-units/skillhold-updater.service"
if HOME="$ROOT/root-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/shadow-units" "$ROOT/root-production-app/bin/skillhold-install" start >/dev/null 2>&1; then
    fail "root lifecycle accepted a shadowed unit"
fi
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/root-production-units" "$ROOT/root-production-app/bin/skillhold-install" uninstall >/dev/null
assert_file "$ROOT/root-production-config/release-public-key.pem"

ROOT_UNIT=$ROOT/root-units/skillhold-agent.service
cp "$ROOT_UNIT" "$ROOT/unit.saved"
if SYSTEMCTL_DROPINS=/synthetic/override.conf run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted effective drop-in"; fi
if SYSTEMCTL_EFFECTIVE_USER=nobody run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted effective user override"; fi
if SYSTEMCTL_EFFECTIVE_ENVIRONMENT=HOME=/synthetic/other run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted effective HOME override"; fi
if SYSTEMCTL_EFFECTIVE_EXECUTABLE=/synthetic/other run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted effective command override"; fi

if SYSTEMCTL_ENVIRONMENT_FILES='/synthetic/env (ignore_errors=no)' run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted populated effective environment files"; fi
if SYSTEMCTL_DUPLICATE_PROPERTY=1 run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted duplicate effective property"; fi

# Exercise Unicode and octal decoding independently of the installer's existing
# POSIX-shell printable-path validation, which rejects Unicode on this host.
python3 - "$INSTALLER" <<'PYDECODE'
import pathlib, sys
source = pathlib.Path(sys.argv[1]).read_text()
code = source.split('def parse_show_words(value):', 1)[1].split('# Unit quoting escapes', 1)[0]
namespace = {}
exec('def parse_show_words(value):' + code, namespace)
parse = namespace['parse_show_words']
assert parse(r'"HOME=/space 雪\\slash\"quote\$dollar\`tick\`"') == ['HOME=/space 雪\\slash"quote$dollar`tick`']
assert parse(r'"HOME=/octal\040space"') == ['HOME=/octal space']
PYDECODE

# Effective systemd values expand %% and preserve spaces, quotes and backslashes.
SPECIAL_ROOT="$ROOT/special space\"quote\\slash% dollar\$tick\`"
SPECIAL_HOME="$SPECIAL_ROOT/home"
mkdir -p "$SPECIAL_HOME"
HOME="$SPECIAL_HOME" CODEX_HOME="$SPECIAL_ROOT/discovery λ" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/special-units" "$INSTALLER" install --allow-root --development \
    --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" \
    --install-root "$SPECIAL_ROOT/app" --config-root "$SPECIAL_ROOT/config" --data-root "$SPECIAL_ROOT/data" \
    --systemd-system-dir "$ROOT/special-units" --no-start >/dev/null
HOME="$SPECIAL_HOME" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    SYSTEMCTL_UNIT_DIR="$ROOT/special-units" "$INSTALLER" start --install-root "$SPECIAL_ROOT/app" >/dev/null
if SYSTEMCTL_EFFECTIVE_ENVIRONMENT='HOME="unterminated' run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then
    fail "accepted malformed effective environment serialization"
fi
if SYSTEMCTL_EFFECTIVE_ENVIRONMENT='HOME=/wrong HOME=/also-wrong' run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then
    fail "accepted duplicate effective HOME values"
fi

for malformed in '"HOME=bad\q"' '"HOME=bad\12"' '"HOME=bad\777"'; do
    if SYSTEMCTL_EFFECTIVE_ENVIRONMENT="$malformed" run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then
        fail "accepted malformed effective environment escape"
    fi
done

for directive in 'User=nobody' 'EnvironmentFile=/untrusted'; do
    sed "/^\[Service\]/a\\$directive" "$ROOT/unit.saved" > "$ROOT_UNIT"
    if run_root start --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "accepted conflicting $directive"; fi
    cp "$ROOT/unit.saved" "$ROOT_UNIT"
done

grep -Fx 'User=root' "$ROOT_UNIT" >/dev/null || fail "root unit has no explicit account"
grep -Fx "Environment=\"HOME=$ROOT/root-home\"" "$ROOT_UNIT" >/dev/null || fail "root unit has no home"
grep -Fx 'WantedBy=multi-user.target' "$ROOT_UNIT" >/dev/null || fail "root unit has wrong target"
if grep -F -- '--user' "$ROOT/root-systemctl.log" >/dev/null; then fail "root invoked a user manager"; fi
printf '%s\n' synthetic-enrollment > "$ROOT/root-config/device.json"
printf '%s\n' synthetic-pending-edit > "$ROOT/root-data/preserved"
for operation in status stop start restart repair; do
    HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" SYSTEMCTL_UNIT_DIR="$ROOT/root-units" \
        "$ROOT/root-app/bin/skillhold-install" "$operation" > "$ROOT/root-$operation.out"
done
grep -F "$ROOT/root-config" "$ROOT/root-status.out" >/dev/null || fail "helper used caller home"
run_root install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --install-root "$ROOT/root-app" --no-start >/dev/null
if run_root status --install-root "$ROOT/root-app" --data-root "$ROOT/wrong-data" >/dev/null 2>&1; then
    fail "root context accepted conflicting data"
fi
if run_lifecycle status --install-root "$ROOT/root-app" >/dev/null 2>&1; then
    fail "root context accepted another account"
fi
mv "$ROOT/root-app/install-context.json" "$ROOT/root-context.saved"
ln -s "$ROOT/root-context.saved" "$ROOT/root-app/install-context.json"
if run_root status --install-root "$ROOT/root-app" >/dev/null 2>&1; then fail "context accepted symlink"; fi
rm "$ROOT/root-app/install-context.json"
mv "$ROOT/root-context.saved" "$ROOT/root-app/install-context.json"
# Recorded services cannot be treated as foreground by a later caller.
: > "$ROOT/root-systemctl.log"
for operation in uninstall install; do
    if run_root "$operation" --install-root "$ROOT/root-app" --no-systemd >/dev/null 2>&1; then
        fail "recorded root lifecycle accepted no-systemd for $operation"
    fi
    if HOME="$ROOT/root-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
        SKILLHOLD_NO_SYSTEMD=1 "$INSTALLER" "$operation" --install-root "$ROOT/root-app" >/dev/null 2>&1; then
        fail "recorded root lifecycle accepted ambient no-systemd"
    fi
done
[ ! -s "$ROOT/root-systemctl.log" ] || fail "conflicting lifecycle performed service operations"
assert_file "$ROOT_UNIT"
mkdir -p "$ROOT/root-foreground-home"
HOME="$ROOT/root-foreground-home" XDG_CONFIG_HOME="$ROOT/root-foreground-home/.config" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    "$INSTALLER" install --allow-root --no-systemd --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --install-root "$ROOT/root-foreground-app" \
    --config-root "$ROOT/root-foreground-config" --data-root "$ROOT/root-foreground-data" \
    > "$ROOT/root-foreground.out" 2> "$ROOT/root-foreground.err"
assert_file "$ROOT/root-foreground-home/.config/systemd/user/skillhold-agent.service"
[ ! -e "$SKILLHOLD_SYSTEMD_SYSTEM_DIR" ] || fail "foreground installation selected the system unit directory"
grep -F 'no background service was started' "$ROOT/root-foreground.err" >/dev/null || fail "foreground startup was dishonest"
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    "$ROOT/root-foreground-app/bin/skillhold-install" status > "$ROOT/root-foreground-status.out"
grep -Fx 'Lifecycle: none' "$ROOT/root-foreground-status.out" >/dev/null || fail "foreground scope was not retained"
if run_root repair --install-root "$ROOT/root-foreground-app" --systemd-system-dir "$ROOT/root-units" >/dev/null 2>&1; then
    fail "recorded foreground context accepted system scope"
fi
HOME="$ROOT/other-home" PATH="$ROOT/root-bin:$PATH" SYSTEMCTL_LOG="$ROOT/root-systemctl.log" \
    "$INSTALLER" install --install-root "$ROOT/root-foreground-app" --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" >/dev/null 2>&1
python3 - "$ROOT/root-foreground-app/install-context.json" <<'PYROOTFOREGROUND'
import json, pathlib, sys
v = json.loads(pathlib.Path(sys.argv[1]).read_text())
assert v['scope'] == 'none' and v['allowRoot'] is True
PYROOTFOREGROUND
mkdir -p "$ROOT/unsafe-root-home"
chmod 777 "$ROOT/unsafe-root-home"
if HOME="$ROOT/unsafe-root-home" PATH="$ROOT/root-bin:$PATH" "$INSTALLER" install --allow-root --no-systemd \
    --install-root "$ROOT/unsafe-root-app" >/dev/null 2>&1; then fail "root foreground accepted unsafe HOME"; fi
[ ! -e "$ROOT/unsafe-root-app" ] || fail "unsafe root HOME refusal wrote installation"
chmod 700 "$ROOT/unsafe-root-home"

run_root uninstall --install-root "$ROOT/root-app" >/dev/null
assert_file "$ROOT/root-config/device.json"
assert_file "$ROOT/root-data/preserved"
[ ! -e "$ROOT_UNIT" ] || fail "root uninstall retained owned unit"
if run_root install --allow-root --mode server --origin "$ORIGIN_URL" >/dev/null 2>"$ROOT/root-server.err"; then
    fail "root companion opt-in changed server policy"
fi
grep -F 'refusing an ordinary installation as root' "$ROOT/root-server.err" >/dev/null || fail "root server refusal missing"

# Reinstalling a paired client omits the pairing prompt in either service scope.
# The system case starts unpaired while the user's config root is already paired.
for scope in user system; do
    prompt_root=$ROOT/prompt-$scope
    if [ "$scope" = system ]; then
        prompt_units=$ROOT/root-units
        prompt_log=$ROOT/root-systemctl.log
        run_prompt() { run_root "$@"; }
        set -- --allow-root --systemd-system-dir "$prompt_units"
    else
        prompt_units=$prompt_root/units
        prompt_log=$ROOT/systemctl.log
        run_prompt() { run_lifecycle "$@"; }
        set -- --systemd-user-dir "$prompt_units"
    fi
    set -- install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
        --origin "$ORIGIN_URL" --install-root "$prompt_root/app" --config-root "$prompt_root/config" \
        --data-root "$prompt_root/data" "$@"
    run_prompt "$@" >"$prompt_root.out"
    grep -F 'pair with: ' "$prompt_root.out" >/dev/null || fail "unpaired $scope install omitted the pairing prompt"
    printf '%s\n' synthetic-enrollment >"$prompt_root/config/device.json"
    run_prompt uninstall --install-root "$prompt_root/app" >/dev/null
    [ ! -e "$prompt_units/skillhold-agent.service" ] || fail "$scope uninstall kept its unit"
    : >"$prompt_log"
    run_prompt "$@" >"$prompt_root.out"
    grep -F 'client installed at ' "$prompt_root.out" >/dev/null || fail "paired $scope reinstall did not complete"
    ! grep -F 'pair with: ' "$prompt_root.out" >/dev/null || fail "paired $scope reinstall asked to pair again"
    grep -Fx synthetic-enrollment "$prompt_root/config/device.json" >/dev/null || fail "$scope reinstall changed enrollment"
    assert_file "$prompt_units/skillhold-agent.service"
    grep -Fx -- "--$scope enable --now skillhold-agent.service" "$prompt_log" >/dev/null ||
        fail "paired $scope reinstall did not start its service"
done

for pairing in plain paired; do
    : > "$ROOT/systemctl.log"
    if [ "$pairing" = paired ]; then
        set -- --pair --server https://pairing.invalid
    else
        set --
    fi
    run_lifecycle install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
        --origin "$ORIGIN_URL" --install-root "$ROOT/lifecycle-app" \
        --config-root "$ROOT/lifecycle-config" --data-root "$ROOT/lifecycle-data" \
        --systemd-user-dir "$ROOT/lifecycle-units" --no-start "$@" >/dev/null
    if grep -E 'enable|start' "$ROOT/systemctl.log" >/dev/null; then
        fail "--no-start enabled or started the $pairing installation"
    fi
    grep -F 'daemon-reload' "$ROOT/systemctl.log" >/dev/null || fail "unit was not reloaded"
done
: > "$ROOT/systemctl.log"
run_lifecycle repair --install-root "$ROOT/lifecycle-app" --config-root "$ROOT/lifecycle-config" \
    --data-root "$ROOT/lifecycle-data" --systemd-user-dir "$ROOT/lifecycle-units" >/dev/null
grep -F 'enable --now skillhold-agent.service' "$ROOT/systemctl.log" >/dev/null ||
    fail "ordinary repair did not enable and start the unit"

# A failed stop leaves the lifecycle unit, helper and verified release intact.
# An inaccessible real user manager cannot prove the service stopped either.
printf '%s\n' '# Managed by Skillhold installer v1' \
    "ExecStart=\"$ROOT/lifecycle-app/updater/Skillhold.Updater\" --config-root \"$ROOT/lifecycle-config\"" \
    > "$ROOT/lifecycle-units/skillhold-updater.service"
printf '%s\n' '{"fixture":true}' > "$ROOT/lifecycle-config/update-config.json"
if SYSTEMCTL_AVAILABLE_EXIT=1 run_lifecycle uninstall --install-root "$ROOT/lifecycle-app" \
    --config-root "$ROOT/lifecycle-config" --data-root "$ROOT/lifecycle-data" \
    --systemd-user-dir "$ROOT/lifecycle-units" >/dev/null 2>"$ROOT/unavailable-stop.err"; then
    fail "uninstall succeeded without an available user manager"
fi
grep -F 'cannot verify' "$ROOT/unavailable-stop.err" >/dev/null || fail "unavailable manager error missing"
assert_file "$ROOT/lifecycle-units/skillhold-agent.service"
assert_file "$ROOT/lifecycle-app/current/bin/Skillhold.Agent"

if SYSTEMCTL_STOP_EXIT=1 run_lifecycle uninstall --install-root "$ROOT/lifecycle-app" \
    --config-root "$ROOT/lifecycle-config" --data-root "$ROOT/lifecycle-data" \
    --systemd-user-dir "$ROOT/lifecycle-units" >/dev/null 2>"$ROOT/failed-stop.err"; then
    fail "uninstall succeeded after a failed stop"
fi
grep -F 'could not stop' "$ROOT/failed-stop.err" >/dev/null || fail "failed stop error missing"
assert_file "$ROOT/lifecycle-units/skillhold-updater.service"
assert_file "$ROOT/lifecycle-config/update-config.json"
assert_file "$ROOT/lifecycle-units/skillhold-agent.service"
assert_file "$ROOT/lifecycle-app/current/bin/Skillhold.Agent"
assert_file "$ROOT/lifecycle-app/bin/skillhold-install"
# A rejected uninstall retains recovery and never disables registration.
mkdir -p "$ROOT/lifecycle-data/state"
assert_recovery_retained() {
    assert_file "$ROOT/lifecycle-units/skillhold-updater.service"
    assert_file "$ROOT/lifecycle-units/skillhold-agent.service"
    assert_file "$ROOT/lifecycle-config/update-config.json"
    assert_file "$ROOT/lifecycle-app/current/bin/Skillhold.Agent"
    assert_file "$ROOT/lifecycle-app/bin/skillhold-install"
    if grep -F 'disable' "$ROOT/systemctl.log" >/dev/null; then
        fail "rejected uninstall disabled recovery registration"
    fi
}
reject_update_uninstall() {
    RECOVERY_BEFORE=$(sha256sum "$ROOT/lifecycle-units/skillhold-updater.service" \
        "$ROOT/lifecycle-units/skillhold-agent.service" "$ROOT/lifecycle-config/update-config.json" \
        "$ROOT/lifecycle-app/current/bin/Skillhold.Agent" "$ROOT/lifecycle-app/bin/skillhold-install")
    : > "$ROOT/systemctl.log"
    if run_lifecycle uninstall --install-root "$ROOT/lifecycle-app" --config-root "$ROOT/lifecycle-config" \
        --data-root "$ROOT/lifecycle-data" --systemd-user-dir "$ROOT/lifecycle-units" \
        >/dev/null 2>"$ROOT/update-uninstall.err"; then
        fail "uninstall accepted pending or unreadable update state"
    fi
    grep -F 'Resume or repair the update' "$ROOT/update-uninstall.err" >/dev/null ||
        fail "update recovery rejection missing"
    assert_recovery_retained
    [ "$(sha256sum "$ROOT/lifecycle-units/skillhold-updater.service" \
        "$ROOT/lifecycle-units/skillhold-agent.service" "$ROOT/lifecycle-config/update-config.json" \
        "$ROOT/lifecycle-app/current/bin/Skillhold.Agent" "$ROOT/lifecycle-app/bin/skillhold-install")" = "$RECOVERY_BEFORE" ] ||
        fail "rejected uninstall changed recovery registration, configuration or binaries"
}
for checkpoint in downloading verifying staged quiescing restarting rolling-back; do
    printf '{"state":"%s"}\n' "$checkpoint" > "$ROOT/lifecycle-data/state/update-journal.json"
    reject_update_uninstall
    [ ! -s "$ROOT/systemctl.log" ] || fail "pending update preflight stopped a service"
done
printf '%s\n' '{"state":"healthy"}' > "$ROOT/lifecycle-data/state/update-journal.json"
printf '%s\n' '{"synthetic":"pending"}' > "$ROOT/lifecycle-data/state/update-request.json"
reject_update_uninstall
rm "$ROOT/lifecycle-data/state/update-journal.json"
reject_update_uninstall
rm "$ROOT/lifecycle-data/state/update-request.json"
for invalid in '{' '{}' '[]' '{"state":"unknown"}'; do
    printf '%s\n' "$invalid" > "$ROOT/lifecycle-data/state/update-journal.json"
    reject_update_uninstall
done
printf '%s\n' '{"state":"healthy"}' > "$ROOT/lifecycle-data/state/update-journal.json"
chmod 000 "$ROOT/lifecycle-data/state/update-journal.json"
reject_update_uninstall
chmod 600 "$ROOT/lifecycle-data/state/update-journal.json"
chmod 000 "$ROOT/lifecycle-data/state"
reject_update_uninstall
chmod 700 "$ROOT/lifecycle-data/state"
rm "$ROOT/lifecycle-data/state/update-journal.json"
ln -s "$ROOT/missing-journal" "$ROOT/lifecycle-data/state/update-journal.json"
reject_update_uninstall
rm "$ROOT/lifecycle-data/state/update-journal.json"
# Either lifecycle process can persist intent after the initial clean check.
SYSTEMCTL_RACE_STATE="$ROOT/lifecycle-data/state" reject_update_uninstall
grep -F 'stop skillhold-updater.service' "$ROOT/systemctl.log" >/dev/null ||
    fail "agent stop race did not stop recovery again"
[ "$(grep -Fc 'stop skillhold-updater.service' "$ROOT/systemctl.log")" = 2 ] ||
    fail "recovery was not stopped after the agent"
rm "$ROOT/lifecycle-data/state/update-journal.json"
SYSTEMCTL_HELPER_RACE_STATE="$ROOT/lifecycle-data/state" reject_update_uninstall
rm "$ROOT/lifecycle-data/state/update-journal.json"
# A missing or foreign agent registration returns early from unit cleanup.
# Recovery can still write intent during its stop, so binary cleanup must recheck.
cp "$ROOT/lifecycle-units/skillhold-agent.service" "$ROOT/owned-agent-unit"
for registration in missing foreign mismatched; do
    case "$registration" in
        missing) rm "$ROOT/lifecycle-units/skillhold-agent.service" ;;
        foreign) printf '%s\n' '# Synthetic foreign unit' > "$ROOT/lifecycle-units/skillhold-agent.service" ;;
        mismatched)
            printf '%s\n' '# Managed by Skillhold installer v1' 'ExecStart="/synthetic/foreign/agent"' \
                > "$ROOT/lifecycle-units/skillhold-agent.service" ;;
    esac
    : > "$ROOT/systemctl.log"
    if SYSTEMCTL_HELPER_RACE_STATE="$ROOT/lifecycle-data/state" run_lifecycle uninstall \
        --install-root "$ROOT/lifecycle-app" --config-root "$ROOT/lifecycle-config" \
        --data-root "$ROOT/lifecycle-data" --systemd-user-dir "$ROOT/lifecycle-units" \
        >/dev/null 2>"$ROOT/early-return-uninstall.err"; then
        fail "uninstall deleted recovery after $registration agent registration and stop-time update intent"
    fi
    grep -F 'Resume or repair the update' "$ROOT/early-return-uninstall.err" >/dev/null ||
        fail "early-return recovery rejection missing"
    assert_file "$ROOT/lifecycle-units/skillhold-updater.service"
    assert_file "$ROOT/lifecycle-config/update-config.json"
    assert_file "$ROOT/lifecycle-app/current/bin/Skillhold.Agent"
    assert_file "$ROOT/lifecycle-app/bin/skillhold-install"
    assert_file "$ROOT/lifecycle-data/state/update-journal.json"
    if grep -F 'disable' "$ROOT/systemctl.log" >/dev/null; then
        fail "early-return rejection disabled recovery registration"
    fi
    case "$registration" in
        missing) [ ! -e "$ROOT/lifecycle-units/skillhold-agent.service" ] || fail "missing registration was recreated" ;;
        *) assert_file "$ROOT/lifecycle-units/skillhold-agent.service" ;;
    esac
    rm "$ROOT/lifecycle-data/state/update-journal.json"
    cp "$ROOT/owned-agent-unit" "$ROOT/lifecycle-units/skillhold-agent.service"
done
# All supported terminal checkpoints permit ordinary removal. Retained state
# also survives reinstalling into the same disposable roots.
for terminal in healthy failed rolled-back; do
    printf '{"state":"%s"}\n' "$terminal" > "$ROOT/lifecycle-data/state/update-journal.json"
    run_lifecycle uninstall --install-root "$ROOT/lifecycle-app" --config-root "$ROOT/lifecycle-config" \
        --data-root "$ROOT/lifecycle-data" --systemd-user-dir "$ROOT/lifecycle-units" >/dev/null
    [ ! -e "$ROOT/lifecycle-app" ] || fail "successful stop did not remove owned binaries"
    [ ! -e "$ROOT/lifecycle-units/skillhold-agent.service" ] || fail "successful stop did not remove owned unit"
    [ ! -e "$ROOT/lifecycle-units/skillhold-updater.service" ] || fail "successful stop did not remove owned updater unit"
    assert_file "$ROOT/lifecycle-data/state/update-journal.json"
    [ ! -e "$ROOT/lifecycle-config/update-config.json" ] || fail "successful uninstall retained update configuration"
    if [ "$terminal" != rolled-back ]; then
        run_lifecycle install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
            --origin "$ORIGIN_URL" --install-root "$ROOT/lifecycle-app" --config-root "$ROOT/lifecycle-config" \
            --data-root "$ROOT/lifecycle-data" --systemd-user-dir "$ROOT/lifecycle-units" --no-start >/dev/null
        printf '%s\n' '# Managed by Skillhold installer v1' \
            "ExecStart=\"$ROOT/lifecycle-app/updater/Skillhold.Updater\" --config-root \"$ROOT/lifecycle-config\"" \
            > "$ROOT/lifecycle-units/skillhold-updater.service"
        printf '%s\n' '{"fixture":true}' > "$ROOT/lifecycle-config/update-config.json"
    fi
done

# Repeat install preserves enrollment/settings/state and does not replace the
# active binary behind a running service.  The fake config is synthetic.
mkdir -p "$CLIENT_DATA/state"
printf '%s\n' durable-outbox-fixture > "$CLIENT_DATA/state/outbox-fixture"
printf '%s\n' '{"deviceId":"00000000-0000-0000-0000-000000000001","credential":"synthetic"}' > "$CLIENT_CONFIG/device.json"
run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --no-start >/dev/null 2>"$ROOT/reinstall.err"
assert_file "$CLIENT_DATA/state/outbox-fixture"
assert_file "$CLIENT_CONFIG/device.json"

# A changed owned release is never silently adopted.
printf '%s\n' tampered >> "$CLIENT_APP/current/bin/Skillhold.Agent"
if run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --no-start >/dev/null 2>"$ROOT/tampered.err"; then
    fail "tampered release was accepted"
fi
grep -F 'different contents' "$ROOT/tampered.err" >/dev/null || fail "tamper rejection missing"

UNIT_BEFORE=$(sha256sum "$ROOT/home/config/systemd/user/skillhold-agent.service")
if run_client repair --no-start >/dev/null 2>"$ROOT/tampered-repair.err"; then
    fail "repair registered a modified release"
fi
grep -F 'active release contents changed' "$ROOT/tampered-repair.err" >/dev/null || fail "repair fingerprint rejection missing"
[ "$(sha256sum "$ROOT/home/config/systemd/user/skillhold-agent.service")" = "$UNIT_BEFORE" ] ||
    fail "modified release repair rewrote registration"

# A different production version remains immutable, even with development
# key selection. The client updater owns production version switches.
python3 - "$ORIGIN/release.json" <<'PY'
import json
import pathlib
import sys
path = pathlib.Path(sys.argv[1])
data = json.loads(path.read_text())
data["version"] = "0.7.0"
data["trust"] = "production"
path.write_text(json.dumps(data, separators=(",", ":")))
PY
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/release.json" |
    openssl base64 -A > "$ORIGIN/release.sig"
if run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
    --origin "$ORIGIN_URL" --no-start >/dev/null 2>"$ROOT/active-version.err"; then
    fail "active release was silently switched to a new version"
fi
grep -F 'Choose Update on the dashboard' "$ROOT/active-version.err" >/dev/null || fail "active-version rejection missing"

# A unit name is not sufficient ownership evidence.  A marked unit that now
# points to another installation is retained during uninstall.
python3 - "$ROOT/home/config/systemd/user/skillhold-agent.service" <<'PY'
import pathlib
import sys
path = pathlib.Path(sys.argv[1])
text = path.read_text()
text = "\n".join(
    "/other/skillhold-agent run --config-root /other/config --data-root /other/data"
    if line.startswith("ExecStart=") else line
    for line in text.splitlines()
) + "\n"
path.write_text(text)
PY
mkdir -p "$CLIENT_APP/releases/9.9.9"
printf '%s\n' unowned-release-fixture > "$CLIENT_APP/releases/9.9.9/unknown.txt"

# Prepare one exact owned link, one modified copy and one intact owned copy.
# Uninstall removes the first and third while preserving the modified entry.
SOURCE=$ROOT/home/personal-source
TARGET_ROOT=$ROOT/home/personal-target
mkdir -p "$SOURCE" "$TARGET_ROOT" "$CLIENT_DATA/state/deployments"
printf '%s\n' preserved > "$SOURCE/SKILL.md"
ln -s "$SOURCE" "$TARGET_ROOT/owned-skill"
mkdir -p "$TARGET_ROOT/changed-copy/.skillhold"
printf '%s\n' original > "$TARGET_ROOT/changed-copy/SKILL.md"
printf '%s\n' '{"token":"copy-token","skillId":"00000000-0000-0000-0000-000000000002","targetId":"codex"}' > "$TARGET_ROOT/changed-copy/.skillhold/deployment.json"
COPY_FINGERPRINT=$(python3 - "$TARGET_ROOT/changed-copy" <<'PY'
import hashlib
import json
import pathlib
import sys
root = pathlib.Path(sys.argv[1])
path = root / "SKILL.md"
rows = [{
    "relativePath": "SKILL.md",
    "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
    "sizeBytes": path.stat().st_size,
    "isExecutable": bool(path.stat().st_mode & 0o111),
}]
print(hashlib.sha256(json.dumps(rows, ensure_ascii=True, separators=(",", ":")).encode()).hexdigest())
PY
)
printf '%s\n' changed > "$TARGET_ROOT/changed-copy/SKILL.md"
mkdir -p "$TARGET_ROOT/owned-copy/.skillhold"
printf '%s\n' owned > "$TARGET_ROOT/owned-copy/SKILL.md"
printf '%s\n' '{"token":"owned-copy-token","skillId":"00000000-0000-0000-0000-000000000003","targetId":"codex"}' > "$TARGET_ROOT/owned-copy/.skillhold/deployment.json"
OWNED_COPY_FINGERPRINT=$(python3 - "$TARGET_ROOT/owned-copy" <<'PY'
import hashlib
import json
import pathlib
import sys
root = pathlib.Path(sys.argv[1])
path = root / "SKILL.md"
rows = [{
    "relativePath": "SKILL.md",
    "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
    "sizeBytes": path.stat().st_size,
    "isExecutable": bool(path.stat().st_mode & 0o111),
}]
print(hashlib.sha256(json.dumps(rows, ensure_ascii=True, separators=(",", ":")).encode()).hexdigest())
PY
)
python3 - "$CLIENT_DATA/state/deployments/deployments.json" "$TARGET_ROOT" "$SOURCE" \
    "$COPY_FINGERPRINT" "$OWNED_COPY_FINGERPRINT" <<'PY'
import json
import pathlib
import sys

target = pathlib.Path(sys.argv[2])
source = pathlib.Path(sys.argv[3])
copy_fingerprint = sys.argv[4]
owned_copy_fingerprint = sys.argv[5]
json.dump([
    {
        "key": "codex:00000000-0000-0000-0000-000000000001",
        "token": "link-token", "targetId": "codex",
        "skillId": "00000000-0000-0000-0000-000000000001",
        "appliedRevision": "00000000-0000-0000-0000-000000000001",
        "operationId": "00000000-0000-0000-0000-000000000001",
        "scope": 0, "path": str(target / "owned-skill"),
        "sourceDirectory": str(source), "name": "owned-skill",
        "snapshotName": "owned-skill", "mode": 0,
        "manifestSha256": "0" * 64, "filesSha256": "0" * 64,
    },
    {
        "key": "codex:00000000-0000-0000-0000-000000000002",
        "token": "copy-token", "targetId": "codex",
        "skillId": "00000000-0000-0000-0000-000000000002",
        "appliedRevision": "00000000-0000-0000-0000-000000000002",
        "operationId": "00000000-0000-0000-0000-000000000002",
        "scope": 0, "path": str(target / "changed-copy"),
        "sourceDirectory": str(source), "name": "changed-copy",
        "snapshotName": "changed-copy", "mode": 1,
        "manifestSha256": "0" * 64, "filesSha256": copy_fingerprint,
    },
    {
        "key": "codex:00000000-0000-0000-0000-000000000003",
        "token": "owned-copy-token", "targetId": "codex",
        "skillId": "00000000-0000-0000-0000-000000000003",
        "appliedRevision": "00000000-0000-0000-0000-000000000003",
        "operationId": "00000000-0000-0000-0000-000000000003",
        "scope": 0, "path": str(target / "owned-copy"),
        "sourceDirectory": str(source), "name": "owned-copy",
        "snapshotName": "owned-copy", "mode": 1,
        "manifestSha256": "0" * 64, "filesSha256": owned_copy_fingerprint,
    },
], pathlib.Path(sys.argv[1]).open("w"))
PY

run_client uninstall --no-start >"$ROOT/uninstall.out" 2>"$ROOT/uninstall.err"
[ ! -e "$TARGET_ROOT/owned-skill" ] || fail "owned link survived uninstall"
[ ! -e "$TARGET_ROOT/owned-copy" ] || fail "intact owned copy survived uninstall"
assert_file "$SOURCE/SKILL.md"
assert_file "$TARGET_ROOT/changed-copy/SKILL.md"
assert_file "$CLIENT_DATA/state/outbox-fixture"
assert_file "$CLIENT_CONFIG/device.json"
grep -F 'preserved modified deployment copy' "$ROOT/uninstall.err" >/dev/null || fail "modified copy preservation was not reported"
assert_file "$CLIENT_APP/current/bin/Skillhold.Agent"
assert_file "$CLIENT_APP/releases/9.9.9/unknown.txt"
assert_file "$ROOT/home/config/systemd/user/skillhold-agent.service"
grep -F 'points to another client installation' "$ROOT/uninstall.err" >/dev/null || fail "foreign marked unit was not preserved"

# Server bootstrap uses a separate unit/config/data root and never prints the
# initial secret.  The private env file is mode 600.
printf '%s\n' synthetic-server-pfx > "$ROOT/server.pfx"
printf '%s\n' 01234567890123456789012345678901 > "$ROOT/bootstrap.secret"
run_server install --mode server --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --https-url https://server.invalid:8443 \
    --tls-pfx "$ROOT/server.pfx" --bootstrap-secret-file "$ROOT/bootstrap.secret" --no-start \
    >"$ROOT/server-install.out" 2>"$ROOT/server-install.err"
SERVER_CONFIG=$ROOT/home/config/skillhold-server
SERVER_DATA=$ROOT/home/data/skillhold-server
assert_file "$SERVER_CONFIG/server.env"
assert_file "$SERVER_CONFIG/skillhold-server.pfx"
assert_file "$ROOT/home/config/systemd/user/skillhold-server.service"
[ "$(stat -c '%a' "$SERVER_CONFIG/server.env")" = 600 ] || fail "server environment is not private"
if grep -F '01234567890123456789012345678901' "$ROOT/server-install.out" "$ROOT/server-install.err" >/dev/null; then
    fail "bootstrap secret was printed"
fi
assert_dir "$SERVER_DATA/data/backups"
grep -F 'Library__StoreRoot=' "$SERVER_CONFIG/server.env" >/dev/null || fail "revision store missing"
if grep -F 'Library__CanonicalRoot=' "$SERVER_CONFIG/server.env" >/dev/null; then
    fail "unexpected editable server library"
fi

# A rejected server version change must not rewrite its private TLS or
# bootstrap settings. The installer does not switch versions.
SERVER_ENV_BEFORE=$(sha256sum "$SERVER_CONFIG/server.env" | awk '{print $1}')
cp "$ORIGIN/release.json" "$ROOT/server-release.json.good"
cp "$ORIGIN/release.sig" "$ROOT/server-release.sig.good"
python3 - "$ORIGIN/release.json" <<'PY'
import json
import pathlib
import sys
path = pathlib.Path(sys.argv[1])
data = json.loads(path.read_text())
data["version"] = "0.8.0"
path.write_text(json.dumps(data, separators=(",", ":")))
PY
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/release.json" |
    openssl base64 -A > "$ORIGIN/release.sig"
if run_server install --mode server --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --https-url https://server.invalid:9444 \
    --tls-pfx "$ROOT/server.pfx" --bootstrap-secret-file "$ROOT/bootstrap.secret" --no-start \
    >/dev/null 2>"$ROOT/server-version.err"; then
    fail "server active release was silently switched to a new version"
fi
grep -F 'Back up the server' "$ROOT/server-version.err" >/dev/null || fail "server active-version rejection missing"
[ "$(sha256sum "$SERVER_CONFIG/server.env" | awk '{print $1}')" = "$SERVER_ENV_BEFORE" ] ||
    fail "server settings changed before active-version rejection"
cp "$ROOT/server-release.json.good" "$ORIGIN/release.json"
cp "$ROOT/server-release.sig.good" "$ORIGIN/release.sig"

# After account setup the operator removes the bootstrap secret.  A later
# server reinstall with changed HTTPS settings must preserve that absence.
python3 - "$SERVER_CONFIG/server.env" <<'PY'
import pathlib
import sys
path = pathlib.Path(sys.argv[1])
path.write_text("\n".join(line for line in path.read_text().splitlines()
                           if not line.startswith("Authority__BootstrapSecret=")) + "\n")
PY
run_server install --mode server --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --https-url https://server.invalid:9443 \
    --tls-pfx "$ROOT/server.pfx" --no-start >/dev/null 2>"$ROOT/server-reinstall.err"
if grep -F 'Authority__BootstrapSecret=' "$SERVER_CONFIG/server.env" >/dev/null; then
    fail "server reinstall restored a removed bootstrap secret"
fi

# Broken signatures are rejected before an archive can be used.
cp "$ORIGIN/release.sig" "$ROOT/release.sig.good"
printf '%s\n' invalid > "$ORIGIN/release.sig"
if run_server install --mode server --development --public-key "$ROOT/public-key.pem" \
    --ca-file "$ROOT/tls.crt" --origin "$ORIGIN_URL" --https-url https://server.invalid:8443 \
    --tls-pfx "$ROOT/server.pfx" --bootstrap-secret-file "$ROOT/bootstrap.secret" --no-start \
    >/dev/null 2>"$ROOT/bad-signature.err"; then
    fail "invalid release signature was accepted"
fi
grep -F 'release signature' "$ROOT/bad-signature.err" >/dev/null || fail "signature rejection missing"

SERVER_APP=$SERVER_DATA/app
run_server uninstall --mode server --no-start >"$ROOT/server-uninstall.out" 2>"$ROOT/server-uninstall.err"
[ ! -e "$SERVER_APP" ] || fail "verified server release survived uninstall"
assert_file "$SERVER_CONFIG/server.env"
assert_dir "$SERVER_DATA/data"

# Downloaded development HTTP bootstrap preserves enrollment and pending content.
HTTP_PORT=$(python3 - <<'HTTPPORT'
import socket
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    print(sock.getsockname()[1])
HTTPPORT
)
python3 -m http.server "$HTTP_PORT" --bind 127.0.0.1 --directory "$ORIGIN" >"$ROOT/plain-http.log" 2>&1 &
HTTP_SERVER_PID=$!
sleep 1
HTTP_ORIGIN=http://127.0.0.1:$HTTP_PORT/0.6.0

# The plain-HTTP target serves a valid signed release, so only the redirect can be refused.
for redirect in "to-http/$HTTP_PORT" endless; do
    if run_client install --development --public-key "$ROOT/public-key.pem" --ca-file "$ROOT/tls.crt" \
        --origin "$ORIGIN_URL/$redirect" --install-root "$ROOT/redirect-app" --config-root "$ROOT/redirect-config" \
        --data-root "$ROOT/redirect-data" --systemd-user-dir "$ROOT/redirect-units" --no-start \
        >"$ROOT/redirect.log" 2>&1; then
        fail "installer accepted an unsafe redirect: $redirect"
    fi
    grep -F 'could not download release.json' "$ROOT/redirect.log" >/dev/null || fail "redirect refusal missing: $redirect"
    ! grep -F synthetic-secret "$ROOT/redirect.log" >/dev/null || fail "installer printed a signed link"
    [ ! -e "$ROOT/redirect-app" ] || fail "refused redirect left an installation: $redirect"
done
! grep -F synthetic-secret "$ROOT/plain-http.log" >/dev/null || fail "installer followed a redirect to plain HTTP"
[ "$(grep -c 'GET /endless/' "$ROOT/http.log")" = 6 ] || fail "installer did not stop after five redirects"
cp "$INSTALLER" "$ORIGIN/install.sh"
curl --fail --silent "$HTTP_ORIGIN/../install.sh" -o "$ROOT/downloaded-install.sh"
HTTP_APP=$ROOT/http-app
HTTP_CONFIG=$ROOT/http-config
HTTP_DATA=$ROOT/http-data
run_http_install() {
    HOME="$ROOT/home" SKILLHOLD_NO_SYSTEMD=1 sh "$ROOT/downloaded-install.sh" install \
        --origin "$HTTP_ORIGIN" --public-key "$ROOT/public-key.pem" \
        --install-root "$HTTP_APP" --config-root "$HTTP_CONFIG" --data-root "$HTTP_DATA" \
        --systemd-user-dir "$ROOT/http-units" --no-start "$@"
}
if run_http_install --development >/dev/null 2>"$ROOT/http-default.err"; then
    fail "HTTP download was accepted without --allow-http"
fi
if run_http_install --allow-http >/dev/null 2>"$ROOT/http-production.err"; then
    fail "HTTP download was accepted without --development"
fi
run_http_install --development --allow-http >/dev/null
printf '%s\n' synthetic-enrollment >"$HTTP_CONFIG/device.json"
mkdir -p "$HTTP_DATA/state" "$HTTP_DATA/shared" "$HTTP_DATA/unmanaged"
printf '%s\n' synthetic-pending-edit >"$HTTP_DATA/state/pending-edit"
printf '%s\n' synthetic-skill >"$HTTP_DATA/shared/SKILL.md"
printf '%s\n' unmanaged-content >"$HTTP_DATA/unmanaged/notes"
run_http_install --development --allow-http >/dev/null
assert_file "$HTTP_CONFIG/device.json"
assert_file "$HTTP_DATA/state/pending-edit"
# Even the identical archive must refuse a live foreground companion lock.
( exec 9>>"$HTTP_DATA/state/background-service.lock"; flock 9; touch "$ROOT/refresh-lock-ready"; sleep 20 ) &
REFRESH_LOCK_PID=$!
while [ ! -f "$ROOT/refresh-lock-ready" ]; do sleep 0.1; done
if run_http_install --development --allow-http >/dev/null 2>"$ROOT/refresh-running.err"; then
    kill "$REFRESH_LOCK_PID" 2>/dev/null || true
    fail "identical-package reinstall changed a running companion"
fi
kill "$REFRESH_LOCK_PID" 2>/dev/null || true
wait "$REFRESH_LOCK_PID" 2>/dev/null || true
grep -F 'still running' "$ROOT/refresh-running.err" >/dev/null || fail "running refresh guard missing"
[ ! -f "$HTTP_APP/current/bin/rebuilt-marker" ] || fail "failed refresh changed the active release"
# Successive dirty rebuilds may keep the same display version but change bytes.
printf '%s\n' rebuilt-development-bytes >"$PINNED_PACKAGE/bin/rebuilt-marker"
tar -C "$PINNED_PACKAGE" -czf "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" bin
python3 - "$ORIGIN/0.6.0/release.json" "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" <<'HTTPREFRESH'
import hashlib, json, pathlib, sys
path, archive = map(pathlib.Path, sys.argv[1:])
value = json.loads(path.read_text())
value['artifacts'][0]['sha256'] = hashlib.sha256(archive.read_bytes()).hexdigest()
value['artifacts'][0]['sizeBytes'] = archive.stat().st_size
path.write_text(json.dumps(value, separators=(',', ':')))
HTTPREFRESH
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/0.6.0/release.json" |
    openssl base64 -A > "$ORIGIN/0.6.0/release.sig"
# A publication failure restores the old verified tree and selected release.
mkdir -p "$ROOT/failing-mv"
cat >"$ROOT/failing-mv/mv" <<'FAILINGMV'
#!/bin/sh
case $1 in */release-stage) exit 1 ;; esac
exec /usr/bin/mv "$@"
FAILINGMV
chmod 755 "$ROOT/failing-mv/mv"
if PATH="$ROOT/failing-mv:$PATH" run_http_install --development --allow-http >/dev/null 2>"$ROOT/refresh-publication.err"; then
    fail "injected publication failure was ignored"
fi
[ ! -f "$HTTP_APP/current/bin/rebuilt-marker" ] || fail "publication rollback did not restore prior release"
assert_file "$HTTP_CONFIG/device.json"
assert_file "$HTTP_DATA/state/pending-edit"
run_http_install --development --allow-http >/dev/null
assert_file "$HTTP_APP/current/bin/rebuilt-marker"
assert_file "$HTTP_CONFIG/device.json"
assert_file "$HTTP_DATA/state/pending-edit"
# A later commit can change the development display version, preserving roots.
python3 - "$ORIGIN/0.6.0/release.json" <<'HTTPVERSION'
import json, pathlib, sys
path = pathlib.Path(sys.argv[1]); value = json.loads(path.read_text())
value['version'] = '0.7.0-dev.synthetic'
path.write_text(json.dumps(value, separators=(',', ':')))
HTTPVERSION
openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/0.6.0/release.json" |
    openssl base64 -A > "$ORIGIN/0.6.0/release.sig"
run_http_install --development --allow-http >/dev/null
[ "$(basename "$(readlink "$HTTP_APP/current")")" = '0.7.0-dev.synthetic' ] || fail "development version did not switch"
assert_file "$HTTP_CONFIG/device.json"
assert_file "$HTTP_DATA/state/pending-edit"
HOME="$ROOT/home" SKILLHOLD_NO_SYSTEMD=1 sh "$ROOT/downloaded-install.sh" uninstall \
    --install-root "$HTTP_APP" --config-root "$HTTP_CONFIG" --data-root "$HTTP_DATA" \
    --systemd-user-dir "$ROOT/http-units" --no-start >/dev/null
assert_file "$HTTP_CONFIG/device.json"
assert_file "$HTTP_DATA/state/pending-edit"
assert_file "$HTTP_DATA/shared/SKILL.md"
assert_file "$HTTP_DATA/unmanaged/notes"
[ ! -e "$HTTP_APP" ] || fail "HTTP app was retained after verified uninstall"

# Late registration failure restores updater bytes, trust and matching version.
mkdir -p "$PINNED_PACKAGE/bin/updater"
printf '%s\n' '#!/bin/sh' 'printf "%s\n" old-updater-fixture' >"$PINNED_PACKAGE/bin/updater/Skillhold.Updater"
chmod 755 "$PINNED_PACKAGE/bin/updater/Skillhold.Updater"
refresh_http_manifest() {
    tar -C "$PINNED_PACKAGE" -czf "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" bin
    python3 - "$ORIGIN/0.6.0/release.json" "$ORIGIN/0.6.0/Skillhold.Agent-pinned.tar.gz" "$1" <<'LATEVERSION'
import hashlib, json, pathlib, sys
path, archive = map(pathlib.Path, sys.argv[1:3]); value = json.loads(path.read_text())
value['version'] = sys.argv[3]
value['artifacts'][0]['sha256'] = hashlib.sha256(archive.read_bytes()).hexdigest()
value['artifacts'][0]['sizeBytes'] = archive.stat().st_size
path.write_text(json.dumps(value, separators=(',', ':')))
LATEVERSION
    openssl dgst -sha256 -sign "$ROOT/signing-key.pem" \
        -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$ORIGIN/0.6.0/release.json" |
        openssl base64 -A > "$ORIGIN/0.6.0/release.sig"
}
refresh_http_manifest 0.7.0-dev.synthetic
run_late_refresh() {
    run_lifecycle install --development --allow-http --public-key "$ROOT/public-key.pem" \
        --origin "$HTTP_ORIGIN" --install-root "$ROOT/late-app" --config-root "$ROOT/late-config" \
        --data-root "$ROOT/late-data" --systemd-user-dir "$ROOT/late-units" --no-start
}
run_late_refresh >/dev/null
printf '%s\n' previous-pinned-key-fixture >"$ROOT/late-config/release-public-key.pem"
printf '%s\n' enrollment-fixture >"$ROOT/late-config/device.json"
mkdir -p "$ROOT/late-data/state"
printf '%s\n' pending-edit-fixture >"$ROOT/late-data/state/pending-edit"
cp -pR "$ROOT/late-app/updater" "$ROOT/expected-updater"
cp -p "$ROOT/late-config/update-config.json" "$ROOT/expected-update-config"
cp -p "$ROOT/late-config/release-public-key.pem" "$ROOT/expected-release-key"
cp -p "$ROOT/late-units/skillhold-agent.service" "$ROOT/expected-agent-unit"
cp -p "$ROOT/late-units/skillhold-updater.service" "$ROOT/expected-updater-unit"
LATE_CURRENT=$(readlink "$ROOT/late-app/current")
# Both identical archives and rebuilt packages publish mutable helper/config
# state through the same guarded transaction and restore it after late failure.
for refresh_case in identical rebuilt; do
    if [ "$refresh_case" = rebuilt ]; then
        printf '%s\n' '#!/bin/sh' 'printf "%s\n" new-updater-fixture' >"$PINNED_PACKAGE/bin/updater/Skillhold.Updater"
        printf '%s\n' new-helper-sidecar >"$PINNED_PACKAGE/bin/updater/new-sidecar"
        refresh_http_manifest 0.7.0-dev.changed
    fi
    if SYSTEMCTL_RELOAD_EXIT=1 run_late_refresh >/dev/null 2>"$ROOT/late-failure.err"; then
        fail "late registration failure was ignored"
    fi
    grep -F 'daemon-reload failed' "$ROOT/late-failure.err" >/dev/null || fail "late failure did not reach registration"
    [ "$(readlink "$ROOT/late-app/current")" = "$LATE_CURRENT" ] || fail "late rollback selected the wrong client release"
    diff -r "$ROOT/expected-updater" "$ROOT/late-app/updater" || fail "late rollback left new helper bytes"
    cmp "$ROOT/expected-update-config" "$ROOT/late-config/update-config.json" || fail "late rollback left a mismatched updater version"
    cmp "$ROOT/expected-release-key" "$ROOT/late-config/release-public-key.pem" || fail "late rollback changed pinned updater trust"
    cmp "$ROOT/expected-agent-unit" "$ROOT/late-units/skillhold-agent.service" || fail "late rollback changed client registration"
    cmp "$ROOT/expected-updater-unit" "$ROOT/late-units/skillhold-updater.service" || fail "late rollback changed updater registration"
    assert_file "$ROOT/late-config/device.json"
    assert_file "$ROOT/late-data/state/pending-edit"
done
# A completed updater switch during stopping must not enter a refresh transaction
# against a release that was not verified as the active development release.
if SYSTEMCTL_REFRESH_APP="$ROOT/late-app" run_late_refresh >/dev/null 2>"$ROOT/current-race.err"; then
    fail "refresh ignored an active-release switch during stopping"
fi
grep -F 'active release changed' "$ROOT/current-race.err" >/dev/null || fail "active-release race guard missing"
diff -r "$ROOT/expected-updater" "$ROOT/late-app/updater" || fail "active-release race changed the stable helper"
cmp "$ROOT/expected-update-config" "$ROOT/late-config/update-config.json" || fail "active-release race changed updater configuration"
rm "$ROOT/late-app/current"
ln -s "$LATE_CURRENT" "$ROOT/late-app/current"
# A late failure must also restore absence, rather than leave a new helper/key.
rm -rf "$ROOT/late-app/updater" "$ROOT/late-config/update-config.json" \
    "$ROOT/late-config/release-public-key.pem" "$ROOT/late-units/skillhold-updater.service"
if SYSTEMCTL_RELOAD_EXIT=1 run_late_refresh >/dev/null 2>"$ROOT/late-absence.err"; then
    fail "late registration failure with absent updater state was ignored"
fi
for absent in "$ROOT/late-app/updater" "$ROOT/late-config/update-config.json" \
    "$ROOT/late-config/release-public-key.pem" "$ROOT/late-units/skillhold-updater.service"; do
    [ ! -e "$absent" ] || fail "late rollback did not restore absent updater state: $absent"
done
assert_file "$ROOT/late-config/device.json"
assert_file "$ROOT/late-data/state/pending-edit"

printf '%s\n' 'install tests passed (systemd user manager intentionally unverified)'
