#!/bin/sh
# Skillhold hosted Linux bootstrap and lifecycle helper.
#
# This file is deliberately POSIX shell.  A release build replaces
# the release-public-key marker with the production public key.  An
# unconfigured copy fails closed instead of downloading a key from the origin.
set -eu

umask 077

EMBEDDED_RELEASE_PUBLIC_KEY='__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__'
UNCONFIGURED_KEY_MARKER='__SKILLHOLD_RELEASE_'"PUBLIC_KEY_PEM__"
GITHUB_ORIGIN='https://github.com/Wiktor102/skillhold/releases/download'
DEFAULT_RELEASE_ORIGIN='__SKILLHOLD_RELEASE_ORIGIN__'
PACKAGED_VERSION=''
SCRIPT_PATH=$0
SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$SCRIPT_PATH")" 2>/dev/null && pwd -P || pwd -P)

COMMAND=install
MODE=client
ORIGIN=${SKILLHOLD_RELEASE_ORIGIN:-$DEFAULT_RELEASE_ORIGIN}
PUBLIC_KEY_FILE=${SKILLHOLD_RELEASE_PUBLIC_KEY_FILE:-}
PUBLIC_KEY_EXPLICIT=0
CA_FILE=${SKILLHOLD_RELEASE_CA_FILE:-}
DEVELOPMENT=0
DEVELOPMENT_REFRESH=0
REFRESH_BACKUP=
REFRESH_RELEASE=
REFRESH_CURRENT=
REFRESH_OLD_TARGET=
REFRESH_LOCKED=0
REFRESH_SNAPSHOT_READY=0
RELEASE_VERSION=
INSTALL_ROOT_OVERRIDE=${SKILLHOLD_INSTALL_ROOT:-}
CONFIG_ROOT_OVERRIDE=${SKILLHOLD_CONFIG_ROOT:-}
DATA_ROOT_OVERRIDE=${SKILLHOLD_DATA_ROOT:-}
SYSTEMD_USER_DIR=${SKILLHOLD_SYSTEMD_USER_DIR:-}
NO_SYSTEMD=${SKILLHOLD_NO_SYSTEMD:-0}
NO_SYSTEMD_REQUESTED=$NO_SYSTEMD
ALLOW_ROOT=0
SYSTEMD_SCOPE=user
UNIT_DIR_EXPLICIT=0
ACCOUNT_HOME=${HOME:-}
INSTALLATION_PATH=$PATH
NO_START=0
ENABLE_LINGER=0
PAIR_AFTER_INSTALL=0
SERVER_URL=
DEVICE_NAME=
ALLOW_HTTP=0
HTTPS_URL=
TLS_PFX=
TLS_PASSWORD_FILE=
BOOTSTRAP_SECRET_FILE=
BOOTSTRAP_SECRET_STDIN=0
SERVER_CONFIG_ROOT_OVERRIDE=${SKILLHOLD_SERVER_CONFIG_ROOT:-}
SERVER_DATA_ROOT_OVERRIDE=${SKILLHOLD_SERVER_DATA_ROOT:-}

usage() {
    cat <<'EOF'
Skillhold Linux installer and lifecycle helper

Usage:
  install.sh [install] [options]
  install.sh status|diagnostics|repair|start|stop|restart|uninstall [options]
  install.sh pair --server https://server.example [options]

Client install options:
  --origin URL                 Trusted HTTPS release origin
  --public-key FILE            Pinned PEM public key (required for development)
  --ca-file FILE               Additional CA bundle for a trusted HTTPS origin
  --development                Accept a development manifest with --public-key
  --release-version VERSION    Pin the signed version (GitHub tags use vVERSION)
  --install-root DIR           Versioned application root
  --config-root DIR            Agent configuration root
  --data-root DIR              Agent data root (sync state and outbox)
  --systemd-user-dir DIR       User unit directory
  --systemd-system-dir DIR     System unit directory (root companion only)
  --allow-root                Explicitly authorize a root-owned companion
  --pair --server URL           Pair after installing (pending secret is never in a URL)
  --name NAME                  Device name used by pair
  --allow-http                 Permit local HTTP with --development for downloads and pairing
  --no-start                   Write the unit without enabling or starting it
  --enable-linger               Explicitly request loginctl enable-linger for this user

Server bootstrap options (with --mode server):
  --https-url URL              Native HTTPS URL, for example https://host:8443
  --tls-pfx FILE               PKCS#12 certificate used by Kestrel
  --tls-password-file FILE     File containing the PKCS#12 password
  --bootstrap-secret-file FILE Owner-only file containing the initial secret
  --bootstrap-secret-stdin     Read the initial secret without echoing it
  --server-config-root DIR     Server environment/configuration root
  --server-data-root DIR       Server database and revision store

The installer never invokes sudo.  Linger may require an administrator-approved
loginctl command on the host.  Uninstall removes only the installer release,
unit and verifiably owned links; config, state, outbox, shared skills and
unverified copies are retained.
EOF
}

die() {
    printf '%s\n' "skillhold-install: $*" >&2
    exit 1
}

warn() {
    printf '%s\n' "skillhold-install: warning: $*" >&2
}

info() {
    printf '%s\n' "skillhold-install: $*"
}

is_number() {
    case ${1:-} in
        ''|*[!0-9]*) return 1 ;;
        *) return 0 ;;
    esac
}

reject_newline() {
    # POSIX shell patterns cannot portably spell a literal newline.  Reject
    # every non-printable byte instead; this also keeps tabs out of unit files.
    case ${1:-} in
        *[![:print:]]*) die "a path or URL contains a non-printable character" ;;
    esac
}

absolute_path() {
    reject_newline "$1"
    python3 - "$1" <<'PYABSOLUTE'
import os, sys
print(os.path.abspath(sys.argv[1]))
PYABSOLUTE
}

path_exists() {
    [ -e "$1" ] || [ -L "$1" ]
}

read_single_line_value() {
    secret_path=$1
    [ -f "$secret_path" ] || die "secret file does not exist: $secret_path"
    python3 - "$secret_path" <<'PY'
import pathlib
import sys

data = pathlib.Path(sys.argv[1]).read_bytes()
if data.endswith(b"\n"):
    data = data[:-1]
if data.endswith(b"\r"):
    data = data[:-1]
if b"\n" in data or b"\r" in data or b"\x00" in data:
    raise SystemExit("value file must contain exactly one line")
sys.stdout.buffer.write(data)
PY
}

read_single_line_secret() {
    secret_value=$(read_single_line_value "$1") || return 1
    validate_secret "$secret_value"
    printf '%s' "$secret_value"
}

validate_secret() {
    secret_value=$1
    secret_bytes=$(printf '%s' "$secret_value" | wc -c | tr -d ' ')
    is_number "$secret_bytes" || die "bootstrap secret length could not be measured"
    [ "$secret_bytes" -ge 32 ] || die "bootstrap secret must contain at least 32 bytes"
    case $secret_value in
        *'\n'*|*'\r'*) die "bootstrap secret must be one line" ;;
    esac
}

systemd_quote() {
    # Paths are rejected for newlines before they reach this function.
    value=$1
    value=$(printf '%s' "$value" | sed 's/%/%%/g; s/\\/\\\\/g; s/"/\\"/g')
    printf '"%s"' "$value"
}

env_quote() {
    value=$1
    value=$(printf '%s' "$value" | sed 's/\\/\\\\/g; s/"/\\"/g')
    printf '"%s"' "$value"
}

read_server_env_value() {
    env_path=$1
    env_key=$2
    python3 - "$env_path" "$env_key" <<'PY'
import pathlib
import shlex
import sys

path = pathlib.Path(sys.argv[1])
key = sys.argv[2]
for line in path.read_text(encoding="utf-8").splitlines():
    if line.startswith(key + "="):
        value = line.split("=", 1)[1]
        parsed = shlex.split(value)
        if parsed:
            print(parsed[0], end="")
        break
PY
}

parse_args() {
    if [ "$#" -gt 0 ]; then
        case $1 in
            install|status|diagnostics|repair|start|stop|restart|uninstall|pair)
                COMMAND=$1
                shift
                ;;
        esac
    fi
    while [ "$#" -gt 0 ]; do
        option=$1
        shift
        case $option in
            -h|--help)
                usage
                exit 0
                ;;
            --mode)
                [ "$#" -gt 0 ] || die "--mode requires client or server"
                MODE=$1
                shift
                case $MODE in client|server) ;; *) die "--mode must be client or server" ;; esac
                ;;
            --origin)
                [ "$#" -gt 0 ] || die "--origin requires a URL"
                ORIGIN=$1
                shift
                ;;
            --public-key)
                [ "$#" -gt 0 ] || die "--public-key requires a PEM file"
                PUBLIC_KEY_FILE=$1
                PUBLIC_KEY_EXPLICIT=1
                shift
                ;;
            --ca-file)
                [ "$#" -gt 0 ] || die "--ca-file requires a file"
                CA_FILE=$1
                shift
                ;;
            --development)
                DEVELOPMENT=1
                ;;
            --release-version|--version)
                [ "$#" -gt 0 ] || die "$option requires a version"
                RELEASE_VERSION=$1
                shift
                ;;
            --install-root)
                [ "$#" -gt 0 ] || die "--install-root requires a path"
                INSTALL_ROOT_OVERRIDE=$1
                shift
                ;;
            --config-root)
                [ "$#" -gt 0 ] || die "--config-root requires a path"
                CONFIG_ROOT_OVERRIDE=$1
                shift
                ;;
            --data-root)
                [ "$#" -gt 0 ] || die "--data-root requires a path"
                DATA_ROOT_OVERRIDE=$1
                shift
                ;;
            --systemd-user-dir)
                [ "$#" -gt 0 ] || die "--systemd-user-dir requires a path"
                UNIT_DIR_EXPLICIT=1
                SYSTEMD_USER_DIR=$1
                shift
                ;;
            --allow-root) ALLOW_ROOT=1 ;;
            --systemd-system-dir)
                [ "$#" -gt 0 ] || die "--systemd-system-dir requires a path"
                UNIT_DIR_EXPLICIT=1
                SYSTEMD_USER_DIR=$1
                SYSTEMD_SCOPE=system
                shift
                ;;
            --no-systemd)
                NO_SYSTEMD_REQUESTED=1
                NO_SYSTEMD=1
                ;;
            --no-start)
                NO_START=1
                ;;
            --enable-linger)
                ENABLE_LINGER=1
                ;;
            --pair)
                PAIR_AFTER_INSTALL=1
                ;;
            --server)
                [ "$#" -gt 0 ] || die "--server requires a URL"
                SERVER_URL=$1
                shift
                ;;
            --name)
                [ "$#" -gt 0 ] || die "--name requires a value"
                DEVICE_NAME=$1
                shift
                ;;
            --allow-http)
                ALLOW_HTTP=1
                ;;
            --https-url|--server-url)
                [ "$#" -gt 0 ] || die "$option requires an HTTPS URL"
                HTTPS_URL=$1
                shift
                ;;
            --tls-pfx)
                [ "$#" -gt 0 ] || die "--tls-pfx requires a file"
                TLS_PFX=$1
                shift
                ;;
            --tls-password-file)
                [ "$#" -gt 0 ] || die "--tls-password-file requires a file"
                TLS_PASSWORD_FILE=$1
                shift
                ;;
            --bootstrap-secret-file)
                [ "$#" -gt 0 ] || die "--bootstrap-secret-file requires a file"
                BOOTSTRAP_SECRET_FILE=$1
                shift
                ;;
            --bootstrap-secret-stdin)
                BOOTSTRAP_SECRET_STDIN=1
                ;;
            --server-config-root)
                [ "$#" -gt 0 ] || die "--server-config-root requires a path"
                SERVER_CONFIG_ROOT_OVERRIDE=$1
                shift
                ;;
            --server-data-root)
                [ "$#" -gt 0 ] || die "--server-data-root requires a path"
                SERVER_DATA_ROOT_OVERRIDE=$1
                shift
                ;;
            --)
                [ "$#" -eq 0 ] || die "unexpected arguments after --"
                ;;
            *)
                die "unknown option: $option"
                ;;
        esac
    done
}

parse_args "$@"
[ "$ALLOW_HTTP" -eq 0 ] || [ "$DEVELOPMENT" -eq 1 ] || die "--allow-http requires --development"

[ -n "${HOME:-}" ] || die "HOME is required for a user installation"
ACCOUNT_HOME=$(absolute_path "$HOME")
HOME=$ACCOUNT_HOME
export HOME
case $NO_SYSTEMD in 0|1) ;; *) die "SKILLHOLD_NO_SYSTEMD must be 0 or 1" ;; esac
if [ "$(id -u)" = 0 ] && [ "$ENABLE_LINGER" -eq 1 ]; then
    die "refusing to configure lingering for root; run the installer as the enrolled user"
fi

ACCOUNT_HOME=$(absolute_path "$ACCOUNT_HOME")
XDG_CONFIG_HOME_VALUE=${XDG_CONFIG_HOME:-$HOME/.config}
XDG_DATA_HOME_VALUE=${XDG_DATA_HOME:-$HOME/.local/share}
CONFIG_ROOT=$(absolute_path "${CONFIG_ROOT_OVERRIDE:-$XDG_CONFIG_HOME_VALUE/skillhold}")
DATA_ROOT=$(absolute_path "${DATA_ROOT_OVERRIDE:-$XDG_DATA_HOME_VALUE/skillhold}")
INSTALL_ROOT=$(absolute_path "${INSTALL_ROOT_OVERRIDE:-$DATA_ROOT/app}")
if [ "$(id -u)" = 0 ] && [ "$ALLOW_ROOT" -eq 1 ] && [ "$MODE" = client ] && [ "$NO_SYSTEMD" -eq 0 ]; then
    SYSTEMD_SCOPE=system
    SYSTEMD_USER_DIR=${SYSTEMD_USER_DIR:-${SKILLHOLD_SYSTEMD_SYSTEM_DIR:-/etc/systemd/system}}
fi
[ "$NO_SYSTEMD" -eq 0 ] || SYSTEMD_SCOPE=none
SYSTEMD_USER_DIR=$(absolute_path "${SYSTEMD_USER_DIR:-$XDG_CONFIG_HOME_VALUE/systemd/user}")

if [ "$MODE" = server ]; then
    SERVER_CONFIG_ROOT=$(absolute_path "${SERVER_CONFIG_ROOT_OVERRIDE:-$XDG_CONFIG_HOME_VALUE/skillhold-server}")
    SERVER_DATA_ROOT=$(absolute_path "${SERVER_DATA_ROOT_OVERRIDE:-$XDG_DATA_HOME_VALUE/skillhold-server}")
    SERVER_INSTALL_ROOT=$(absolute_path "${INSTALL_ROOT_OVERRIDE:-$SERVER_DATA_ROOT/app}")
else
    SERVER_CONFIG_ROOT=
    SERVER_DATA_ROOT=
    SERVER_INSTALL_ROOT=
fi

UNIT_NAME=skillhold-agent.service
COMPONENT=client
if [ "$MODE" = server ]; then
    UNIT_NAME=skillhold-server.service
    COMPONENT=server
fi
UNIT_PATH=$SYSTEMD_USER_DIR/$UNIT_NAME

# Context is data, never executable shell. Retained helpers locate their own root;
# external bootstraps use the requested/default application root.
CONTEXT_ROOT=$INSTALL_ROOT
if [ "$MODE" = client ] && [ "$(basename "$SCRIPT_PATH")" = skillhold-install ] && [ -z "$INSTALL_ROOT_OVERRIDE" ]; then
    CONTEXT_ROOT=$(dirname "$SCRIPT_DIR")
fi
CONTEXT_ENVIRONMENT_NAMES='PATH XDG_CONFIG_HOME XDG_DATA_HOME CODEX_HOME CLAUDE_CONFIG_DIR OPENCODE_CONFIG_DIR OPENCODE_CONFIG XDG_STATE_HOME'
CONTEXT_PATH=$CONTEXT_ROOT/install-context.json
if [ "$MODE" = client ] && { [ -e "$CONTEXT_PATH" ] || [ -L "$CONTEXT_PATH" ]; }; then
    context_values=$(python3 - "$CONTEXT_PATH" "$(id -u)" "$INSTALL_ROOT_OVERRIDE" "$CONFIG_ROOT_OVERRIDE" "$DATA_ROOT_OVERRIDE" "$SYSTEMD_USER_DIR" "$SYSTEMD_SCOPE" "$UNIT_DIR_EXPLICIT" "$NO_SYSTEMD_REQUESTED" "$COMMAND" "$CONTEXT_ENVIRONMENT_NAMES" <<'PYCONTEXT'
import json, os, pathlib, sys
context_path, account_uid, install_override, config_override, data_override, unit_directory, requested_scope, unit_directory_explicit, no_systemd_requested, command, environment_names = sys.argv[1:]
environment_names = environment_names.split()
path = pathlib.Path(context_path)
for ancestor in (path, *path.parents):
    if ancestor.is_symlink(): raise SystemExit("installation context has a symbolic-link ancestor")
if not path.is_file() or path.stat().st_uid != os.getuid() or path.stat().st_mode & 0o077:
    raise SystemExit("installation context ownership or permissions are unsafe")
v = json.loads(path.read_text())
if v['accountUid'] != account_uid or v['installRoot'] != str(path.parent):
    raise SystemExit("installation context belongs to another account or root")
for key, supplied in zip(('installRoot','configRoot','dataRoot'), (install_override, config_override, data_override)):
    if supplied and os.path.abspath(supplied) != v[key]: raise SystemExit("conflicting installation context: " + key)
if no_systemd_requested == '1' and v['scope'] != 'none':
    import subprocess
    if command != 'install' or v.get('registrationComplete', True) is not False:
        raise SystemExit('conflicting installation lifecycle: no-systemd')
    if (pathlib.Path(v['configRoot']) / 'device.json').exists():
        raise SystemExit('cannot bypass an enrolled installation')
    # An incomplete local context does not prove the manager never registered a
    # service. Missing/inaccessible manager replies cannot prove inactivity or
    # disabled startup, so fallback requires affirmative lifecycle evidence.
    for unit in ('skillhold-agent.service','skillhold-updater.service'):
        for operation, accepted in (('is-active', ('inactive','unknown')), ('is-enabled', ('disabled','not-found'))):
            result = subprocess.run(['systemctl', '--' + v['scope'], operation, unit], capture_output=True, text=True)
            if result.returncode == 0 or result.stdout.strip() not in accepted:
                raise SystemExit('foreground fallback requires manager access and verified inactive, disabled companions')
    # Foreground unit output must never reuse a shared manager directory. Keep
    # the inactive registration untouched and use the installation's private root.
    v['unitDirectory'] = str(path.parent / 'foreground-units')
    v['scope'] = 'none'
if requested_scope == 'system' and v['scope'] != 'system': raise SystemExit('conflicting installation lifecycle: system')
if unit_directory_explicit == '1' and os.path.abspath(unit_directory) != v['unitDirectory']:
    raise SystemExit('conflicting installation context: unitDirectory')
for key in ('installRoot','configRoot','dataRoot','accountHome','unitDirectory','scope'):
    value = v[key]
    if not isinstance(value,str) or not value or any(ord(c)<32 or ord(c)==127 for c in value): raise SystemExit("invalid installation context")
    if key != 'scope' and (not os.path.isabs(value) or os.path.normpath(value) != value): raise SystemExit('invalid absolute installation path')
    print(key + '=' + value)
if v['scope'] not in ('none','user','system'): raise SystemExit("invalid lifecycle scope")
v.setdefault('allowRoot', v['scope'] == 'system')
if type(v['allowRoot']) is not bool: raise SystemExit('invalid root authorization')
if v['scope'] == 'system' and (v['accountUid'] != '0' or not v['allowRoot']): raise SystemExit('invalid root lifecycle')
print('allowRoot=' + ('1' if v['allowRoot'] else '0'))
if not isinstance(v['environment'],dict): raise SystemExit('invalid installation environment')
for key, value in v['environment'].items():
    if key not in environment_names or not isinstance(value,str) or any(ord(c)<32 or ord(c)==127 for c in value):
        raise SystemExit("invalid installation environment")
    if value: print('environment.' + key + '=' + value)
if not v['environment'].get('PATH'): raise SystemExit('installation environment requires PATH')
PYCONTEXT
    ) || die "cannot load the intended installation context"
    for environment_name in $CONTEXT_ENVIRONMENT_NAMES; do
        [ "$environment_name" = PATH ] || unset "$environment_name"
    done
    while IFS= read -r context_field; do
        case $context_field in
            installRoot=*) INSTALL_ROOT=${context_field#*=} ;;
            configRoot=*) CONFIG_ROOT=${context_field#*=} ;;
            dataRoot=*) DATA_ROOT=${context_field#*=} ;;
            accountHome=*) ACCOUNT_HOME=${context_field#*=} ;;
            unitDirectory=*) SYSTEMD_USER_DIR=${context_field#*=} ;;
            scope=*) SYSTEMD_SCOPE=${context_field#*=} ;;
            allowRoot=*) ALLOW_ROOT=${context_field#*=} ;;
            environment.PATH=*) INSTALLATION_PATH=${context_field#*=} ;;
            environment.*) export "${context_field#environment.}" ;;
            *) die "unexpected installation context field" ;;
        esac
    done <<EOFCONTEXT
$context_values
EOFCONTEXT
    HOME=$ACCOUNT_HOME
    export HOME
    if [ "$SYSTEMD_SCOPE" = none ]; then NO_SYSTEMD=1; else NO_SYSTEMD=0; fi
    [ "$SYSTEMD_SCOPE" != system ] || ALLOW_ROOT=1
    UNIT_PATH=$SYSTEMD_USER_DIR/$UNIT_NAME
fi
if [ "$(id -u)" = 0 ] && [ "$COMMAND" = install ]; then
    if [ "$MODE" = client ] && [ "$ALLOW_ROOT" -eq 1 ]; then :
    elif [ "$DEVELOPMENT" -eq 1 ] && [ "$NO_SYSTEMD" -eq 1 ]; then :
    else die "refusing an ordinary installation as root; a root companion requires --allow-root (or --development --no-systemd disposable fixtures)"
    fi
fi
if [ "$(id -u)" = 0 ] && [ "$ALLOW_ROOT" -eq 0 ] && [ "$NO_SYSTEMD" -eq 0 ]; then
    die "root lifecycle operations require an explicitly authorized root companion installation"
fi
[ "$SYSTEMD_SCOPE" != system ] || { [ "$MODE" = client ] && [ "$(id -u)" = 0 ]; } || die "system lifecycle requires a root companion"

if [ "$(id -u)" = 0 ] && [ "$ALLOW_ROOT" -eq 1 ]; then
    python3 - "$ACCOUNT_HOME" "$INSTALL_ROOT" "$CONFIG_ROOT" "$DATA_ROOT" "$SYSTEMD_USER_DIR" "$SYSTEMD_SCOPE" <<'PYHOME'
import os, pathlib, sys
home_path, install_root, config_root, data_root, unit_directory, scope = sys.argv[1:]
home = pathlib.Path(home_path)
if not home.is_absolute() or not home.is_dir(): raise SystemExit('root companion HOME must be an existing absolute directory')
paths = [home_path, install_root, config_root, data_root]
if scope == 'system': paths.append(unit_directory)
for value in paths:
    p = pathlib.Path(value)
    if not p.is_absolute(): raise SystemExit('root companion paths must be absolute')
    for ancestor in (p, *p.parents):
        if ancestor.is_symlink(): raise SystemExit('root companion path has a symbolic-link ancestor')
        if not ancestor.exists(): continue
        st = ancestor.stat()
        if not ancestor.is_dir() or st.st_uid != os.getuid() or (st.st_mode & 0o022 and not (ancestor != p and st.st_mode & 0o1000)):
            raise SystemExit('root companion paths must be owned and protected by the installing account')
PYHOME
fi

systemctl_scope() {
    case $SYSTEMD_SCOPE in
        user) systemctl --user "$@" ;;
        system)
            case ${1:-} in
                start|stop|restart|enable|disable)
                    for requested_unit in "$@"; do
                        case $requested_unit in
                            skillhold-agent.service|skillhold-updater.service)
                                [ -f "$SYSTEMD_USER_DIR/$requested_unit" ] || die "system lifecycle unit is missing" ;;
                        esac
                    done
                    # Preflight both companions before any lifecycle mutation.
                    for lifecycle_argument in skillhold-agent.service skillhold-updater.service; do
                        lifecycle_unit=$SYSTEMD_USER_DIR/$lifecycle_argument
                        [ -e "$lifecycle_unit" ] || continue
                        if [ "$lifecycle_argument" = skillhold-agent.service ]; then lifecycle_exec=$(client_unit_exec_line); else lifecycle_exec=$(updater_unit_exec_line); fi
                        effective_settings=$(systemctl --system show --all --property=FragmentPath,DropInPaths,User,ExecStart,Environment,EnvironmentFiles,PassEnvironment,UnsetEnvironment "$lifecycle_argument") || die "could not verify effective system unit"
                        python3 - "$lifecycle_unit" "$lifecycle_exec" "$(unit_account_environment)" "$effective_settings" <<'PYUNIT'
import os, pathlib, shlex, sys
unit, expected_exec, expected_environment, effective = sys.argv[1:]
path = pathlib.Path(unit)
if path.is_symlink() or path.stat().st_uid != 0 or path.stat().st_mode & 0o022:
    raise SystemExit('unsafe system unit ownership')
lines = path.read_text().splitlines()
if not lines or lines[0] != '# Managed by Skillhold installer v1':
    raise SystemExit('system lifecycle unit is unowned')
directives = {}
section = ''
for line in lines[1:]:
    line = line.strip()
    if not line or line.startswith(('#',';')): continue
    if line.startswith('['): section = line; continue
    key, sep, value = line.partition('=')
    if section == '[Service]' and sep:
        directives.setdefault(key, []).append(value)
expected = {}
for line in (expected_exec + '\n' + expected_environment).splitlines():
    key, value = line.split('=',1)
    expected.setdefault(key, []).append(value)
for key, values in expected.items():
    if directives.get(key) != values: raise SystemExit('conflicting system unit directive: ' + key)
allowed = set(expected) | {'Restart','RestartSec','KillSignal','TimeoutStopSec','NoNewPrivileges','PrivateTmp','UMask'}
if set(directives) - allowed: raise SystemExit('unexpected system service directive')
settings = {}
for line in effective.splitlines():
    key, sep, value = line.partition('=')
    if not sep or key in settings:
        raise SystemExit('invalid or duplicate effective unit property')
    settings[key] = value
if settings.get('FragmentPath') != unit or settings.get('User') != 'root':
    raise SystemExit('conflicting effective unit path or user')
for key in ('DropInPaths','PassEnvironment','UnsetEnvironment'):
    if settings.get(key) != '': raise SystemExit('conflicting effective unit setting: ' + key)
# v255 prints no EnvironmentFiles property for an empty array, even with --all.
if settings.get('EnvironmentFiles', '') != '':
    raise SystemExit('conflicting effective unit setting: EnvironmentFiles')
def parse_show_words(value):
    # systemctl prints string arrays with systemd's shell_maybe_quote(), not
    # shell syntax. Decode only its double-quoted escape set and three-digit
    # octal escapes; never evaluate or apply shell expansion.
    words, word = [], []
    quoted = False
    active = False
    i = 0
    while i < len(value):
        c = value[i]
        if c == '"':
            quoted = not quoted
            active = True
            i += 1
            continue
        if c.isspace() and not quoted:
            if active:
                words.append(''.join(word)); word = []; active = False
            i += 1
            continue
        if c == '\\':
            i += 1
            if i >= len(value): raise SystemExit('malformed effective unit environment')
            if i + 2 < len(value) and all(ch in '01234567' for ch in value[i:i+3]):
                number = int(value[i:i+3], 8)
                if number > 255: raise SystemExit('malformed effective unit environment')
                word.append(chr(number))
                i += 3
                active = True
                continue
            escaped = value[i]
            controls = {'a':'\a', 'b':'\b', 'f':'\f', 'n':'\n', 'r':'\r', 't':'\t', 'v':'\v'}
            if escaped in controls: escaped = controls[escaped]
            elif escaped not in '\\"$`': raise SystemExit('malformed effective unit environment')
            word.append(escaped); active = True; i += 1
            continue
        word.append(c); active = True; i += 1
    if quoted: raise SystemExit('malformed effective unit environment')
    if active: words.append(''.join(word))
    return words

# Unit quoting escapes literal specifiers; show returns expanded values.
environment = [item.replace('%%', '%') for value in expected['Environment'] for item in shlex.split(value)]
if sorted(parse_show_words(settings.get('Environment',''))) != sorted(environment):
    raise SystemExit('conflicting effective unit environment')
argv = [item.replace('%%', '%') for item in shlex.split(expected_exec.split('=',1)[1])]
execution = settings.get('ExecStart','')
# systemd show uses a single structured command record, including status fields.
prefix = '{ path=' + argv[0] + ' ; argv[]=' + ' '.join(argv) + ' ; '
if not execution.startswith(prefix) or execution.count('{ path=') != 1 or 'ignore_errors=no' not in execution:
    raise SystemExit('conflicting effective unit command')
PYUNIT
                        [ "$?" -eq 0 ] || die "system lifecycle unit has conflicting effective settings"
                    done
                    ;;
            esac
            systemctl --system "$@"
            ;;
        *) return 1 ;;
    esac
}

write_install_context() {
    [ "$MODE" = client ] || return 0
    python3 - "$INSTALL_ROOT" "$CONFIG_ROOT" "$DATA_ROOT" "$ACCOUNT_HOME" "$SYSTEMD_USER_DIR" "$SYSTEMD_SCOPE" "$(id -u)" "$INSTALLATION_PATH" "$ALLOW_ROOT" "${CONTEXT_REGISTRATION_COMPLETE:-}" "$CONTEXT_ENVIRONMENT_NAMES" <<'PYCONTEXT'
import json, os, pathlib, sys, tempfile
root, config, data, home, units, scope, uid, agent_path, authorized, completed, environment_names = sys.argv[1:]
keys = environment_names.split()
v = dict(installRoot=root, configRoot=config, dataRoot=data, accountHome=home, unitDirectory=units, scope=scope, accountUid=uid, allowRoot=authorized == "1",
         environment={key:os.environ[key] for key in keys if os.environ.get(key)})
v['environment']['PATH'] = agent_path
for value in (root, config, data, home, units, *v['environment'].values()):
    if not value or any(ord(c)<32 or ord(c)==127 for c in value): raise SystemExit('invalid installation context value')
path = pathlib.Path(root) / 'install-context.json'
if path.is_symlink(): raise SystemExit("unsafe installation context")
v['registrationComplete'] = True if scope == 'none' else False
if path.exists() and scope != 'none':
    v['registrationComplete'] = json.loads(path.read_text()).get('registrationComplete', True)
if completed: v['registrationComplete'] = completed == '1'
tmp = None
try:
    with tempfile.NamedTemporaryFile(mode='w', dir=path.parent, prefix='.install-context-', delete=False) as f:
        tmp = pathlib.Path(f.name)
        json.dump(v, f)
        f.flush()
        os.fsync(f.fileno())
    tmp.replace(path)
finally:
    if tmp is not None: tmp.unlink(missing_ok=True)
PYCONTEXT
}

unit_account_environment() {
    [ "$SYSTEMD_SCOPE" != none ] || return 0
    if [ "$SYSTEMD_SCOPE" = system ]; then printf '%s\n' 'User=root'; fi
    printf 'Environment=%s\n' "$(systemd_quote "HOME=$ACCOUNT_HOME")"
    for environment_name in $CONTEXT_ENVIRONMENT_NAMES; do
        if [ "$environment_name" = PATH ]; then environment_value=$INSTALLATION_PATH; else environment_value=$(printenv "$environment_name" || true); fi
        [ -z "$environment_value" ] || printf 'Environment=%s\n' "$(systemd_quote "$environment_name=$environment_value")"
    done
}

unit_target() {
    if [ "$SYSTEMD_SCOPE" = system ]; then printf '%s' multi-user.target; else printf '%s' default.target; fi
}

check_linux_x64() {
    [ "$(uname -s 2>/dev/null || true)" = Linux ] || die "this installer supports Linux only"
    machine=$(uname -m 2>/dev/null || true)
    case $machine in
        x86_64|amd64) ;;
        *) die "unsupported architecture '$machine'; this release supports Linux x64" ;;
    esac
}

require_command() {
    command -v "$1" >/dev/null 2>&1 || die "required command is unavailable: $1"
}

require_install_commands() {
    require_command curl
    require_command openssl
    require_command sha256sum
    require_command python3
    require_command mktemp
    require_command tar
}

assert_no_symlink_ancestors() {
    require_command python3
    python3 - "$1" <<'PY'
import os
import pathlib
import sys

path = pathlib.Path(os.path.abspath(sys.argv[1]))
current = path
missing = []
while True:
    if current.is_symlink():
        raise SystemExit(f"path contains a symbolic-link ancestor: {current}")
    if not current.exists():
        missing.append(current)
    if current.parent == current:
        break
    current = current.parent
for item in reversed(missing):
    # The path can be created after this check only by this installer.
    if item.is_symlink():
        raise SystemExit(f"path became a symbolic link: {item}")
PY
}

ensure_private_dir() {
    target=$1
    assert_no_symlink_ancestors "$target" || die "cannot safely use directory: $target"
    if [ -e "$target" ]; then
        python3 - "$target" <<'PYOWNER'
import os, pathlib, sys
p = pathlib.Path(sys.argv[1])
if not p.is_dir() or p.stat().st_uid != os.getuid(): raise SystemExit('directory belongs to another account')
PYOWNER
    fi
    mkdir -p "$target"
    chmod 700 "$target"
}

resolve_public_key() {
    if [ "$DEVELOPMENT" -eq 1 ] && [ "$PUBLIC_KEY_EXPLICIT" -ne 1 ]; then
        die "--development requires an explicit local --public-key file"
    fi
    if [ "$PUBLIC_KEY_EXPLICIT" -eq 1 ]; then
        [ "$DEVELOPMENT" -eq 1 ] || die "external public keys require --development"
        PUBLIC_KEY_FILE=$(absolute_path "$PUBLIC_KEY_FILE")
    elif [ "$EMBEDDED_RELEASE_PUBLIC_KEY" != "$UNCONFIGURED_KEY_MARKER" ]; then
        PUBLIC_KEY_FILE=$TMP_DIR/release-public-key.pem
        printf '%s\n' "$EMBEDDED_RELEASE_PUBLIC_KEY" > "$PUBLIC_KEY_FILE"
        chmod 600 "$PUBLIC_KEY_FILE"
    else
        die "no pinned release public key is configured; use a packaged installer or --public-key"
    fi
    [ -f "$PUBLIC_KEY_FILE" ] || die "pinned release public key is not a regular file"
    if ! openssl rsa -pubin -in "$PUBLIC_KEY_FILE" -noout >/dev/null 2>&1; then
        die "pinned release public key is not an RSA public key"
    fi
    key_bits=$(openssl rsa -pubin -in "$PUBLIC_KEY_FILE" -text -noout 2>/dev/null |
        sed -n 's/.*(\([0-9][0-9]*\) bit).*/\1/p' | head -n 1)
    is_number "$key_bits" || die "could not determine pinned RSA public-key size"
    [ "$key_bits" -ge 3072 ] || die "pinned release public key must be at least 3072 bits"
}

# Check each destination before following it. Signed CDN URLs must stay out of logs.
fetch_https() {
    source_url=$1
    output_path=$2
    maximum_bytes=$3
    download_protocol='=https'
    case $source_url in
        http://*)
            [ "$DEVELOPMENT" -eq 1 ] && [ "$ALLOW_HTTP" -eq 1 ] || die "HTTP downloads require --development --allow-http"
            download_protocol='=http,https'
            ;;
    esac
    set -- --disable --globoff --fail --silent --proto "$download_protocol" \
        --tlsv1.2 --connect-timeout 20 --max-time 300 --speed-limit 1024 --speed-time 30 \
        --max-filesize "$maximum_bytes"
    if [ -n "$CA_FILE" ]; then
        set -- "$@" --cacert "$CA_FILE"
    fi
    redirects=0
    while :; do
        result=$(curl "$@" --output "$output_path" --write-out '%{http_code}:%{redirect_url}' -- "$source_url") || return 1
        case ${result%%:*} in
            200) return 0 ;;
            301|302|303|307|308) ;;
            *) warn "release download returned HTTP ${result%%:*}"; return 1 ;;
        esac
        [ "$redirects" -lt 5 ] || return 1
        redirects=$((redirects + 1))
        source_url=${result#*:}
        if [ "$ORIGIN" = "$GITHUB_ORIGIN" ]; then
            # GitHub has renamed its asset host before, so accept its whole asset domain.
            case $source_url in https://*) ;; *) return 1 ;; esac
            asset_host=${source_url#https://}
            asset_host=${asset_host%%/*}
            case $asset_host in
                *[!a-z0-9.-]*) return 1 ;;
                *.githubusercontent.com) ;;
                *) return 1 ;;
            esac
        else
            case $source_url in
                "$REDIRECT_ORIGIN"/*) ;;
                *) return 1 ;;
            esac
        fi
    done
}

validate_origin() {
    case $ORIGIN in
        https://*) ;;
        http://*) [ "$DEVELOPMENT" -eq 1 ] && [ "$ALLOW_HTTP" -eq 1 ] || die "HTTP release origin requires --development --allow-http" ;;
        *) die "release origin must use HTTPS" ;;
    esac
    case $ORIGIN in
        *'?'*|*'#'*|*'@'*) die "release origin must not contain query, fragment or user-info" ;;
    esac
    ORIGIN=${ORIGIN%/}
    REDIRECT_ORIGIN=$(python3 - "$ORIGIN" "$GITHUB_ORIGIN" <<'URLPY'
import sys
from urllib.parse import urlsplit
u = urlsplit(sys.argv[1])
if not u.hostname or u.username or u.password or u.query or u.fragment or any(c.isspace() for c in sys.argv[1]) or "\\" in sys.argv[1]:
    raise SystemExit(1)
u.port
if u.hostname == "github.com":
    if sys.argv[1] != sys.argv[2]:
        raise SystemExit(1)
print("https://" + u.netloc)
URLPY
    ) || die "release origin is invalid"
    if [ "$ORIGIN" = "$GITHUB_ORIGIN" ]; then
        RELEASE_VERSION=${RELEASE_VERSION:-$PACKAGED_VERSION}
        [ -n "$RELEASE_VERSION" ] || die "GitHub downloads require a packaged installer or --release-version"
    fi
    [ -n "$ORIGIN" ] || die "release origin is empty"
    [ -z "$CA_FILE" ] || { CA_FILE=$(absolute_path "$CA_FILE"); [ -f "$CA_FILE" ] || die "CA file is not a regular file"; }
}

validate_requested_version() {
    [ -n "$RELEASE_VERSION" ] || return 0
    if ! python3 - "$RELEASE_VERSION" <<'PY'
import re
import sys

version = sys.argv[1]
if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?", version):
    raise SystemExit("invalid version segment")
PY
    then
        die "--release-version must be a safe semantic version"
    fi
}

decode_signature() {
    signature_path=$1
    output_path=$2
    python3 - "$signature_path" "$output_path" <<'PY'
import base64
import pathlib
import sys

raw = pathlib.Path(sys.argv[1]).read_bytes()
try:
    compact = b"".join(raw.split())
    if not compact:
        raise ValueError("empty signature")
    decoded = base64.b64decode(compact, validate=True)
except Exception as exc:
    raise SystemExit(f"release signature is not valid base64: {exc}")
if not decoded:
    raise SystemExit("release signature is empty")
pathlib.Path(sys.argv[2]).write_bytes(decoded)
PY
}

verify_manifest_signature() {
    release_manifest=$1
    release_signature=$2
    signature_binary=$3
    decode_signature "$release_signature" "$signature_binary" || die "release signature is not valid base64"
    if ! openssl dgst -sha256 -verify "$PUBLIC_KEY_FILE" -signature "$signature_binary" \
        -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$release_manifest" \
        >/dev/null 2>"$TMP_DIR/signature-error"; then
        die "release manifest signature verification failed"
    fi
}

validate_manifest() {
    release_manifest=$1
    artifact_output=$2
    python3 - "$release_manifest" "$MODE" "$RELEASE_VERSION" "$DEVELOPMENT" > "$artifact_output" <<'PY'
import datetime
import json
import pathlib
import re
import sys

manifest_path, mode, requested, development = sys.argv[1:]

def object_no_duplicates(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate JSON property")
        result[key] = value
    return result

try:
    manifest = json.loads(pathlib.Path(manifest_path).read_text(encoding="utf-8"),
                          object_pairs_hook=object_no_duplicates)
except Exception as exc:
    raise SystemExit(f"release manifest JSON is invalid: {exc}")

if not isinstance(manifest, dict) or set(manifest) != {
    "schemaVersion", "version", "publishedAt", "protocol", "artifacts", "trust"
}:
    raise SystemExit("release manifest has an unsupported schema")
if type(manifest["schemaVersion"]) is not int or manifest["schemaVersion"] != 1:
    raise SystemExit("release manifest schemaVersion must be 1")
version = manifest["version"]
if not isinstance(version, str) or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", version):
    raise SystemExit("release version is invalid")
if requested and requested != version:
    raise SystemExit(f"requested release {requested} is not the signed release {version}")
published = manifest["publishedAt"]
if not isinstance(published, str) or not published or not re.search(r"(?:Z|[+-][0-9]{2}:[0-9]{2})$", published):
    raise SystemExit("publishedAt is required")
try:
    datetime.datetime.fromisoformat(published.replace("Z", "+00:00"))
except ValueError:
    raise SystemExit("publishedAt must be an ISO-8601 timestamp")
protocol = manifest["protocol"]
if (not isinstance(protocol, dict) or set(protocol) != {"minimum", "maximum"} or
    type(protocol["minimum"]) is not int or type(protocol["maximum"]) is not int or
    protocol != {"minimum": 1, "maximum": 1}):
    raise SystemExit("release protocol must be exactly 1 to 1")
trust = manifest["trust"]
if trust not in ("production", "development"):
    raise SystemExit("release trust must be production or development")
if re.search(r"(?:^|[.-])dev(?:[.-]|$)", version.split("-", 1)[1] if "-" in version else "", re.I) and development != "1":
    raise SystemExit("development release versions require --development")
if trust == "production":
    match = re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-rc\.([1-9][0-9]*))?", version)
    if not match or any(int(part) > limit for part, limit in zip(match.groups("0"), (65534, 65535, 65535, 49999))):
        raise SystemExit("unsupported public release version")
    if match[4] and not requested:
        raise SystemExit("release candidates require an explicit version")
if trust == "development" and (development != "1"):
    raise SystemExit("development releases require --development")
artifacts = manifest["artifacts"]
if not isinstance(artifacts, list) or not 0 < len(artifacts) <= 8:
    raise SystemExit("release artifact list is invalid")
identities = set()
file_names = set()
selected = None
for artifact in artifacts:
    if not isinstance(artifact, dict) or set(artifact) != {
        "component", "platform", "architecture", "fileName", "sha256", "sizeBytes"
    }:
        raise SystemExit("release artifact has an unsupported schema")
    component = artifact["component"]
    platform = artifact["platform"]
    architecture = artifact["architecture"]
    file_name = artifact["fileName"]
    digest = artifact["sha256"]
    size = artifact["sizeBytes"]
    if component not in ("client", "server") or platform not in ("linux", "windows") or architecture != "x64":
        raise SystemExit("release artifact targets an unsupported platform")
    if component == "server" and platform != "linux":
        raise SystemExit("server artifacts are Linux-only")
    if not isinstance(file_name, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,180}", file_name):
        raise SystemExit("release artifact file name is unsafe")
    if ".." in file_name or not file_name.endswith(".tar.gz" if platform == "linux" else ".msix"):
        raise SystemExit("release artifact file name has an invalid extension")
    if not isinstance(digest, str) or not re.fullmatch(r"[a-f0-9]{64}", digest):
        raise SystemExit("release artifact sha256 must be lowercase hexadecimal")
    if not isinstance(size, int) or isinstance(size, bool) or size <= 0 or size > 1024 * 1024 * 1024:
        raise SystemExit("release artifact size is invalid")
    identity = (component, platform, architecture)
    if identity in identities or file_name.lower() in file_names:
        raise SystemExit("release manifest contains a duplicate artifact")
    identities.add(identity)
    file_names.add(file_name.lower())
    if component == mode and platform == "linux" and architecture == "x64":
        selected = (file_name, digest, str(size))
if selected is None:
    raise SystemExit(f"no Linux x64 {mode} artifact is present")
print(version)
print("\t".join(selected))
PY
}

verify_artifact() {
    artifact_path=$1
    expected_hash=$2
    expected_size=$3
    actual_size=$(wc -c < "$artifact_path" | tr -d ' ')
    [ "$actual_size" = "$expected_size" ] || die "release artifact size does not match the signed manifest"
    actual_hash=$(sha256sum "$artifact_path" | awk '{print $1}')
    [ "$actual_hash" = "$expected_hash" ] || die "release artifact hash does not match the signed manifest"
}

safe_extract_archive() {
    archive_path=$1
    destination=$2
    python3 - "$archive_path" "$destination" "$MODE" <<'PY'
import os
import pathlib
import posixpath
import stat
import tarfile
import sys

archive, destination, mode = sys.argv[1:]
root = pathlib.Path(destination)
root.mkdir(parents=True, exist_ok=False)
seen = set()
has_binary = False
has_wwwroot = False
regular_file_count = 0
regular_file_bytes = 0

def fail(message):
    raise SystemExit(f"unsafe release archive: {message}")

try:
    with tarfile.open(archive, "r:gz") as stream:
        members = stream.getmembers()
        if not members:
            fail("archive is empty")
        for member in members:
            name = member.name
            if not name or "\x00" in name or "\\" in name or any(ord(ch) < 32 or ord(ch) == 127 for ch in name):
                fail("member name contains unsafe characters")
            if name.startswith("/") or name.startswith("./") or "//" in name:
                fail(f"member path is not relative: {name!r}")
            parts = name.split("/")
            if any(part in ("", ".", "..") for part in parts):
                fail(f"member path traverses a parent: {name!r}")
            normalized = posixpath.normpath(name)
            if normalized != name:
                fail(f"member path is not normalized: {name!r}")
            if name in seen:
                fail(f"duplicate member: {name}")
            seen.add(name)
            if member.issym() or member.islnk() or member.isdev() or member.isfifo():
                fail(f"links or special files are not allowed: {name}")
            target = root.joinpath(*parts)
            try:
                inside = os.path.commonpath((os.path.abspath(root), os.path.abspath(target))) == os.path.abspath(root)
            except ValueError:
                inside = False
            if not inside:
                fail(f"member escapes extraction root: {name}")
            if member.isdir():
                target.mkdir(parents=True, exist_ok=False)
            elif member.isreg():
                if member.size < 0 or member.size > 1024 * 1024 * 1024:
                    fail(f"member is too large: {name}")
                regular_file_count += 1
                regular_file_bytes += member.size
                if regular_file_count > 20000 or regular_file_bytes > 2 * 1024 * 1024 * 1024:
                    fail("archive contains too many files or bytes")
                target.parent.mkdir(parents=True, exist_ok=True)
                source = stream.extractfile(member)
                if source is None:
                    fail(f"member has no content: {name}")
                with target.open("xb") as output:
                    while True:
                        block = source.read(1024 * 1024)
                        if not block:
                            break
                        output.write(block)
                os.chmod(target, stat.S_IMODE(member.mode) or 0o600)
            else:
                fail(f"unsupported member type: {name}")
            if name == ("bin/Skillhold.Agent" if mode == "client" else "bin/Skillhold.Server"):
                if not member.isreg():
                    fail("required executable is not a regular file")
                has_binary = True
            if mode == "server" and (name == "wwwroot" or name.startswith("wwwroot/") or
                                      name == "bin/wwwroot" or name.startswith("bin/wwwroot/")):
                has_wwwroot = True
except (tarfile.TarError, OSError) as exc:
    fail(str(exc))

if not has_binary:
    fail("required Skillhold executable is missing")
if mode == "server" and not has_wwwroot:
    fail("server archive must contain wwwroot")
PY
}

ensure_install_root() {
    target_root=$1
    target_component=$2
    ensure_private_dir "$target_root"
    marker=$target_root/.skillhold-install-root
    if [ -e "$marker" ] || [ -L "$marker" ]; then
        [ ! -L "$marker" ] && [ -f "$marker" ] || die "installer root marker is not a regular file: $target_root"
        marker_component=$(sed -n 's/^component=//p' "$marker" | head -n 1)
        [ "$marker_component" = "$target_component" ] || die "install root belongs to another Skillhold component"
    else
        # A non-empty unmarked directory could contain user files.  Do not adopt it.
        for entry in "$target_root"/* "$target_root"/.[!.]* "$target_root"/..?*; do
            [ -e "$entry" ] || [ -L "$entry" ] || continue
            die "install root is non-empty and not owned by Skillhold: $target_root"
        done
        printf 'version=1\ncomponent=%s\n' "$target_component" > "$marker"
        chmod 600 "$marker"
    fi
    ensure_private_dir "$target_root/releases"
}

verify_owned_development_release() {
    owned_release=$1
    owned_version=$(basename "$owned_release")
    owned_marker=$owned_release/.skillhold-release
    [ -d "$owned_release" ] && [ ! -L "$owned_release" ] &&
        [ -f "$owned_marker" ] && [ ! -L "$owned_marker" ] &&
        grep -Fqx "version=$owned_version" "$owned_marker" &&
        grep -Fqx "component=$COMPONENT" "$owned_marker" || die "development refresh refuses an unowned release"
    owned_manifest=$owned_release/metadata/release.json
    [ -f "$owned_manifest" ] && [ ! -L "$owned_manifest" ] || die "owned manifest is missing or unsafe"
    owned_manifest_hash=$(sha256sum "$owned_manifest" | awk '{print $1}')
    grep -Fqx "manifestSha256=$owned_manifest_hash" "$owned_marker" || die "owned manifest has changed"
    python3 - "$owned_manifest" <<'PYTRUST' || die "manual development refresh requires an existing development release"
import json, sys
if json.load(open(sys.argv[1]))["trust"] != "development":
    raise SystemExit(1)
PYTRUST
    owned_tree_hash=$(release_tree_hash "$owned_release") || die "owned release cannot be verified"
    [ -f "$owned_release/metadata/tree.sha256" ] && [ ! -L "$owned_release/metadata/tree.sha256" ] &&
        [ "$(cat "$owned_release/metadata/tree.sha256")" = "$owned_tree_hash" ] &&
        grep -Fqx "treeSha256=$owned_tree_hash" "$owned_marker" || die "release directory already exists with different contents: owned release files have changed"
}

snapshot_development_refresh_path() {
    snapshot_path=$1
    snapshot_name=$2
    assert_no_symlink_ancestors "$snapshot_path"
    if path_exists "$snapshot_path"; then
        cp -pR "$snapshot_path" "$TMP_DIR/$snapshot_name"
    else
        touch "$TMP_DIR/$snapshot_name.absent"
    fi
}

restore_development_refresh_path() {
    restore_path=$1
    restore_name=$2
    assert_no_symlink_ancestors "$restore_path"
    rm -rf "$restore_path"
    if [ ! -f "$TMP_DIR/$restore_name.absent" ]; then
        cp -pR "$TMP_DIR/$restore_name" "$restore_path"
    fi
}

quiesce_development_refresh() {
    [ "$DEVELOPMENT_REFRESH" -eq 1 ] || return 0
    [ -L "$target_root/current" ] || return 0
    old_release=$(readlink -f "$target_root/current")
    verify_owned_development_release "$old_release"
    assert_update_cleanup_safe
    if [ "$NO_SYSTEMD" -eq 0 ]; then
        systemd_available || die "cannot stop the existing development companion without its user manager; stop it explicitly and use --no-systemd"
        [ -f "$UNIT_PATH" ] && [ ! -L "$UNIT_PATH" ] &&
            head -n 1 "$UNIT_PATH" | grep -Fqx '# Managed by Skillhold installer v1' &&
            grep -Fqx "$(client_unit_exec_line)" "$UNIT_PATH" || die "cannot stop an unowned development service"
        systemctl_scope stop "$UNIT_NAME" || die "could not stop the existing development companion"
        if [ -f "$SYSTEMD_USER_DIR/skillhold-updater.service" ]; then
            [ ! -L "$SYSTEMD_USER_DIR/skillhold-updater.service" ] &&
                head -n 1 "$SYSTEMD_USER_DIR/skillhold-updater.service" | grep -Fqx '# Managed by Skillhold installer v1' &&
                grep -Fqx "ExecStart=$(systemd_quote "$INSTALL_ROOT/updater/Skillhold.Updater") --config-root $(systemd_quote "$CONFIG_ROOT")" "$SYSTEMD_USER_DIR/skillhold-updater.service" || die "cannot stop an unowned updater service"
            systemctl_scope stop skillhold-updater.service || die "could not stop update recovery"
        fi
    fi
    require_command flock
    ensure_private_dir "$DATA_ROOT/state"
    assert_no_symlink_ancestors "$DATA_ROOT/state/background-service.lock"
    assert_no_symlink_ancestors "$DATA_ROOT/state/updater.lock"
    exec 9>>"$DATA_ROOT/state/background-service.lock"
    flock -n 9 || die "development companion is still running; stop it before reinstalling"
    exec 8>>"$DATA_ROOT/state/updater.lock"
    flock -n 8 || die "update helper is still running; stop it before reinstalling"
    assert_update_cleanup_safe
    [ "$(readlink -f "$target_root/current")" = "$old_release" ] ||
        die "the active release changed while stopping; retry with the current release"
    REFRESH_LOCKED=1
    REFRESH_CURRENT=$target_root/current
    REFRESH_OLD_TARGET=$(readlink "$REFRESH_CURRENT")
    snapshot_development_refresh_path "$INSTALL_ROOT/bin/skillhold-install" previous-install-helper
    snapshot_development_refresh_path "$INSTALL_ROOT/install-context.json" previous-install-context
    snapshot_development_refresh_path "$UNIT_PATH" previous-client-unit
    snapshot_development_refresh_path "$SYSTEMD_USER_DIR/skillhold-updater.service" previous-updater-unit
    snapshot_development_refresh_path "$INSTALL_ROOT/updater" previous-updater-tree
    snapshot_development_refresh_path "$CONFIG_ROOT/update-config.json" previous-update-config
    snapshot_development_refresh_path "$CONFIG_ROOT/release-public-key.pem" previous-release-key
    REFRESH_SNAPSHOT_READY=1
}

finish_development_refresh() {
    REFRESH_CURRENT=
    if [ -n "$REFRESH_BACKUP" ]; then
        rm -rf "$REFRESH_BACKUP"
        REFRESH_BACKUP=
    fi
    if [ "$REFRESH_LOCKED" -eq 1 ]; then
        exec 9>&-
        exec 8>&-
        REFRESH_LOCKED=0
    fi
}

cleanup_install() {
    if [ -n "$REFRESH_CURRENT" ] && [ "$REFRESH_LOCKED" -eq 0 ]; then
        if systemd_available; then
            if [ -f "$SYSTEMD_USER_DIR/skillhold-updater.service" ]; then
                systemctl_scope stop skillhold-updater.service >/dev/null 2>&1 || {
                    warn "could not stop refreshed update recovery; rollback backup retained at $REFRESH_BACKUP"
                    return
                }
            fi
            systemctl_scope stop "$UNIT_NAME" >/dev/null 2>&1 || {
                warn "could not stop the refreshed service; rollback backup retained at $REFRESH_BACKUP"
                return
            }
        fi
        exec 9>>"$DATA_ROOT/state/background-service.lock"
        exec 8>>"$DATA_ROOT/state/updater.lock"
        if ! flock -n 9 || ! flock -n 8; then
            warn "refreshed processes are still running; rollback backup retained at $REFRESH_BACKUP"
            return
        fi
    fi
    if [ -n "$REFRESH_BACKUP" ] && [ -d "$REFRESH_BACKUP" ]; then
        [ -z "$REFRESH_RELEASE" ] || rm -rf "$REFRESH_RELEASE"
        mv "$REFRESH_BACKUP" "$REFRESH_RELEASE" || warn "development rollback requires restoring $REFRESH_BACKUP"
    fi
    if [ -n "$REFRESH_CURRENT" ] && [ -n "$REFRESH_OLD_TARGET" ]; then
        ln -s "$REFRESH_OLD_TARGET" "$REFRESH_CURRENT.rollback.$$" &&
            mv -fT "$REFRESH_CURRENT.rollback.$$" "$REFRESH_CURRENT" || warn "could not restore the previous active release"
    fi
    if [ -n "$REFRESH_CURRENT" ]; then
        if [ "$REFRESH_SNAPSHOT_READY" -eq 1 ]; then
            restore_development_refresh_path "$INSTALL_ROOT/updater" previous-updater-tree
            restore_development_refresh_path "$CONFIG_ROOT/update-config.json" previous-update-config
            restore_development_refresh_path "$CONFIG_ROOT/release-public-key.pem" previous-release-key
            restore_development_refresh_path "$INSTALL_ROOT/bin/skillhold-install" previous-install-helper
            restore_development_refresh_path "$INSTALL_ROOT/install-context.json" previous-install-context
            restore_development_refresh_path "$UNIT_PATH" previous-client-unit
            restore_development_refresh_path "$SYSTEMD_USER_DIR/skillhold-updater.service" previous-updater-unit
        fi
        if systemd_available; then systemctl_scope daemon-reload >/dev/null 2>&1 || true; fi
    fi
    rm -rf "$TMP_DIR"
}

install_release_tree() {
    target_root=$1
    version=$2
    artifact_path=$3
    artifact_hash=$4
    release_manifest=$5
    release_manifest_hash=$6
    ensure_install_root "$target_root" "$COMPONENT"
    releases_root=$target_root/releases
    release_dir=$releases_root/$version
    stage_dir=$TMP_DIR/release-stage
    if [ -e "$release_dir" ] || [ -L "$release_dir" ]; then
        [ -d "$release_dir" ] && [ ! -L "$release_dir" ] || die "release directory is not a safe directory: $release_dir"
        release_marker=$release_dir/.skillhold-release
        if [ -f "$release_marker" ] &&
            [ ! -L "$release_marker" ] &&
            grep -Fqx "version=$version" "$release_marker" &&
            grep -Fqx "component=$COMPONENT" "$release_marker" &&
            grep -Fqx "artifactSha256=$artifact_hash" "$release_marker" &&
            grep -Fqx "manifestSha256=$release_manifest_hash" "$release_marker" &&
            [ -f "$release_dir/metadata/release.json" ] &&
            [ ! -L "$release_dir/metadata/release.json" ] &&
            [ "$(sha256sum "$release_dir/metadata/release.json" | awk '{print $1}')" = "$release_manifest_hash" ] &&
            [ -f "$release_dir/metadata/tree.sha256" ] &&
            [ ! -L "$release_dir/metadata/tree.sha256" ] &&
            tree_hash=$(release_tree_hash "$release_dir") &&
            [ "$(cat "$release_dir/metadata/tree.sha256")" = "$tree_hash" ] &&
            [ "$tree_hash" = "$(sed -n 's/^treeSha256=//p' "$release_marker" | head -n 1)" ]; then
            :
        else
            [ "$DEVELOPMENT_REFRESH" -eq 1 ] || die "release directory already exists with different contents: $release_dir"
            verify_owned_development_release "$release_dir"
            REFRESH_BACKUP=$releases_root/.development-backup-$$
            REFRESH_RELEASE=$release_dir
            [ ! -e "$REFRESH_BACKUP" ] || die "development backup path already exists"
        fi
    fi
    safe_extract_archive "$artifact_path" "$stage_dir" || die "release archive could not be extracted safely"
    binary_name=Skillhold.Agent
    [ "$MODE" = server ] && binary_name=Skillhold.Server
    [ -x "$stage_dir/bin/$binary_name" ] || chmod u+rx "$stage_dir/bin/$binary_name"
    chmod -R u+rwX,go-rwx "$stage_dir"
    mkdir -p "$stage_dir"/metadata
    cp "$release_manifest" "$stage_dir/metadata/release.json"
    chmod 600 "$stage_dir/metadata/release.json"
    tree_hash=$(release_tree_hash "$stage_dir")
    printf '%s\n' "$tree_hash" > "$stage_dir/metadata/tree.sha256"
    chmod 600 "$stage_dir/metadata/tree.sha256"
    {
        printf 'version=%s\n' "$version"
        printf 'artifactSha256=%s\n' "$artifact_hash"
        printf 'manifestSha256=%s\n' "$release_manifest_hash"
        printf 'treeSha256=%s\n' "$tree_hash"
        printf 'component=%s\n' "$COMPONENT"
    } > "$stage_dir/.skillhold-release"
    chmod 600 "$stage_dir/.skillhold-release"
    quiesce_development_refresh
    if [ -n "$REFRESH_BACKUP" ]; then
        mv "$release_dir" "$REFRESH_BACKUP" || die "could not preserve the previous development release"
    fi
    if [ ! -d "$release_dir" ]; then
        mv "$stage_dir" "$release_dir" || die "could not publish the staged release directory"
    fi
    CURRENT_LINK=$target_root/current
    if [ -e "$CURRENT_LINK" ] || [ -L "$CURRENT_LINK" ]; then
        [ -L "$CURRENT_LINK" ] || die "active release path is not an installer-owned symlink: $CURRENT_LINK"
        current_target=$(readlink "$CURRENT_LINK" 2>/dev/null || true)
        case $current_target in
            /*) current_target_abs=$current_target ;;
            *) current_target_abs=$(cd "$(dirname "$CURRENT_LINK")" && cd "$(dirname "$current_target")" && pwd -P)/$(basename "$current_target") ;;
        esac
        [ "$current_target_abs" = "$release_dir" ] || {
            rm -f "$target_root/.current.tmp.$$"
            ln -s "$release_dir" "$target_root/.current.tmp.$$"
            mv -fT "$target_root/.current.tmp.$$" "$CURRENT_LINK"
        }
    else
        ln -s "$release_dir" "$CURRENT_LINK"
    fi
    BIN_ROOT=$target_root/bin
    ensure_private_dir "$BIN_ROOT"
    wrapper_name=skillhold-agent
    binary_name=Skillhold.Agent
    [ "$MODE" = server ] && wrapper_name=skillhold-server && binary_name=Skillhold.Server
    wrapper=$BIN_ROOT/$wrapper_name
    wrapper_target=../current/bin/$binary_name
    if [ -e "$wrapper" ] || [ -L "$wrapper" ]; then
        [ -L "$wrapper" ] || die "installer wrapper is not a symlink: $wrapper"
        [ "$(readlink "$wrapper")" = "$wrapper_target" ] || die "installer wrapper points elsewhere: $wrapper"
    else
        ln -s "$wrapper_target" "$wrapper"
    fi
    ACTIVE_BINARY=$CURRENT_LINK/bin/$binary_name
    chmod u+rx "$ACTIVE_BINARY"
}

copy_lifecycle_helper() {
    target_root=$1
    helper=$target_root/bin/skillhold-install
    source_path=${SKILLHOLD_INSTALLER_SOURCE:-$SCRIPT_PATH}
    source_path_abs=
    if [ -f "$source_path" ]; then
        source_path_abs=$(absolute_path "$source_path")
    fi
    if [ -n "$source_path_abs" ] && [ "$(head -n 1 "$source_path_abs" 2>/dev/null || true)" = '#!/bin/sh' ] &&
        grep -Fq 'Skillhold hosted Linux bootstrap' "$source_path_abs"; then
        if [ "$source_path_abs" != "$helper" ]; then
            cp "$source_path_abs" "$helper"
        fi
        chmod 700 "$helper"
        LIFECYCLE_HELPER=$helper
    else
        LIFECYCLE_HELPER=
        warn "the bootstrap was piped to a shell, so no local lifecycle helper was retained; save install.sh to run status/repair/uninstall later"
    fi
}

# Embedded so piped installations and retained helpers use the same algorithm.
release_tree_python() {
    cat <<'PY'
import hashlib
import json
import os
import pathlib
import stat

def release_tree_hash(release):
    if release.is_symlink() or not release.is_dir():
        raise ValueError("release is not a real directory")
    rows = []
    total_bytes = 0
    regular_files = 0
    def walk_error(error):
        raise error

    for directory, directories, files in os.walk(release, topdown=True, followlinks=False, onerror=walk_error):
        directory_path = pathlib.Path(directory)
        kept_directories = []
        for name in directories:
            path = directory_path / name
            if path.is_symlink():
                raise ValueError(f"symbolic link in release: {path}")
            kept_directories.append(name)
        directories[:] = kept_directories
        for name in files:
            path = directory_path / name
            relative = path.relative_to(release).as_posix()
            if path.is_symlink() or not path.is_file():
                raise ValueError(f"non-regular release file: {relative}")
            if relative in (".skillhold-release", "metadata/release.json", "metadata/tree.sha256"):
                continue
            regular_files += 1
            expected_size = path.stat().st_size
            total_bytes += expected_size
            if regular_files > 20000 or total_bytes > 2 * 1024 * 1024 * 1024:
                raise ValueError("release contains too many files or bytes")
            digest = hashlib.sha256()
            size = 0
            with path.open("rb") as source:
                for chunk in iter(lambda: source.read(1024 * 1024), b""):
                    size += len(chunk)
                    if total_bytes - expected_size + size > 2 * 1024 * 1024 * 1024:
                        raise ValueError("release contains too many files or bytes")
                    digest.update(chunk)
            total_bytes += size - expected_size
            rows.append({
                "path": relative,
                "sha256": digest.hexdigest(),
                "sizeBytes": size,
                "mode": stat.S_IMODE(path.stat().st_mode),
            })
    rows.sort(key=lambda row: row["path"])
    encoded = json.dumps(rows, ensure_ascii=True, separators=(",", ":"), sort_keys=False).encode()
    return hashlib.sha256(encoded).hexdigest()

PY
}

release_tree_hash() {
    {
        release_tree_python
        cat <<'PY'
import sys

try:
    print(release_tree_hash(pathlib.Path(sys.argv[1])))
except (OSError, ValueError) as exc:
    raise SystemExit(str(exc))
PY
    } | python3 - "$1"
}

check_active_release() {
    target_root=$1
    requested_version=$2
    current_link=$target_root/current
    [ -L "$current_link" ] || return 0
    python3 - "$current_link" "$target_root/releases" "$requested_version" "$DEVELOPMENT_REFRESH" "$MODE" <<'PY'
import os
import pathlib
import sys

current, releases, requested, development_refresh, component = sys.argv[1:]
target = pathlib.Path(os.path.realpath(current))
release_root = pathlib.Path(os.path.realpath(releases))
try:
    relative = target.relative_to(release_root)
except ValueError:
    raise SystemExit("active release symlink points outside the owned releases directory")
if len(relative.parts) != 1:
    raise SystemExit("active release symlink does not point to one version directory")
if relative.name != requested and development_refresh != "1":
    raise SystemExit(
        f"Skillhold {relative.name} is already installed, so {requested} was not installed. "
        + ("Choose Update on the dashboard's Devices page. If that is not offered, run this installer with "
           "'uninstall', then install again. " if component == "client" else
           "Back up the server, run this installer with 'uninstall', then install the new version. ")
        + "Uninstalling keeps your settings and data.")
if not target.is_dir() or target.is_symlink():
    raise SystemExit("active release symlink target is not a real release directory")
PY
}

write_unit() {
    unit_kind=$1
    unit_output=$UNIT_PATH
    [ "$unit_kind" != updater ] || unit_output=$SYSTEMD_USER_DIR/skillhold-updater.service
    if [ "$SYSTEMD_SCOPE" = system ]; then
        assert_no_symlink_ancestors "$SYSTEMD_USER_DIR"
        mkdir -p "$SYSTEMD_USER_DIR"

    else
        ensure_private_dir "$SYSTEMD_USER_DIR"
    fi
    if [ -e "$unit_output" ] || [ -L "$unit_output" ]; then
        [ ! -L "$unit_output" ] && [ -f "$unit_output" ] || die "existing user unit is not a regular file: $UNIT_PATH"
        head -n 1 "$unit_output" | grep -Fqx '# Managed by Skillhold installer v1' ||
            die "existing user unit is not owned by Skillhold: $UNIT_PATH"
        if [ "$unit_kind" = server ]; then
            grep -Fqx "$(server_unit_working_directory_line)" "$unit_output" &&
                grep -Fqx "$(server_unit_environment_file_line)" "$unit_output" &&
                grep -Fqx "$(server_unit_exec_line)" "$unit_output" || die "existing unit points to a different server installation: $UNIT_PATH"
        elif [ "$unit_kind" = updater ]; then
            grep -Fqx "$(updater_unit_exec_line)" "$unit_output" || die "updater unit points elsewhere"
        else
            grep -Fqx "$(client_unit_exec_line)" "$unit_output" || die "existing unit points to a different client installation: $UNIT_PATH"
        fi
    fi
    unit_tmp=$TMP_DIR/skillhold-agent.service
    {
        printf '%s\n' '# Managed by Skillhold installer v1'
        printf '%s\n' '[Unit]'
        printf 'Description=Skillhold %s\n' "$unit_kind"
        if [ "$SYSTEMD_SCOPE" = system ]; then printf '%s\n' 'After=network.target'; else printf '%s\n' 'After=default.target'; fi
        printf '%s\n' 'StartLimitIntervalSec=300'
        printf '%s\n' 'StartLimitBurst=10'
        printf '\n%s\n' '[Service]'
        unit_account_environment
        if [ "$unit_kind" = server ]; then
            printf '%s\n' "$(server_unit_working_directory_line)" "$(server_unit_environment_file_line)" "$(server_unit_exec_line)"
        elif [ "$unit_kind" = updater ]; then
            printf '%s\n' "$(updater_unit_exec_line)"
        else
            printf '%s\n' "$(client_unit_exec_line)"
        fi
        printf '%s\n' 'Restart=on-failure'
        if [ "$unit_kind" = updater ]; then printf '%s\n' 'RestartSec=10s'; else printf '%s\n' 'RestartSec=5s'; fi
        printf '%s\n' 'KillSignal=SIGTERM'
        printf '%s\n' 'TimeoutStopSec=30s'
        printf '%s\n' 'NoNewPrivileges=yes'
        printf '%s\n' 'PrivateTmp=yes'
        printf '%s\n' 'UMask=0077'
        printf '\n%s\n' '[Install]'
        printf 'WantedBy=%s\n' "$(unit_target)"
    } > "$unit_tmp"
    chmod 600 "$unit_tmp"
    mv "$unit_tmp" "$unit_output"
}

updater_unit_exec_line() {
    printf 'ExecStart=%s --config-root %s' "$(systemd_quote "$INSTALL_ROOT/updater/Skillhold.Updater")" "$(systemd_quote "$CONFIG_ROOT")"
}

client_unit_exec_line() {
    printf 'ExecStart=%s run --config-root %s --data-root %s' \
        "$(systemd_quote "$INSTALL_ROOT/current/bin/Skillhold.Agent")" \
        "$(systemd_quote "$CONFIG_ROOT")" "$(systemd_quote "$DATA_ROOT")"
}

server_unit_working_directory_line() {
    printf 'WorkingDirectory=%s' "$(systemd_quote "$SERVER_INSTALL_ROOT/current/bin")"
}

server_unit_environment_file_line() {
    printf 'EnvironmentFile=-%s' "$(systemd_quote "$SERVER_CONFIG_ROOT/server.env")"
}

server_unit_exec_line() {
    printf 'ExecStart=%s' "$(systemd_quote "$SERVER_INSTALL_ROOT/current/bin/Skillhold.Server")"
}


systemd_available() {
    [ "$NO_SYSTEMD" -eq 0 ] || return 1
    command -v systemctl >/dev/null 2>&1 || return 1
    systemctl_scope show-environment >/dev/null 2>&1
}

reload_and_register_unit() {
    if ! systemd_available; then
        if [ "$NO_SYSTEMD" -eq 1 ]; then
            if [ "$MODE" = client ]; then
                warn "systemd disabled explicitly; no background service was started; run $ACTIVE_BINARY run --config-root $CONFIG_ROOT --data-root $DATA_ROOT for foreground operation"
            else
                warn "systemd disabled explicitly; no background server was started; use the private server environment for foreground operation"
            fi
            return 0
        fi
        die "systemd $SYSTEMD_SCOPE manager is unavailable; unit was written at $UNIT_PATH but background operation was not registered. Restore manager access and retry. Foreground retry of an incomplete, never-enrolled client install requires verification that both companions are inactive and disabled; --no-systemd cannot bypass an unavailable manager."
    fi
    systemctl_scope daemon-reload >/dev/null 2>&1 || {
        die "systemd $SYSTEMD_SCOPE daemon-reload failed; unit remains at $UNIT_PATH but background operation was not registered"
    }
    if [ "$MODE" = client ]; then
        CONTEXT_REGISTRATION_COMPLETE=1
        write_install_context
        CONTEXT_REGISTRATION_COMPLETE=
    fi
    [ "$NO_START" -eq 1 ] && return 0
    systemctl_scope enable --now "$UNIT_NAME" >/dev/null 2>&1 ||
        die "could not enable/start $UNIT_NAME; run the retained helper start"
}

request_linger() {
    [ "$ENABLE_LINGER" -eq 1 ] || return 0
    require_command loginctl
    user_name=${USER:-$(id -un)}
    if ! loginctl enable-linger "$user_name" >/dev/null 2>&1; then
        die "loginctl enable-linger failed; obtain administrator authorization and rerun --enable-linger (sudo is never invoked automatically)"
    fi
    info "user lingering enabled for $user_name"
}

remove_owned_deployments() {
    state_root=$1
    registry=$state_root/deployments/deployments.json
    [ -f "$registry" ] || return 0
    python3 - "$registry" <<'PY'
import hashlib
import json
import os
import pathlib
import shutil
import stat
import sys
import unicodedata

registry = pathlib.Path(sys.argv[1])
try:
    entries = json.loads(registry.read_text(encoding="utf-8"))
except Exception:
    print("preserved deployment entries: deployments.json is invalid", file=sys.stderr)
    raise SystemExit(0)
if not isinstance(entries, list):
    print("preserved deployment entries: deployments.json is not a list", file=sys.stderr)
    raise SystemExit(0)

def safe_ancestors(path):
    current = pathlib.Path(os.path.abspath(path))
    while True:
        if current.is_symlink():
            return False
        if current.parent == current:
            return True
        current = current.parent

def files_fingerprint(root):
    rows = []
    regular_file_count = 0
    total_bytes = 0
    root = pathlib.Path(root)
    reserved_device_names = {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    }

    def is_skillhold_metadata(relative):
        for segment in relative.split("/"):
            lowered = segment.lower()
            if (lowered in (".skillhold", ".skillsync", ".skillhold-manifest.json",
                            ".skillsync-manifest.json", ".skillhold-staging",
                            ".skillsync-staging", ".skillhold-journals",
                            ".skillsync-journals") or
                    lowered.startswith((".skillhold-tmp-", ".skillsync-tmp-",
                                         ".skillhold-journal-", ".skillsync-journal-",
                                         ".skillhold-snapshot-", ".skillsync-snapshot-"))):
                return True
        return False

    def canonical_relative(relative):
        slash_path = relative.replace("\\", "/")
        segments = slash_path.split("/")
        canonical = []
        for raw_segment in segments:
            segment = unicodedata.normalize("NFC", raw_segment)
            if (not segment or segment in (".", "..") or segment.endswith((" ", ".")) or
                    ":" in segment or any(ord(character) < 32 or ord(character) == 127 or
                                          character in '<>"|?*' for character in segment)):
                raise ValueError(f"deployment path is not portable: {relative}")
            stem = segment.split(".", 1)[0].rstrip(" .")
            upper_stem = stem.upper()
            if upper_stem in reserved_device_names or (
                    len(stem) == 4 and stem[:3].upper() in ("COM", "LPT") and stem[3] in "¹²³"):
                raise ValueError(f"deployment path uses a reserved device name: {relative}")
            if len(segment.encode("utf-8", "strict")) > 255:
                raise ValueError(f"deployment path segment is too long: {relative}")
            canonical.append(segment)
        result = "/".join(canonical)
        if len(result.encode("utf-8", "strict")) > 4096:
            raise ValueError(f"deployment path is too long: {relative}")
        return result

    for directory, directories, files in os.walk(root, topdown=True, followlinks=False):
        directory_path = pathlib.Path(directory)
        kept_directories = []
        for name in directories:
            path = directory_path / name
            if path.is_symlink():
                raise ValueError("a deployment copy contains a symlink")
            relative = canonical_relative(path.relative_to(root).as_posix())
            if is_skillhold_metadata(relative):
                continue
            kept_directories.append(name)
        directories[:] = kept_directories
        for name in files:
            path = directory_path / name
            if path.is_symlink() or not path.is_file():
                raise ValueError("a deployment copy contains a non-regular file")
            relative = canonical_relative(path.relative_to(root).as_posix())
            if is_skillhold_metadata(relative):
                continue
            file_size = path.stat().st_size
            if file_size < 0 or file_size > 16 * 1024 * 1024:
                raise ValueError("a deployment copy contains an oversized file")
            data = path.read_bytes()
            regular_file_count += 1
            total_bytes += len(data)
            if regular_file_count > 2000 or total_bytes > 64 * 1024 * 1024:
                raise ValueError("a deployment copy contains too many files or bytes")
            rows.append({
                "relativePath": relative,
                "sha256": hashlib.sha256(data).hexdigest(),
                "sizeBytes": len(data),
                "isExecutable": bool(path.stat().st_mode & 0o111),
            })
    exact_paths = set()
    collision_keys = {}
    prefix_keys = {}
    for row in rows:
        relative = row["relativePath"]
        if relative in exact_paths:
            raise ValueError(f"deployment contains a duplicate path: {relative}")
        exact_paths.add(relative)
        collision_key = relative.upper()
        if collision_key in collision_keys and collision_keys[collision_key] != relative:
            raise ValueError(f"deployment contains colliding paths: {relative}")
        collision_keys[collision_key] = relative
        segments = relative.split("/")
        for index in range(len(segments)):
            prefix = "/".join(segments[:index + 1])
            prefix_key = prefix.upper()
            if prefix_key in prefix_keys and prefix_keys[prefix_key] != prefix:
                raise ValueError(f"deployment contains colliding path prefixes: {relative}")
            prefix_keys[prefix_key] = prefix
            if index + 1 < len(segments) and prefix in exact_paths:
                raise ValueError(f"deployment contains a file/directory collision: {relative}")
    rows.sort(key=lambda row: row["relativePath"].encode("utf-16-be", "surrogatepass"))
    encoded = json.dumps(rows, ensure_ascii=True, separators=(",", ":"), sort_keys=False).encode()
    return hashlib.sha256(encoded).hexdigest()

for entry in entries:
    if not isinstance(entry, dict):
        continue
    path_text = entry.get("path")
    source_text = entry.get("sourceDirectory")
    if not isinstance(path_text, str) or not os.path.isabs(path_text):
        print("preserved an unrecognized deployment path", file=sys.stderr)
        continue
    path = pathlib.Path(path_text)
    mode = entry.get("mode")
    # System.Text.Json serializes the enum as an integer in this registry.
    is_link = mode in (0, "link", "Link")
    is_copy = mode in (1, "copy", "Copy")
    if not safe_ancestors(path.parent) or path == pathlib.Path(path.anchor):
        print(f"preserved unsafe deployment path: {path}", file=sys.stderr)
        continue
    try:
        if is_link:
            if not path.is_symlink() or not isinstance(source_text, str):
                print(f"preserved unverified link: {path}", file=sys.stderr)
                continue
            if os.path.realpath(path) != os.path.abspath(source_text):
                print(f"preserved link whose target changed: {path}", file=sys.stderr)
                continue
            path.unlink()
            print(f"removed owned link: {path}")
        elif is_copy:
            marker = path / ".skillhold" / "deployment.json"
            if not path.is_dir() or path.is_symlink() or not marker.is_file() or marker.is_symlink():
                print(f"preserved unverified deployment copy: {path}", file=sys.stderr)
                continue
            marker_data = json.loads(marker.read_text(encoding="utf-8"))
            if not isinstance(marker_data, dict) or marker_data.get("token") != entry.get("token") or \
               str(marker_data.get("skillId", "")).lower() != str(entry.get("skillId", "")).lower() or \
               marker_data.get("targetId") != entry.get("targetId"):
                print(f"preserved deployment copy with a mismatched marker: {path}", file=sys.stderr)
                continue
            expected = entry.get("filesSha256")
            if not isinstance(expected, str) or files_fingerprint(path) != expected:
                print(f"preserved modified deployment copy: {path}", file=sys.stderr)
                continue
            shutil.rmtree(path)
            print(f"removed owned deployment copy: {path}")
        else:
            print(f"preserved deployment with unknown mode: {path}", file=sys.stderr)
    except Exception as exc:
        print(f"preserved deployment path {path}: {exc}", file=sys.stderr)
PY
}

assert_update_cleanup_safe() {
    [ "$MODE" = client ] || return 0
    require_command python3
    python3 - "$DATA_ROOT" <<'PYUPDATESTATE'
import json
import pathlib
import stat
import sys

try:
    data = pathlib.Path(sys.argv[1])
    state = data / "state"
    for directory in (data, state):
        try:
            mode = directory.lstat().st_mode
        except FileNotFoundError:
            raise SystemExit(0)
        if not stat.S_ISDIR(mode) or not mode & 0o444 or not mode & 0o111:
            raise ValueError("unsafe or unreadable state directory")
        # Listing must succeed before absence can authorize cleanup.
        list(directory.iterdir())
    request = state / "update-request.json"
    if request.exists() or request.is_symlink():
        raise ValueError("pending update request")
    journal = state / "update-journal.json"
    try:
        mode = journal.lstat().st_mode
    except FileNotFoundError:
        raise SystemExit(0)
    if not stat.S_ISREG(mode) or not mode & 0o444:
        raise ValueError("unsafe or unreadable update journal")
    if journal.stat().st_size > 1048576:
        raise ValueError("oversized update journal")
    value = json.loads(journal.read_text(encoding="utf-8"))
    if not isinstance(value, dict) or value.get("state") not in ("healthy", "failed", "rolled-back"):
        raise ValueError("pending or invalid update journal")
except (OSError, ValueError, UnicodeError):
    raise SystemExit("Update recovery is pending or state cannot be read safely. Resume or repair the update before uninstalling; registration, configuration and binaries were retained.")
PYUPDATESTATE
}

remove_owned_unit() {
    recovery_unit=
    if [ "$MODE" = client ]; then
        recovery_unit=$SYSTEMD_USER_DIR/skillhold-updater.service
        if [ -e "$recovery_unit" ] || [ -L "$recovery_unit" ]; then
            [ ! -L "$recovery_unit" ] && head -n 1 "$recovery_unit" | grep -Fqx '# Managed by Skillhold installer v1' || die "unowned updater unit exists; registration retained"
            grep -Fqx "ExecStart=$(systemd_quote "$INSTALL_ROOT/updater/Skillhold.Updater") --config-root $(systemd_quote "$CONFIG_ROOT")" "$recovery_unit" || die "updater unit points elsewhere; registration retained"
            if systemd_available; then
                systemctl_scope stop skillhold-updater.service || die "could not stop updater recovery"
            elif [ "$NO_SYSTEMD" -ne 1 ]; then
                die "cannot verify updater stopped; registration retained"
            fi
        fi
    fi
    [ -e "$UNIT_PATH" ] || [ -L "$UNIT_PATH" ] || return 0
    if [ -L "$UNIT_PATH" ] || [ ! -f "$UNIT_PATH" ] || ! head -n 1 "$UNIT_PATH" | grep -Fqx '# Managed by Skillhold installer v1'; then
        warn "preserved an unowned user unit at $UNIT_PATH"
        return 0
    fi
    if [ "$MODE" = client ]; then
        if ! grep -Fqx "$(client_unit_exec_line)" "$UNIT_PATH"; then
            warn "preserved a Skillhold-marked unit that points to another client installation: $UNIT_PATH"
            return 0
        fi
    elif ! grep -Fqx "$(server_unit_working_directory_line)" "$UNIT_PATH" ||
        ! grep -Fqx "$(server_unit_environment_file_line)" "$UNIT_PATH" ||
        ! grep -Fqx "$(server_unit_exec_line)" "$UNIT_PATH"; then
        warn "preserved a Skillhold-marked unit that points to another server installation: $UNIT_PATH"
        return 0
    fi
    if systemd_available; then
        systemctl_scope stop "$UNIT_NAME" >/dev/null 2>&1 ||
            die "could not stop $UNIT_NAME; lifecycle registration and binaries were retained"
    elif [ "$NO_SYSTEMD" -ne 1 ]; then
        die "systemd $SYSTEMD_SCOPE manager is unavailable; cannot verify $UNIT_NAME stopped; lifecycle registration and binaries were retained"
    fi
    # The agent can launch recovery while its stop is pending. Stop the helper
    # again after the agent, then inspect durable state before disabling either.
    if [ "$MODE" = client ]; then
        if [ -n "$recovery_unit" ] && [ -f "$recovery_unit" ] && systemd_available; then
            systemctl_scope stop skillhold-updater.service || die "could not stop updater recovery"
        fi
        assert_update_cleanup_safe
    fi
    if systemd_available; then
        systemctl_scope disable "$UNIT_NAME" >/dev/null 2>&1 ||
            die "could not disable $UNIT_NAME; lifecycle registration and binaries were retained"
    fi
    if [ -n "$recovery_unit" ] && [ -f "$recovery_unit" ]; then
        if systemd_available; then
            systemctl_scope disable skillhold-updater.service || die "could not disable updater recovery"
        fi
        rm -f "$recovery_unit"
        rm -f "$CONFIG_ROOT/update-config.json"
    fi
    rm -f "$UNIT_PATH"
    if systemd_available; then
        systemctl_scope daemon-reload >/dev/null 2>&1 || true
    fi
}

remove_install_root() {
    target_root=$1
    [ -d "$target_root" ] || return 0
    marker=$target_root/.skillhold-install-root
    if [ ! -f "$marker" ] || ! grep -Fqx "component=$COMPONENT" "$marker"; then
        warn "preserved unowned install root: $target_root"
        return 0
    fi
    {
        release_tree_python
        cat <<'PY'
import re
import shutil
import sys

root = pathlib.Path(os.path.abspath(sys.argv[1]))
component = sys.argv[2]
allowed = {".skillhold-install-root", "current", "releases", "bin", "install-context.json"}
if root.is_symlink() or root == pathlib.Path(root.anchor):
    print(f"preserved unsafe install root: {root}", file=sys.stderr)
    raise SystemExit(0)

def verify_release(release):
    if release.is_symlink() or not release.is_dir():
        return False, "release is not a real directory"
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", release.name):
        return False, "release directory name is not a version"
    marker = release / ".skillhold-release"
    manifest = release / "metadata" / "release.json"
    tree_file = release / "metadata" / "tree.sha256"
    if any(path.is_symlink() or not path.is_file() for path in (marker, manifest, tree_file)):
        return False, "release metadata is not made of regular files"
    try:
        marker_lines = marker.read_text(encoding="utf-8").splitlines()
        fields = {}
        for line in marker_lines:
            key, separator, value = line.partition("=")
            if not separator or key in fields:
                return False, "release marker is malformed"
            fields[key] = value
        if set(fields) != {"version", "artifactSha256", "manifestSha256", "treeSha256", "component"}:
            return False, "release marker has unexpected fields"
        if fields["version"] != release.name or fields["component"] != component:
            return False, "release marker ownership does not match"
        for key in ("artifactSha256", "manifestSha256", "treeSha256"):
            if not re.fullmatch(r"[a-f0-9]{64}", fields[key]):
                return False, f"release marker {key} is invalid"
        if hashlib.sha256(manifest.read_bytes()).hexdigest() != fields["manifestSha256"]:
            return False, "release manifest hash changed"
        computed = release_tree_hash(release)
        if tree_file.read_bytes() != (computed + "\n").encode("ascii"):
            return False, "release tree hash changed"
        if computed != fields["treeSha256"]:
            return False, "release marker tree hash changed"
    except (OSError, UnicodeError, ValueError) as exc:
        return False, str(exc)
    return True, "verified"

def remove_verified_releases(releases):
    if releases.is_symlink() or not releases.is_dir():
        print(f"preserved unsafe releases directory: {releases}", file=sys.stderr)
        return
    for release in list(releases.iterdir()):
        verified, reason = verify_release(release)
        if verified:
            try:
                shutil.rmtree(release)
            except OSError as exc:
                print(f"preserved verified release {release}: {exc}", file=sys.stderr)
        else:
            print(f"preserved unverified release {release}: {reason}", file=sys.stderr)
    try:
        releases.rmdir()
    except OSError:
        pass

# Validate and remove the active link before removing any release directory it
# references.  Directory iteration order is filesystem-dependent.
current = root / "current"
if current.exists() or current.is_symlink():
    try:
        if not current.is_symlink():
            print(f"preserved non-symlink active release: {current}", file=sys.stderr)
        else:
            releases = root / "releases"
            target = pathlib.Path(os.path.realpath(current))
            try:
                relative = target.relative_to(releases)
            except ValueError:
                print(f"preserved active release link outside owned releases: {current}", file=sys.stderr)
            else:
                if len(relative.parts) != 1:
                    print(f"preserved active release link with an unsafe target: {current}", file=sys.stderr)
                else:
                    verified, reason = verify_release(target)
                    if not verified:
                        print(f"preserved active release link {current}: {reason}", file=sys.stderr)
                    else:
                        current.unlink()
    except OSError as exc:
        print(f"preserved installer entry {current}: {exc}", file=sys.stderr)

for child in list(root.iterdir()):
    if child.name == "current":
        continue
    if child.name not in allowed:
        print(f"preserved unknown installer entry: {child}", file=sys.stderr)
        continue
    try:
        if child.name == "releases":
            remove_verified_releases(child)
        elif child.name == "install-context.json":
            continue
        elif child.name == "bin":
            if child.is_dir() and not child.is_symlink():
                wrapper_name = "skillhold-agent" if component == "client" else "skillhold-server"
                binary_name = "Skillhold.Agent" if component == "client" else "Skillhold.Server"
                expected_wrapper = "../current/bin/" + binary_name
                for item in child.iterdir():
                    if item.name == wrapper_name and item.is_symlink() and os.readlink(item) == expected_wrapper:
                        item.unlink()
                    elif item.is_file() and not item.is_symlink() and item.name == "skillhold-install":
                        content = item.read_bytes()
                        if content.startswith(b"#!/bin/sh\n") and b"Skillhold hosted Linux bootstrap" in content[:4096]:
                            item.unlink()
                        else:
                            print(f"preserved unknown installer binary: {item}", file=sys.stderr)
                    else:
                        print(f"preserved unknown installer binary: {item}", file=sys.stderr)
                try:
                    child.rmdir()
                except OSError:
                    pass
            else:
                print(f"preserved unsafe installer bin directory: {child}", file=sys.stderr)
    except OSError as exc:
        print(f"preserved installer entry {child}: {exc}", file=sys.stderr)

marker = root / ".skillhold-install-root"
try:
    remaining = list(root.iterdir())
except OSError as exc:
    print(f"preserved install root {root}: {exc}", file=sys.stderr)
else:
    context = root / 'install-context.json'
    if set(remaining) <= {marker, context} and marker.is_file() and not marker.is_symlink():
        try:
            if context.is_file() and not context.is_symlink(): context.unlink()
            marker.unlink()
            root.rmdir()
        except OSError as exc:
            print(f"preserved empty install root {root}: {exc}", file=sys.stderr)
    else:
        try:
            root.rmdir()
        except OSError:
            pass
PY
    } | python3 - "$target_root" "$COMPONENT"
}

user_bin_link=$HOME/.local/bin
remove_owned_command_link() {
    link_name=$1
    expected=$2
    link=$user_bin_link/$link_name
    if [ -L "$link" ] && [ "$(readlink "$link")" = "$expected" ]; then
        rm -f "$link"
    elif [ -e "$link" ] || [ -L "$link" ]; then
        warn "preserved an unowned command at $link"
    fi
}

service_state() {
    if systemd_available; then
        systemctl_scope is-active "$UNIT_NAME" 2>/dev/null || true
    else
        printf '%s\n' unavailable
    fi
}

prepare_temp() {
    require_command mktemp
    TMP_DIR=$(mktemp -d "${TMPDIR:-/tmp}/skillhold-install.XXXXXX") || die "could not create a private temporary directory"
    chmod 700 "$TMP_DIR"
    trap cleanup_install EXIT HUP INT TERM
}

configure_server_environment() {
    SERVER_ENV_FILE=$SERVER_CONFIG_ROOT/server.env
    SERVER_DATA_PATH=$SERVER_DATA_ROOT/data
    SERVER_DATABASE_PATH=$SERVER_DATA_PATH/authority.sqlite3
    SERVER_LIBRARY_STORE=$SERVER_DATA_PATH/library-store
    ensure_private_dir "$SERVER_CONFIG_ROOT"
    ensure_private_dir "$SERVER_DATA_ROOT"
    ensure_private_dir "$SERVER_DATA_PATH"
    ensure_private_dir "$SERVER_DATA_PATH/backups"
    [ ! -L "$SERVER_ENV_FILE" ] || die "server environment path is a symbolic link: $SERVER_ENV_FILE"
    if [ -f "$SERVER_ENV_FILE" ] && [ -z "$HTTPS_URL" ] && [ -z "$TLS_PFX" ] && [ -z "$TLS_PASSWORD_FILE" ] &&
        [ -z "$BOOTSTRAP_SECRET_FILE" ] && [ "$BOOTSTRAP_SECRET_STDIN" -eq 0 ]; then
        # Preserve the exact private environment on an idempotent reinstall.
        chmod 600 "$SERVER_ENV_FILE"
        return 0
    fi
    if [ -f "$SERVER_ENV_FILE" ] && [ -z "$HTTPS_URL" ]; then
        HTTPS_URL=$(read_server_env_value "$SERVER_ENV_FILE" ASPNETCORE_URLS)
    fi
    if [ -f "$SERVER_ENV_FILE" ] && [ -z "$TLS_PFX" ]; then
        TLS_PFX=$(read_server_env_value "$SERVER_ENV_FILE" Kestrel__Certificates__Default__Path)
    fi
    if [ -z "$HTTPS_URL" ]; then
        die "server bootstrap requires --https-url on a fresh install"
    fi
    case $HTTPS_URL in https://*) ;; *) die "--https-url must use HTTPS" ;; esac
    case $HTTPS_URL in *'?'*|*'#'*|*'@'*) die "--https-url must not contain query, fragment or user-info" ;; esac
    server_host=$(python3 - "$HTTPS_URL" <<'PY'
import sys
from urllib.parse import urlparse
parsed = urlparse(sys.argv[1])
if parsed.scheme != "https" or not parsed.hostname:
    raise SystemExit("invalid HTTPS URL")
print(parsed.hostname)
PY
    ) || die "--https-url is invalid"
    if [ -z "$TLS_PFX" ]; then
        die "server bootstrap requires --tls-pfx (use a separately configured HTTPS reverse proxy if native TLS is not desired)"
    fi
    TLS_PFX=$(absolute_path "$TLS_PFX")
    [ -f "$TLS_PFX" ] || die "TLS PKCS#12 file is not a regular file"
    TLS_DEST=$SERVER_CONFIG_ROOT/skillhold-server.pfx
    [ ! -L "$TLS_DEST" ] || die "TLS destination is a symbolic link: $TLS_DEST"
    if [ "$TLS_PFX" != "$TLS_DEST" ]; then
        cp "$TLS_PFX" "$TLS_DEST"
    fi
    chmod 600 "$TLS_DEST"
    TLS_PASSWORD=
    BOOTSTRAP_SECRET=
    if [ -n "$TLS_PASSWORD_FILE" ]; then
        TLS_PASSWORD=$(read_single_line_value "$TLS_PASSWORD_FILE") || die "TLS password file is invalid"
    elif [ -f "$SERVER_ENV_FILE" ]; then
        TLS_PASSWORD=$(read_server_env_value "$SERVER_ENV_FILE" Kestrel__Certificates__Default__Password)
    fi
    if [ -n "$BOOTSTRAP_SECRET_FILE" ]; then
        BOOTSTRAP_SECRET=$(read_single_line_secret "$BOOTSTRAP_SECRET_FILE") || die "bootstrap secret file is invalid"
    elif [ "$BOOTSTRAP_SECRET_STDIN" -eq 1 ]; then
        info "reading the owner bootstrap secret from stdin; input is not echoed"
        IFS= read -r BOOTSTRAP_SECRET || true
        validate_secret "$BOOTSTRAP_SECRET"
    elif [ -f "$SERVER_ENV_FILE" ]; then
        BOOTSTRAP_SECRET=$(python3 - "$SERVER_ENV_FILE" <<'PY'
import pathlib
import shlex
import sys
for line in pathlib.Path(sys.argv[1]).read_text(encoding="utf-8").splitlines():
    if line.startswith("Authority__BootstrapSecret="):
        value = line.split("=", 1)[1]
        parsed = shlex.split(value)
        if parsed:
            print(parsed[0], end="")
        break
PY
        ) || die "existing server bootstrap secret could not be read safely"
        if [ -n "$BOOTSTRAP_SECRET" ]; then
            validate_secret "$BOOTSTRAP_SECRET"
        fi
    else
        die "server bootstrap requires --bootstrap-secret-file or --bootstrap-secret-stdin"
    fi
    if [ -z "$BOOTSTRAP_SECRET" ] && [ ! -f "$SERVER_ENV_FILE" ]; then
        die "server bootstrap requires --bootstrap-secret-file or --bootstrap-secret-stdin"
    fi
    if [ -n "$BOOTSTRAP_SECRET" ]; then
        validate_secret "$BOOTSTRAP_SECRET"
    fi
    server_env_tmp=$TMP_DIR/server.env
    {
        printf 'ASPNETCORE_ENVIRONMENT=Production\n'
        printf 'ASPNETCORE_URLS=%s\n' "$(env_quote "$HTTPS_URL")"
        printf 'AllowedHosts=%s\n' "$(env_quote "$server_host")"
        printf 'Authority__DatabasePath=%s\n' "$(env_quote "$SERVER_DATABASE_PATH")"
        if [ -n "$BOOTSTRAP_SECRET" ]; then
            printf 'Authority__BootstrapSecret=%s\n' "$(env_quote "$BOOTSTRAP_SECRET")"
        fi
        printf 'Library__StoreRoot=%s\n' "$(env_quote "$SERVER_LIBRARY_STORE")"
        printf 'Kestrel__Certificates__Default__Path=%s\n' "$(env_quote "$TLS_DEST")"
        printf 'Kestrel__Certificates__Default__Password=%s\n' "$(env_quote "$TLS_PASSWORD")"
    } > "$server_env_tmp"
    chmod 600 "$server_env_tmp"
    mv "$server_env_tmp" "$SERVER_ENV_FILE"
}

install_from_origin() {
    check_linux_x64
    require_install_commands
    validate_origin
    validate_requested_version
    # Refuse before writing install state so a fresh foreground retry stays safe.
    if [ "$MODE" = client ] && [ "$NO_SYSTEMD" -eq 0 ] &&
        [ ! -e "$INSTALL_ROOT/.skillhold-install-root" ] && [ ! -L "$INSTALL_ROOT/.skillhold-install-root" ] &&
        [ ! -e "$CONTEXT_PATH" ] && [ ! -L "$CONTEXT_PATH" ] &&
        [ ! -e "$CONFIG_ROOT/device.json" ] && [ ! -L "$CONFIG_ROOT/device.json" ] &&
        [ ! -e "$UNIT_PATH" ] && [ ! -L "$UNIT_PATH" ] &&
        [ ! -e "$SYSTEMD_USER_DIR/skillhold-updater.service" ] && [ ! -L "$SYSTEMD_USER_DIR/skillhold-updater.service" ] &&
        python3 - "$INSTALL_ROOT" <<'PYFRESH'
import pathlib, sys
root = pathlib.Path(sys.argv[1])
# Only an absent or genuinely empty root is fresh. Never adopt unowned contents.
try:
    fresh = not root.is_symlink() and (not root.exists() or (root.is_dir() and not any(root.iterdir())))
except OSError:
    fresh = False
raise SystemExit(0 if fresh else 1)
PYFRESH
    then
        systemd_available || die "systemd $SYSTEMD_SCOPE manager is unavailable; no install state has been written. Retry with --no-systemd for foreground operation."
    fi
    prepare_temp
    resolve_public_key
    manifest_file=$TMP_DIR/release.json
    signature_file=$TMP_DIR/release.sig
    signature_binary=$TMP_DIR/release.sig.bin
    release_base=$ORIGIN
    if [ "$ORIGIN" = "$GITHUB_ORIGIN" ]; then
        release_base=$ORIGIN/v$RELEASE_VERSION
    elif [ -n "$RELEASE_VERSION" ]; then
        release_base=$ORIGIN/$RELEASE_VERSION
    fi
    info "downloading and verifying the signed release manifest"
    fetch_https "$release_base/release.json" "$manifest_file" 65536 || die "could not download release.json"
    fetch_https "$release_base/release.sig" "$signature_file" 65536 || die "could not download release.sig"
    verify_manifest_signature "$manifest_file" "$signature_file" "$signature_binary"
    manifest_hash=$(sha256sum "$manifest_file" | awk '{print $1}')
    artifact_selection=$TMP_DIR/artifact-selection
    validate_manifest "$manifest_file" "$artifact_selection" || die "signed release manifest is invalid"
    if [ "$DEVELOPMENT" -eq 1 ] && [ "$MODE" = client ] &&
        python3 - "$manifest_file" <<'PYDEVELOPMENT'
import json, sys
raise SystemExit(0 if json.load(open(sys.argv[1]))["trust"] == "development" else 1)
PYDEVELOPMENT
    then
        DEVELOPMENT_REFRESH=1
    fi
    version=$(sed -n '1p' "$artifact_selection")
    IFS='	' read -r artifact_file artifact_hash artifact_size <<EOF
$(sed -n '2p' "$artifact_selection")
EOF
    artifact_path=$TMP_DIR/$artifact_file
    info "downloading Skillhold $COMPONENT $version"
    fetch_https "$release_base/$artifact_file" "$artifact_path" 1073741824 || die "could not download release artifact"
    verify_artifact "$artifact_path" "$artifact_hash" "$artifact_size"
    if [ "$MODE" = server ]; then
        target_root=$SERVER_INSTALL_ROOT
    else
        target_root=$INSTALL_ROOT
    fi
    check_active_release "$target_root" "$version" || die "the active release cannot be changed safely"
    if [ "$MODE" = server ]; then
        configure_server_environment
    else
        ensure_private_dir "$CONFIG_ROOT"
        ensure_private_dir "$DATA_ROOT"
    fi
    install_release_tree "$target_root" "$version" "$artifact_path" "$artifact_hash" "$manifest_file" "$manifest_hash"
    if [ "$MODE" = server ]; then
        SERVER_CURRENT_LINK=$target_root/current
        copy_lifecycle_helper "$target_root"
        write_unit server
    else
        CURRENT_LINK=$target_root/current
        copy_lifecycle_helper "$target_root"
        write_unit client
        if [ -f "$CURRENT_LINK/bin/updater/Skillhold.Updater" ] && [ "$NO_SYSTEMD" -eq 0 ]; then
            ensure_private_dir "$DATA_ROOT/state"
            # A running agent may be replacing the updater at this moment.
            if [ "$REFRESH_LOCKED" -eq 0 ]; then
                require_command flock
                assert_no_symlink_ancestors "$DATA_ROOT/state/updater.lock"
                exec 8>>"$DATA_ROOT/state/updater.lock"
                flock -w 60 8 || die "the updater is still running; try again in a few minutes"
            fi
            ensure_private_dir "$target_root/updater"
            assert_update_cleanup_safe
            cp -R "$CURRENT_LINK/bin/updater/." "$target_root/updater/"
            chmod u+x "$target_root/updater/Skillhold.Updater"
            [ "$REFRESH_LOCKED" -eq 1 ] || exec 8>&-
            cp "$PUBLIC_KEY_FILE" "$CONFIG_ROOT/release-public-key.pem"
            chmod 600 "$CONFIG_ROOT/release-public-key.pem"
            python3 - "$target_root" "$CONFIG_ROOT" "$DATA_ROOT" "$ORIGIN" "$version" "$UNIT_PATH" "$SYSTEMD_SCOPE" "$ACCOUNT_HOME" <<'PYUPDATE'
import json, pathlib, sys
root, config, data, origin, version, unit, scope, home = sys.argv[1:]
value = dict(installRoot=root, configRoot=config, dataRoot=data, stateRoot=str(pathlib.Path(data) / 'state'),
             releaseOrigin=origin, publicKeyPath=str(pathlib.Path(config) / 'release-public-key.pem'),
             helperPath=str(pathlib.Path(root) / 'updater' / 'Skillhold.Updater'), currentVersion=version,
             lifecycle='systemd-' + scope, accountHome=home if scope == 'system' else None, unitPath=unit, fixtureMode=False, healthTimeoutSeconds=60)
path = pathlib.Path(config) / 'update-config.json'
path.write_text(json.dumps(value))
path.chmod(0o600)
PYUPDATE
            write_unit updater
        fi
    fi
    write_install_context
    request_linger
    if [ "$PAIR_AFTER_INSTALL" -eq 1 ]; then
        [ "$MODE" = client ] || die "--pair applies only to a client install"
        pair_client
    fi
    if [ "$REFRESH_LOCKED" -eq 1 ]; then
        exec 9>&-
        exec 8>&-
        REFRESH_LOCKED=0
    fi
    reload_and_register_unit
    if [ "$MODE" = client ] && [ -f "$SYSTEMD_USER_DIR/skillhold-updater.service" ] && [ "$NO_START" -eq 0 ] && systemd_available; then
        systemctl_scope enable skillhold-updater.service || die "could not enable update recovery"
    fi
    if [ "$MODE" = client ]; then
        info "client installed at $target_root; config and data were preserved"
        info "pair with: $ACTIVE_BINARY pair --server https://your-server.example"
    else
        info "server installed at $target_root"
        info "complete account setup at $HTTPS_URL, then remove Authority__BootstrapSecret from $SERVER_ENV_FILE and restart $UNIT_NAME"
        info "server data and backups are under $SERVER_DATA_ROOT/data"
    fi
    finish_development_refresh
}

pair_client() {
    [ "$MODE" = client ] || die "pair is available only for client installations"
    [ -n "$SERVER_URL" ] || die "pair requires --server https://..."
    case $SERVER_URL in
        https://*) ;;
        http://*) [ "$DEVELOPMENT" -eq 1 ] && [ "$ALLOW_HTTP" -eq 1 ] || die "HTTP pairing requires --development --allow-http" ;;
        *) die "--server must be an absolute HTTP or HTTPS URL" ;;
    esac
    [ -x "$ACTIVE_BINARY" ] || die "installed Skillhold agent is missing"
    if [ -n "$DEVICE_NAME" ]; then
        if [ "$ALLOW_HTTP" -eq 1 ]; then
            env PATH="$INSTALLATION_PATH" "$ACTIVE_BINARY" pair --server "$SERVER_URL" --name "$DEVICE_NAME" --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT" --allow-http
        else
            env PATH="$INSTALLATION_PATH" "$ACTIVE_BINARY" pair --server "$SERVER_URL" --name "$DEVICE_NAME" --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT"
        fi
    elif [ "$ALLOW_HTTP" -eq 1 ]; then
        env PATH="$INSTALLATION_PATH" "$ACTIVE_BINARY" pair --server "$SERVER_URL" --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT" --allow-http
    else
        env PATH="$INSTALLATION_PATH" "$ACTIVE_BINARY" pair --server "$SERVER_URL" --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT"
    fi
}

active_layout() {
    if [ "$MODE" = server ]; then
        target_root=$SERVER_INSTALL_ROOT
        binary_name=Skillhold.Server
    else
        target_root=$INSTALL_ROOT
        binary_name=Skillhold.Agent
    fi
    ACTIVE_LAYOUT_ROOT=$target_root
    ACTIVE_LAYOUT_LINK=$target_root/current
    ACTIVE_LAYOUT_BINARY=$ACTIVE_LAYOUT_LINK/bin/$binary_name
    ACTIVE_BINARY=$ACTIVE_LAYOUT_BINARY
    [ -d "$target_root" ] || die "Skillhold is not installed at $target_root"
    [ -f "$target_root/.skillhold-install-root" ] &&
        [ ! -L "$target_root/.skillhold-install-root" ] &&
        grep -Fqx "component=$COMPONENT" "$target_root/.skillhold-install-root" ||
        die "install root is not marked as Skillhold-owned"
    [ -L "$ACTIVE_LAYOUT_LINK" ] || die "active release symlink is missing or unsafe"
    python3 - "$ACTIVE_LAYOUT_LINK" "$target_root/releases" "$COMPONENT" <<'PYLAYOUT'
import os
import pathlib
import sys

current, releases, component = sys.argv[1:]
release_root = pathlib.Path(releases)
if release_root.is_symlink() or not release_root.is_dir():
    raise SystemExit("owned releases directory is missing or unsafe")
target = pathlib.Path(os.path.realpath(current))
try:
    relative = target.relative_to(release_root.resolve(strict=True))
except ValueError:
    raise SystemExit("active release symlink points outside the owned releases directory")
if len(relative.parts) != 1:
    raise SystemExit("active release symlink does not point to one version directory")
entry = release_root / relative.name
if entry.is_symlink() or not entry.is_dir():
    raise SystemExit("active release target is not a real owned release directory")
marker = target / ".skillhold-release"
if marker.is_symlink() or not marker.is_file():
    raise SystemExit("active release ownership marker is missing or unsafe")
lines = marker.read_text(encoding="utf-8").splitlines()
if f"component={component}" not in lines or f"version={relative.name}" not in lines:
    raise SystemExit("active release ownership marker does not match this installation")
PYLAYOUT
    [ -x "$ACTIVE_LAYOUT_BINARY" ] || die "active Skillhold executable is missing"
}

run_agent_status() {
    [ "$MODE" = client ] || return 0
    if [ -f "$CONFIG_ROOT/device.json" ]; then
        env PATH="$INSTALLATION_PATH" "$ACTIVE_LAYOUT_BINARY" status --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT" || true
    else
        printf '%s\n' 'Enrollment: unpaired'
    fi
}

run_agent_diagnostics() {
    [ "$MODE" = client ] || return 0
    if [ -f "$CONFIG_ROOT/device.json" ]; then
        env PATH="$INSTALLATION_PATH" "$ACTIVE_LAYOUT_BINARY" diagnostics --config-root "$CONFIG_ROOT" --data-root "$DATA_ROOT"
    else
        printf '%s\n' 'Configuration: missing enrollment'
        return 2
    fi
}

do_status() {
    active_layout
    printf 'Component: %s\n' "$COMPONENT"
    printf 'Install root: %s\n' "$ACTIVE_LAYOUT_ROOT"
    printf 'Active executable: %s\n' "$ACTIVE_LAYOUT_BINARY"
    printf 'Lifecycle: %s\n' "$SYSTEMD_SCOPE"
    printf 'Unit: %s\n' "$UNIT_PATH"
    if [ "$SYSTEMD_SCOPE" = none ]; then printf '%s\n' 'Startup: foreground operation required'; fi
    printf 'Service: %s\n' "$(service_state)"
    if [ "$MODE" = client ]; then
        printf 'Config root: %s\n' "$CONFIG_ROOT"
        printf 'Data root: %s\n' "$DATA_ROOT"
        run_agent_status
    else
        printf 'Server config: %s\n' "$SERVER_CONFIG_ROOT"
        printf 'Server data: %s\n' "$SERVER_DATA_ROOT"
    fi
}

do_diagnostics() {
    active_layout
    [ -f "$UNIT_PATH" ] || die "user unit is missing; run repair"
    head -n 1 "$UNIT_PATH" | grep -Fqx '# Managed by Skillhold installer v1' || die "user unit is not Skillhold-owned"
    if [ "$MODE" = client ]; then
        run_agent_diagnostics
    else
        [ -f "$SERVER_CONFIG_ROOT/server.env" ] || die "server environment is missing"
        [ -d "$SERVER_DATA_ROOT/data" ] || die "server data directory is missing"
        printf '%s\n' 'Configuration: present (bootstrap secret is not displayed)'
        printf '%s\n' 'TLS: configured through the private server environment'
        printf '%s\n' "Data root: $SERVER_DATA_ROOT/data"
    fi
}

do_repair() {
    prepare_temp
    active_layout
    active_release=$(readlink -f "$ACTIVE_LAYOUT_LINK")
    tree_file=$active_release/metadata/tree.sha256
    [ -f "$tree_file" ] && [ ! -L "$tree_file" ] || die "active release fingerprint is missing or unsafe"
    tree_hash=$(release_tree_hash "$active_release") || die "active release fingerprint could not be verified"
    [ "$(cat "$tree_file")" = "$tree_hash" ] &&
        grep -Fqx "treeSha256=$tree_hash" "$active_release/.skillhold-release" ||
        die "active release contents changed; lifecycle registration was retained"
    if [ "$MODE" = client ]; then
        CURRENT_LINK=$ACTIVE_LAYOUT_LINK
        write_unit client
    else
        SERVER_CURRENT_LINK=$ACTIVE_LAYOUT_LINK
        SERVER_ENV_FILE=$SERVER_CONFIG_ROOT/server.env
        [ -f "$SERVER_ENV_FILE" ] || die "server environment is missing"
        write_unit server
    fi
    if [ "$MODE" = client ] && [ -f "$INSTALL_ROOT/updater/Skillhold.Updater" ] && [ "$NO_SYSTEMD" -eq 0 ]; then
        write_unit updater
    fi
    reload_and_register_unit
    if [ "$MODE" = client ] && [ -f "$SYSTEMD_USER_DIR/skillhold-updater.service" ] && [ "$NO_START" -eq 0 ] && systemd_available; then
        systemctl_scope enable --now skillhold-updater.service || die "could not restore update recovery"
    fi
    info "repaired the $UNIT_NAME registration; configuration, state and skills were not changed"
}

do_service_action() {
    action=$1
    if ! systemd_available; then
        die "systemd $SYSTEMD_SCOPE manager is unavailable; cannot perform '$action'"
    fi
    systemctl_scope "$action" "$UNIT_NAME"
}

do_uninstall() {
    assert_update_cleanup_safe
    active_layout || true
    remove_owned_unit
    assert_update_cleanup_safe
    if [ "$MODE" = client ]; then
        remove_owned_deployments "$DATA_ROOT/state"
    fi
    if [ "$MODE" = client ]; then
        remove_owned_command_link skillhold-agent "$INSTALL_ROOT/bin/skillhold-agent"
        remove_install_root "$INSTALL_ROOT"
        info "client binaries and lifecycle registration were removed; config, state, outbox and skill data were retained"
    else
        remove_owned_command_link skillhold-server "$SERVER_INSTALL_ROOT/bin/skillhold-server"
        remove_install_root "$SERVER_INSTALL_ROOT"
        info "server binaries and lifecycle registration were removed; server config, database and skill data were retained"
    fi
}

case $COMMAND in
    install)
        install_from_origin
        ;;
    pair)
        active_layout
        prepare_temp
        pair_client
        reload_and_register_unit
        ;;
    status)
        do_status
        ;;
    diagnostics)
        do_diagnostics
        ;;
    repair)
        do_repair
        ;;
    start|stop|restart)
        do_service_action "$COMMAND"
        ;;
    uninstall)
        do_uninstall
        ;;
    *)
        die "unsupported command: $COMMAND"
        ;;
esac
