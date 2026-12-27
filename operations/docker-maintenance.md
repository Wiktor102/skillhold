# Back up, upgrade and restore with Docker Compose

These steps are for a server set up with the [Docker Compose guide](docker-hosting.md).
Run the commands from the directory that holds its `compose.yaml`.

## Back up the stopped server

The `skillhold-data` volume holds the database and the complete revision store. Back up the
deployment files, TLS material and image separately. The
[backup policy](runbook.md#backup-and-restore) applies here too. Set the first
three values for your host. `version` is the server version you run.

```sh
version=0.8.0-rc.4
backup_dir=/secure/backups
bundle=skillhold-2026-12-01
python_image=python:3.14-slim-bookworm@sha256:23c59390fc717bf09f9336908199a0ae75d9c4264bf296123f94ad772fea3b52

curl -fsSLO "https://raw.githubusercontent.com/Wiktor102/skillhold/v$version/scripts/server-backup.py" &&
docker compose stop &&
docker run --rm --network none --workdir /var/lib/skillhold \
  --volumes-from "$(docker compose ps --all --quiet server)" \
  --mount "type=bind,source=$backup_dir,target=/backups" \
  --mount "type=bind,source=$PWD/server-backup.py,target=/backup.py,readonly" \
  "$python_image" sh -ec '
    python /backup.py backup --server-stopped --database "$PWD/data/authority.sqlite3" \
      --store "$PWD/data/library-store" --destination "$1"
    python /backup.py verify --bundle "$1"
  ' sh "/backups/$bundle"
```

Run `docker compose up -d --wait` to resume service.

## Upgrade and roll back

1. Pause companions, make a verified backup and keep the old image.
2. If you [offer device updates](releasing.md#offer-an-update-to-existing-devices), keep
   `COMPOSE_FILE=compose.yaml:compose.updates.yaml` in `.env` so the catalog stays mounted.
   Set `SKILLHOLD_IMAGE` to the new tag and run `docker compose up -d --wait`.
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
3. Set the variables and run the download command from the backup procedure, then
   restore. This also clears browser sessions and pending pairings.

    ```sh
    docker compose stop &&
    docker compose create &&
    docker run --rm --network none --workdir /var/lib/skillhold \
      --volumes-from "$(docker compose ps --all --quiet server)" \
      --mount "type=bind,source=$backup_dir,target=/backups,readonly" \
      --mount "type=bind,source=$PWD/server-backup.py,target=/backup.py,readonly" \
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
