# Host Skillhold with Docker Compose

You need a Linux x64 host with Docker Engine 28 or newer and Docker Compose, plus a
DNS name and a reverse proxy that serves it over HTTPS. The certificate must be
trusted by your browser and companions. The host needs no Node or .NET installation.

## Prepare the deployment

Build the image from a reviewed, clean checkout, then copy the deployment files
into a private directory.

```sh
scripts/build-server-image.sh
umask 077
mkdir -p "$HOME/skillhold-host"
cp deploy/compose.yaml deploy/compose.setup.yaml "$HOME/skillhold-host/"
cp deploy/.env.example "$HOME/skillhold-host/.env"
cd "$HOME/skillhold-host"
```

In `.env`, set `SKILLHOLD_IMAGE` to the tag printed by the build and
`SKILLHOLD_ALLOWED_HOST` to your DNS name, without a port.

## Connect your reverse proxy

The server listens for HTTP on `127.0.0.1:8080`, which only the host can reach.
Change the port with `SKILLHOLD_PORT` if it is taken. Forward your HTTPS site to it.

Caddy also obtains and renews the certificate:

```caddyfile
skills.example.org {
    reverse_proxy 127.0.0.1:8080
}
```

nginx needs WebSocket support and a larger upload limit:

```nginx
server {
    listen 443 ssl;
    server_name skills.example.org;
    ssl_certificate /path/to/fullchain.pem;
    ssl_certificate_key /path/to/privkey.pem;
    client_max_body_size 96m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $http_connection;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto https;
        # Keep skill contents out of nginx's temporary files.
        proxy_buffering off;
        proxy_request_buffering off;
    }
}
```

For another proxy, see the [proxy requirements](../docs/server-configuration.md#https-and-proxies).
The server trusts one proxy address, so tell it when the proxy is not on the host:

- **On another machine.** Set `SKILLHOLD_BIND` to the host's private address and
  `SKILLHOLD_PROXY_IP` to the proxy's address. Traffic between them is unencrypted
  and Docker's published ports bypass `ufw`, so use a private network.
- **In a container.** Attach it to the `skillhold-host_default` network with the
  fixed address `172.31.240.2`, set `SKILLHOLD_PROXY_IP` to that address and forward
  to `http://server:8080`.

## Create the owner account

Run these commands from the deployment directory. The container runs as UID and
GID `1654` and must be able to read the setup file.

```sh
umask 077
export SKILLHOLD_BOOTSTRAP_FILE="$PWD/bootstrap-secret"
openssl rand -base64 32 > "$SKILLHOLD_BOOTSTRAP_FILE"
cat "$SKILLHOLD_BOOTSTRAP_FILE"
sudo chown 1654:1654 "$SKILLHOLD_BOOTSTRAP_FILE"
docker compose -f compose.yaml -f compose.setup.yaml up -d --wait
```

Open your HTTPS address and enter the printed secret with your chosen owner
password. Then recreate the server without the secret and delete the file:

```sh
docker compose up -d --wait --force-recreate
sudo rm -- "$SKILLHOLD_BOOTSTRAP_FILE"
```

## Install companions

**Devices > Add device** needs a [signed release catalog](../docs/implementation/stage07-updates.md)
before it offers Windows downloads or Linux commands. Mount the catalog and its
public key in a `compose.override.yaml` beside `compose.yaml`, readable by UID
`1654`, and run `docker compose up -d --wait`. Keep the signing key elsewhere.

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

Companions pair with the address in your browser, so open the dashboard at its
public HTTPS address. Pair and test one computer first, as described in the
[pilot rollout](runbook.md#first-rollout). To sync skills on the Docker host,
install a native companion there too.

## Back up the stopped server

The `skillhold-data` volume holds the database and the complete revision store. Back up the
deployment files, TLS material and image separately. The
[backup policy](runbook.md#backup-and-restore) applies here too. Set the first
three values for your host.

```sh
source_dir=/path/to/skills-sync
backup_dir=/secure/backups
bundle=skillhold-2026-12-01
python_image=python:3.14-slim-bookworm@sha256:23c59390fc717bf09f9336908199a0ae75d9c4264bf296123f94ad772fea3b52

docker compose stop &&
docker run --rm --network none --workdir /var/lib/skillhold \
  --volumes-from "$(docker compose ps --all --quiet server)" \
  --mount "type=bind,source=$backup_dir,target=/backups" \
  --mount "type=bind,source=$source_dir/scripts/server-backup.py,target=/backup.py,readonly" \
  "$python_image" sh -ec '
    python /backup.py backup --server-stopped --database "$PWD/data/authority.sqlite3" \
      --store "$PWD/data/library-store" --destination "$1"
    python /backup.py verify --bundle "$1"
  ' sh "/backups/$bundle"
```

Run `docker compose up -d --wait` to resume service.

## Upgrade and roll back

1. Pause companions, make a verified backup and keep the old image.
2. Set `SKILLHOLD_IMAGE` to the new tag and run `docker compose up -d --wait`.
3. Check login, history and one companion before resuming the rest.

A server refuses a database migrated by a newer version. To roll back after a
migration, restore the pre-upgrade backup with the previous image.

## Restore into a fresh volume

A historical backup can revive revoked credentials and rewind sync cursors. Pause
existing companions and deployment automation, then follow the
[restore policy](runbook.md#backup-and-restore) to keep the companions' old data and
export pending edits.

1. In your reverse proxy, allow only your own address to reach the site.
2. In `.env`, set `SKILLHOLD_VOLUME=skillhold-restored`. The original volume stays
   as it is.
3. Set the variables from the backup procedure and restore. This also clears
   browser sessions and pending pairings.

    ```sh
    docker compose stop &&
    docker compose create &&
    docker run --rm --network none --workdir /var/lib/skillhold \
      --volumes-from "$(docker compose ps --all --quiet server)" \
      --mount "type=bind,source=$backup_dir,target=/backups,readonly" \
      --mount "type=bind,source=$source_dir/scripts/server-backup.py,target=/backup.py,readonly" \
      "$python_image" sh -ec '
        python /backup.py restore --bundle "$1" --destination restoring
        python -m sqlite3 restoring/authority.sqlite3 "DELETE FROM browser_sessions"
        python -m sqlite3 restoring/authority.sqlite3 "DELETE FROM pending_pairings"
        chown -R 1654:1654 restoring
        mv -T restoring data
      ' sh "/backups/$bundle" &&
    docker compose up -d --wait
    ```

    If this fails, repeat from step 2 with another volume name.

4. Check the library, history and conflicts in the dashboard, then revoke every
   restored device in **Devices**.
5. Remove the proxy restriction and pair companions again with fresh data directories.
