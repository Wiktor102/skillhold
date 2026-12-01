# Host Skillhold with Docker Compose

Use a Linux x64 host with Docker Engine and the Docker Compose plugin. The
server image contains the production ASP.NET API and built dashboard. Building
and running it through Docker requires no Node, pnpm or .NET installation on the
host. Use the same HTTPS address for the browser and every companion.

## Prepare the deployment

Use a reviewed source checkout for the Compose files and the offline backup
tool. Stage 11 builds a local image. Registry publication is part of Stage 12.
Run the following from the checkout, using an operator directory outside it.

```sh
export SKILLHOLD_SOURCE_DIR="$PWD"
image=$("$SKILLHOLD_SOURCE_DIR/scripts/build-server-image.sh")
docker image inspect "$image" --format '{{.Id}}'
umask 077
mkdir -p "$HOME/skillhold-host/tls"
cp deploy/compose.yaml deploy/compose.setup.yaml "$HOME/skillhold-host/"
cd "$HOME/skillhold-host"
```

Record the image tag, image ID and source commit. The build script derives the
tag from `VERSION` and the source revision. If you rebuild a dirty checkout,
record the image ID for each build because different edits can share a tag.
On a separate deployment host, first load the reviewed image with
`docker image load -i /secure/skillhold-image.tar` after transferring a
`docker image save` archive. Set `image` to the loaded tag.

Set `hostname` to the public DNS name. Place the operator-provided PEM
certificate chain at `tls/fullchain.pem` and its private key at
`tls/privkey.pem`. Keep the private key operator-only on the host. Point the
DNS record to the proxy host and allow incoming TCP 443 through its firewall.

```sh
hostname=dashboard.example.invalid
sed "s/skillhold\.example\.invalid/$hostname/g" \
  "$SKILLHOLD_SOURCE_DIR/deploy/nginx.conf" > nginx.conf
cat > .env <<EOF_ENV
COMPOSE_PROJECT_NAME=skillhold
SKILLHOLD_IMAGE=$image
SKILLHOLD_PUBLIC_URL=https://$hostname
SKILLHOLD_ALLOWED_HOST=$hostname
EOF_ENV
docker compose config --quiet
```

See [the environment example](../deploy/.env.example) for the available overrides.
For a different public HTTPS port, set `SKILLHOLD_HTTPS_PORT` and include it in
`SKILLHOLD_PUBLIC_URL`. Keep `SKILLHOLD_ALLOWED_HOST` and the nginx hostname
free of ports. Set `SKILLHOLD_HTTPS_BIND` to bind the proxy to a specific host
IPv4 address. The example listens for HTTPS only. Replace the renewed PEM
files inside the mounted TLS directory and run
`docker compose exec proxy nginx -s reload`.

Compose gives nginx the fixed address `172.31.240.2` on a private bridge. The
server's `Authority__KnownProxies__0` trusts exactly that address. If the
default subnet conflicts with another network, set `SKILLHOLD_PROXY_SUBNET`
and distinct unused addresses for `SKILLHOLD_PROXY_IP` and
`SKILLHOLD_SERVER_IP` in it before starting. The server defaults to
`172.31.240.3`. Kestrel listens over
HTTP on port 8080 inside Docker. Only the proxy publishes a host port. Use the
provided configuration or preserve its TLS, host validation and forwarded
header rules when installing a different proxy. It replaces client-supplied
forwarding values, passes the configured hostname upstream and permits
WebSocket upgrades for both
`/hubs/device-events` and `/hubs/dashboard`. If you raise the server's library
size limit, also raise nginx's `client_max_body_size` to account for base64 JSON
overhead.

## Create the owner account

With rootful Docker on Linux using the default UID mapping, the server runs as
UID and GID `1654`. Create the bootstrap file outside the source and deployment
directories. The setup overlay mounts it read-only and the server reads it at
startup. Keep the parent directory private and the file owned by `1654:1654`
with mode `0400`. Use the corresponding mapped host UID and GID if your Docker
engine uses user namespace remapping.

```sh
setup_dir=$(mktemp -d "$HOME/skillhold-bootstrap.XXXXXX")
export SKILLHOLD_BOOTSTRAP_FILE="$setup_dir/secret"
sudo sh -ec '
  umask 077
  openssl rand -base64 32 > "$1"
  chown 1654:1654 "$1"
  chmod 0400 "$1"
' sh "$SKILLHOLD_BOOTSTRAP_FILE"
docker compose -f compose.yaml -f compose.setup.yaml up -d --wait --wait-timeout 120
docker compose ps
curl --fail --silent --show-error "https://$hostname/api/bootstrap"
```

Use the full configured address for the HTTPS check if you changed the port.
Read the secret from the protected file in a private local session and enter it
with the owner password in the dashboard setup form. Keep it out of shell
arguments, browser URLs, transcripts and logs. If you must rotate it before
setup, generate a fresh file in a new private directory and recreate the server
with the setup overlay pointing to that file. Remove the old file once the
container has been replaced.

After setup, recreate the server using the base Compose file and verify owner
login over HTTPS. Then delete the temporary secret.

```sh
docker compose up -d --wait --force-recreate server
sudo rm -- "$SKILLHOLD_BOOTSTRAP_FILE"
rmdir -- "$setup_dir"
unset SKILLHOLD_BOOTSTRAP_FILE
```

The account remains in SQLite. An absent bootstrap secret disables initial
setup on a fresh authority. Setup cannot replace an existing owner. The
container's health check calls `/health/ready` over loopback and Compose reports
server readiness in `docker compose ps`. Use the public HTTPS bootstrap request
above to verify DNS, certificate trust and forwarding as well.

## Install native companions

Prepare signed companion packages and a trusted HTTPS release origin before
enrolling computers. Follow the [artifact preparation procedure](runbook.md#prepare-artifacts).
Open **Devices → Install on a computer**, enter the signed release origin, and
use the Linux or Windows instructions. Check that the pairing address equals
`SKILLHOLD_PUBLIC_URL`. Approve the matching code and complete the
[pilot verification](runbook.md#first-rollout) before enabling real skills.
Windows catalog downloads and dashboard client updates require the trusted
release catalog below.

If the Docker host also manages personal skills, install a separate native
Linux companion as the user who owns those skills. Pair it against the same
HTTPS dashboard address and use the Linux installer lifecycle. Keep personal
skill roots on the host.

### Optional release catalog

Stage signed version manifests and the RSA verification key in a separate
directory readable by UID `1654`. Keep the signing private key on the signing
host. Add a `compose.override.yaml` beside `compose.yaml` with the actual
release origin and local path.

```yaml
services:
    server:
        environment:
            Skillhold__Updates__CatalogRoot: /mnt/skillhold-releases/catalog
            Skillhold__Updates__PublicKeyPath: /mnt/skillhold-releases/public.pem
            Skillhold__Updates__ReleaseOrigin: https://releases.example.invalid/skillhold
        volumes:
            - /srv/skillhold-release-config:/mnt/skillhold-releases:ro
```

Use `catalog/VERSION/release.json` and `catalog/VERSION/release.sig` under that
directory. Follow the [catalog and client trust procedures](../docs/implementation/stage07-updates.md).
Apply the override with `docker compose up -d --wait server`. If you use an
explicit `-f` list, include the catalog override in that list whenever needed.

## Back up the stopped server

The Compose volume named `data` mounts at `/var/lib/skillhold`. It holds
`authority.sqlite3`, `library-store`, `library`, and the sibling
`.library-staging`, `.library-projection-quarantine` and
`.library-delete-quarantine` roots when they exist. Migration-only SQLite
backups in `backups/` do not contain matching library bytes. Use the offline
bundle for recovery. Back up the deployment config, TLS material, image and
catalog separately.

Run from the deployment directory. Set `backup_dir` to a protected location
on encrypted storage and give each bundle a new name. The disposable Python
helper runs as root under default UID mapping to read the private authority
files. It mounts the named volume directly through Docker. Leave all writers
stopped until verification finishes. The helper has no network and its process
namespace cannot prove the server is stopped. Keep any external restart
automation paused and stop any canonical-folder editors.

```sh
backup_dir=/secure/backups
bundle=skillhold-2026-12-01
sudo install -d -m 0700 "$backup_dir"
docker compose stop proxy server
docker compose ps --all
server_id=$(docker compose ps --all --quiet server)
data_volume=$(docker inspect --format \
  '{{range .Mounts}}{{if eq .Destination "/var/lib/skillhold"}}{{.Name}}{{end}}{{end}}' "$server_id")
test -n "$data_volume"

docker run --rm --network none \
  --mount "type=volume,source=$data_volume,target=/data" \
  --mount "type=bind,source=$backup_dir,target=/backups" \
  --mount "type=bind,source=$SKILLHOLD_SOURCE_DIR/scripts/server-backup.py,target=/backup.py,readonly" \
  python:3.14-slim-bookworm python /backup.py backup --server-stopped \
  --database /data/authority.sqlite3 --store /data/library-store \
  --canonical /data/library --destination "/backups/$bundle"

docker run --rm --network none \
  --mount "type=bind,source=$backup_dir,target=/backups,readonly" \
  --mount "type=bind,source=$SKILLHOLD_SOURCE_DIR/scripts/server-backup.py,target=/backup.py,readonly" \
  python:3.14-slim-bookworm python /backup.py verify --bundle "/backups/$bundle"
```

The tool copies committed SQLite data via SQLite's backup API and verifies
integrity, file hashes and executable metadata. Bundles contain skill bytes and
authority verifiers, so keep them private and authenticate the backup separately
if an attacker could replace the manifest. After verifying the bundle, resume
normal operation with `docker compose up -d --wait`, or leave the deployment
stopped for an upgrade or recovery.

## Restore into a fresh volume

Follow the [historical restore policy](runbook.md#backup-and-restore) before
running this procedure. Pause existing companions and preserve each computer's
old config, data and state roots. Export pending outbox snapshots, shared and
local-only edits, and retained/displaced copies to private storage. A historical
snapshot can restore revoked credentials and rewind durable server cursors,
while old clients keep their higher cursors. Reinstalling a credential in an
old client database leaves that mismatch in place.

Stop the original deployment, then release its port and network with
`docker compose down`. Omit `--volumes` so its old volume remains available.
Use a fresh project name and the exact image that created the backup or a
verified compatible upgrade. The following commands create a container and
volume without running the restored server. Run them in the same deployment
directory with `SKILLHOLD_SOURCE_DIR`, `backup_dir` and `bundle` set as above.

```sh
export COMPOSE_PROJECT_NAME=skillhold-restored
export SKILLHOLD_HTTPS_BIND=127.0.0.1
docker compose create server
server_id=$(docker compose ps --all --quiet server)
restore_volume=$(docker inspect --format \
  '{{range .Mounts}}{{if eq .Destination "/var/lib/skillhold"}}{{.Name}}{{end}}{{end}}' "$server_id")
test -n "$restore_volume"

docker run --rm --network none \
  --mount "type=volume,source=$restore_volume,target=/target" \
  --mount "type=bind,source=$backup_dir,target=/backups,readonly" \
  --mount "type=bind,source=$SKILLHOLD_SOURCE_DIR/scripts/server-backup.py,target=/backup.py,readonly" \
  python:3.14-slim-bookworm sh -ec '
    test -z "$(ls -A /target)"
    python /backup.py restore --bundle "/backups/$1" --destination /target/restored
    chown -R 1654:1654 /target/restored
    chown 1654:1654 /target
    chmod 0700 /target
    for entry in /target/restored/* /target/restored/.[!.]*; do
      if [ -e "$entry" ]; then mv -- "$entry" /target/; fi
    done
    rmdir /target/restored
  ' sh "$bundle"
```

An already initialized volume fails the empty-volume check. Use a new project
and volume for a retry if a failed restore left files behind. This also works
for a bundle made by the native server procedure on Linux. Preserve the same
HTTPS authority when migrating it.

Before starting a historical restore, check that the snapshot uses the tables
below and invalidate old browser sessions and pending pairings in the stopped
database. The check refuses schemas without those tables.

```sh
docker run --rm -i --network none --user 1654:1654 \
  --mount "type=volume,source=$restore_volume,target=/data" \
  python:3.14-slim-bookworm python - <<'PY'
import sqlite3

with sqlite3.connect("file:/data/authority.sqlite3?mode=rw", uri=True) as db:
    tables = {name for (name,) in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'")}
    if not {"browser_sessions", "pending_pairings"} <= tables:
        raise SystemExit("Check the restored schema before clearing authority records")
    db.execute("DELETE FROM browser_sessions")
    db.execute("DELETE FROM pending_pairings")
PY

docker compose up -d --wait
```

Keep the proxy bound to loopback while recovering authority. Open the dashboard
from an authorized browser that can reach the loopback binding, with the public
hostname still used for TLS and the HTTP Host header. For remote
administration, use a private SSH local forward and point the browser's
hostname resolution to its local tunnel. Preserve the configured HTTPS port
at the browser and verify the certificate. Keep all existing clients stopped.

Sign in anew, verify the expected library, exact bytes, history, conflicts and
tombstones, then revoke restored device enrollments in **Devices**. Inspect
restored update records before anyone enrolls. Once authority is secured, set
`COMPOSE_PROJECT_NAME=skillhold-restored` in the deployment's `.env` and restore
the intended `SKILLHOLD_HTTPS_BIND` there. Clear the shell override with
`unset SKILLHOLD_HTTPS_BIND` and run `docker compose up -d --wait proxy`.
Re-enroll companions with fresh config/data roots and new matching pairing
approvals, restore selections and reimport recovered edits deliberately. Keep
the previous client roots until the resulting bytes and pending work have been
checked.

## Upgrade and roll back

1. Review the target image's migration and protocol compatibility before
   starting. Keep the previous image by its exact tag or digest and save the
   matching deployment configuration.
2. Pause companions and take and verify an offline backup. Retain the complete
   bundle even if SQLite startup creates its own migration backup.
3. Set `SKILLHOLD_IMAGE` to the exact new tag or digest and run
   `docker compose up -d --wait`. Compose reuses the data volume. Keep the old
   image and the backup until recovery has been rehearsed.
4. Verify readiness, HTTPS login, exact library bytes and history, device
   selections and pilot synchronization before resuming the rest of the
   computers.

If startup fails, leave clients paused. Inspect server status and logs for the
migration error without copying credentials, skill content or complete requests
into diagnostic records. Keep the failed volume for investigation. Servers
built with the current migration guard refuse to start if the database records
an applied migration the binary does not recognize. Earlier binaries without
that guard must stay off a volume after a newer migration. Use the old image
on the same volume only when you have verified compatible database and library
formats and established that no newer migration was applied. If the version or
compatibility is uncertain, restore the pre-upgrade bundle to a fresh volume
with the previous image and follow the historical-restore authority and client
recovery procedure above.

Stop or remove the deployment with `docker compose down`. Keep the data
volume for reinstall or recovery.
