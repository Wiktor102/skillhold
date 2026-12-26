#!/bin/sh
# Pure validation checks use only synthetic manifests and disposable paths.
set -eu
ROOT=$(mktemp -d "${TMPDIR:-/tmp}/skillhold-development-guards.XXXXXX")
trap 'rm -rf "$ROOT"' EXIT HUP INT TERM
INSTALLER=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd -P)/install/install.sh
python3 - "$INSTALLER" "$ROOT" <<'PY'
import json
import pathlib
import re
import sys
source = pathlib.Path(sys.argv[1]).read_text()
root = pathlib.Path(sys.argv[2])
names = ['die', 'warn', 'validate_manifest', 'reload_and_register_unit']
(root / 'functions.sh').write_text('\n'.join(re.search(r'^' + name + r'\(\) \{\n.*?^\}$', source, re.M | re.S)[0] for name in names))
manifest = dict(schemaVersion=1, version='0.7.0-dev.abcdef0', publishedAt='2026-10-11T00:00:00Z', protocol=dict(minimum=1, maximum=1), trust='production', artifacts=[dict(component='client',platform='linux',architecture='x64',fileName='synthetic.tar.gz',sha256='0'*64,sizeBytes=1)])
(root / 'production-dev-version.json').write_text(json.dumps(manifest))
manifest['trust'] = 'development'
(root / 'development-dev-version.json').write_text(json.dumps(manifest))
manifest['version'] = '0.7.0'
(root / 'development-trust.json').write_text(json.dumps(manifest))
PY
ROOT="$ROOT" sh -eu <<'SH'
. "$ROOT/functions.sh"
MODE=client
RELEASE_VERSION=
DEVELOPMENT=0
for manifest in "$ROOT/production-dev-version.json" "$ROOT/development-dev-version.json" "$ROOT/development-trust.json"; do
    if validate_manifest "$manifest" "$ROOT/output" >/dev/null 2>"$ROOT/error"; then
        die "production accepted development manifest: $manifest"
    fi
done
DEVELOPMENT=1
# Production trust never covers a development version, even with the development opt-in.
if validate_manifest "$ROOT/production-dev-version.json" "$ROOT/output" >/dev/null 2>"$ROOT/error"; then
    die "production trust was accepted for a development version"
fi
validate_manifest "$ROOT/development-dev-version.json" "$ROOT/output"
validate_manifest "$ROOT/development-trust.json" "$ROOT/output"
systemd_available() { return 1; }
SYSTEMD_SCOPE=user
UNIT_PATH=$ROOT/skillhold-agent.service
ACTIVE_BINARY=$ROOT/Skillhold.Agent
CONFIG_ROOT=$ROOT/config
DATA_ROOT=$ROOT/data
NO_SYSTEMD=0
if (reload_and_register_unit) >/dev/null 2>"$ROOT/error"; then
    die "missing user manager was reported as successful registration"
fi
grep -F 'background operation was not registered' "$ROOT/error" >/dev/null
NO_SYSTEMD=1
reload_and_register_unit >/dev/null 2>"$ROOT/error"
SH
printf '%s\n' 'development installer guards passed'
