# Host Skillhold with Docker Compose

You need a Linux x64 host with Docker Engine, Docker Compose and OpenSSL.
Docker builds and runs the API and dashboard without a host Node or .NET
installation. Point your DNS name at the host, allow inbound TCP 443 and get
a TLS certificate trusted by your browser and companions.

## Prepare the deployment

From a reviewed, clean checkout, build the image and copy the deployment
templates into a new private directory.

```sh
scripts/build-server-image.sh
umask 077
mkdir -p "$HOME/skillhold-host/tls"
cp deploy/compose.yaml deploy/compose.setup.yaml deploy/nginx.conf "$HOME/skillhold-host/"
cp deploy/.env.example "$HOME/skillhold-host/.env"
cd "$HOME/skillhold-host"
```

- In `.env`, set `SKILLHOLD_IMAGE` to the tag printed by the build.
  Set `SKILLHOLD_PUBLIC_URL` to your HTTPS address and `SKILLHOLD_ALLOWED_HOST`
  to its hostname. Keep the image tag, image ID and source commit for upgrades.
- Replace `skillhold.example.invalid` throughout `nginx.conf` with that hostname.
- Put the certificate chain in `tls/fullchain.pem` and the private key in
  `tls/privkey.pem`. Keep the key private on the host.

## Create the owner account

Run these commands from the deployment directory. The setup file must be
readable by the container's user, UID and GID `1654`. If Docker remaps user
IDs, use the corresponding host IDs in the `chown` command.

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
```

Open your HTTPS address in a browser. Read the setup secret from the file in
a private terminal and enter it in the dashboard with your chosen owner
password. To rotate the secret before setup, create a new protected file and
recreate the server with the setup overlay before deleting the old file.

After creating the account, detach the setup mount:

```sh
docker compose up -d --wait --force-recreate server
```

Sign in over HTTPS. Once login works, delete the setup file with
`sudo rm -- "$SKILLHOLD_BOOTSTRAP_FILE"` and remove its temporary directory
with `rmdir -- "$setup_dir"`.

## Install native companions

Prepare signed packages and open **Devices → Install on a computer**. Check
that the pairing address matches `SKILLHOLD_PUBLIC_URL`. Pair and test one
computer before enrolling the rest. To sync personal skills on the Docker
host, install a native companion there under the account that owns those
skills. See the [signed package instructions](runbook.md#prepare-artifacts)
and [pilot rollout steps](runbook.md#first-rollout).

## HTTPS and catalog settings

Use [the environment example](../deploy/.env.example) to change the bind
address, port or private subnet. Include a custom HTTPS port in
`SKILLHOLD_PUBLIC_URL` and use the hostname alone for nginx and
`SKILLHOLD_ALLOWED_HOST`. Only nginx publishes a host port. Keep Kestrel private
and preserve streaming for sensitive request and response bodies if you
replace nginx. See the [proxy requirements](../docs/server-configuration.md#https-and-proxies).
After replacing the certificate and key, run `docker compose exec proxy nginx -s reload`.

Windows catalog downloads and dashboard client updates need a trusted,
[signed release catalog](../docs/implementation/stage07-updates.md).
Mount the catalog and its public key read-only in a `compose.override.yaml`
beside `compose.yaml`. Keep the signing key on the signing host.

```yaml
services:
    server:
        environment:
            Skillhold__Updates__CatalogRoot: /mnt/releases/catalog
            Skillhold__Updates__PublicKeyPath: /mnt/releases/public.pem
            Skillhold__Updates__ReleaseOrigin: https://releases.example.invalid/skillhold
        volumes:
            - /srv/skillhold-release-config:/mnt/releases:ro
```

Make the files readable by UID `1654` and run `docker compose up -d --wait server`.
When you use an explicit `-f` list, include the override if you need the catalog.

## Back up the stopped server

The `data` volume holds SQLite, the library and its recovery directories.
Use a full offline bundle so the database and library bytes stay together.
Back up the deployment files, TLS material, image and catalog separately.
Use a private backup directory on encrypted storage and keep a trusted copy
of the bundle. See the [backup policy](runbook.md#backup-and-restore).

From the deployment directory, pause restart automation and any library
editors. Run `docker compose stop proxy server` and confirm both services are
stopped with `docker compose ps --all`. Keep them stopped through verification.
Fill in the checkout path, backup directory and a new bundle name in this block.

```sh
source_dir=/path/to/skills-sync
backup_dir=/secure/backups
bundle=skillhold-2026-12-01
sudo install -d -m 0700 "$backup_dir"
server_id=$(docker compose ps --all --quiet server)
data_volume=$(docker inspect --format \
  '{{range .Mounts}}{{if eq .Destination "/var/lib/skillhold"}}{{.Name}}{{end}}{{end}}' "$server_id")

docker run --rm --network none \
  --mount "type=volume,source=${data_volume:?Server data volume was not found},target=/data" \
  --mount "type=bind,source=$backup_dir,target=/backups" \
  --mount "type=bind,source=$source_dir/scripts/server-backup.py,target=/backup.py,readonly" \
  python:3.14-slim-bookworm sh -ec '
    python /backup.py backup --server-stopped --database /data/authority.sqlite3 \
      --store /data/library-store --canonical /data/library --destination "$1"
    python /backup.py verify --bundle "$1"
  ' sh "/backups/$bundle"
```

After verification, run `docker compose up -d --wait` to resume service or
leave the stack stopped for an upgrade.

## Upgrade and roll back

1. Check migration and client compatibility. Pause companions, keep the old
   image and deployment config, and verify an offline backup.
2. Set `SKILLHOLD_IMAGE` to the exact new tag or digest and run
   `docker compose up -d --wait`. Compose reuses the data volume.
3. Check HTTPS login, library bytes and history, device selections and pilot
   sync before resuming the other companions.

If startup fails, leave companions paused and keep the failed volume. Use
the previous image on that volume only after confirming that the storage
formats are compatible and that no newer migration was applied. If in doubt,
restore the pre-upgrade bundle to a fresh volume using the previous image.

## Restore into a fresh volume

1. Pause existing companions. Follow the [historical restore policy](runbook.md#backup-and-restore)
   to preserve old client roots and export pending edits. A historical backup
   can revive revoked credentials and rewind sync cursors.
2. Pause restart automation and run `docker compose down` without `--volumes`
   to keep the original data. In `.env`, set a fresh `COMPOSE_PROJECT_NAME`,
   select the original or a verified compatible image, and set
   `SKILLHOLD_HTTPS_BIND=127.0.0.1`. Loopback isolation requires
   [Docker Engine 28 or newer](https://docs.docker.com/engine/network/port-publishing/#publishing-ports).
3. Set `source_dir`, `backup_dir` and `bundle` as in the backup procedure,
   then create the server volume and restore before starting the stack.

    ```sh
    docker compose create server &&
    server_id=$(docker compose ps --all --quiet server) &&
    restore_volume=$(docker inspect --format \
      '{{range .Mounts}}{{if eq .Destination "/var/lib/skillhold"}}{{.Name}}{{end}}{{end}}' "$server_id") &&
    docker run --rm --network none \
      --mount "type=volume,source=${restore_volume:?Restore volume was not found},target=/data" \
      --mount "type=bind,source=$backup_dir,target=/backups,readonly" \
      --mount "type=bind,source=$source_dir/scripts/server-backup.py,target=/backup.py,readonly" \
      python:3.14-slim-bookworm python /backup.py restore-docker \
        --bundle "/backups/$bundle" --destination /data &&
    docker compose up -d --wait
    ```

4. The restore clears browser sessions and pending pairings. Sign in through
   the loopback binding using the public hostname and port for TLS. For
   remote access, use a private SSH local forward and resolve the hostname
   to the tunnel. Verify library bytes, history, conflicts and tombstones.
   Revoke restored device enrollments in **Devices** and inspect queued updates.
5. Keep the new project name in `.env`, restore the intended HTTPS bind
   address, and run `docker compose up -d --wait proxy`. Pair companions with
   fresh client roots and reimport recovered edits as described in the
   runbook. Keep the old roots until you verify the resulting bytes and
   pending work.

If the restore fails, use a new project with an empty volume for the retry.
