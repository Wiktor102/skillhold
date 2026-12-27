# Host Skillhold with Docker Compose

## Prerequisites

- A Linux x64 host
- Docker Engine 28 or newer, with Docker Compose
- A DNS name for the server
- A reverse proxy that serves that name over HTTPS, with a certificate your browser
  and companions trust

## Start the server

1. Create a directory for the server and download the Compose file into it:

    ```sh
    mkdir skillhold
    cd skillhold
    curl -fO https://raw.githubusercontent.com/Wiktor102/skillhold/main/deploy/compose.yaml
    ```

2. In the same directory, create a file named `.env` with these settings:

    ```dotenv
    SKILLHOLD_IMAGE=ghcr.io/wiktor102/skillhold-server:0.8.0-rc.4
    SKILLHOLD_ALLOWED_HOST=skills.example.org
    SKILLHOLD_BOOTSTRAP_SECRET=
    ```

    - **Image.** Use the newest version from [Releases](https://github.com/Wiktor102/skillhold/releases).
    - **Allowed host.** Use your DNS name, without `https://` or a port.
    - **Bootstrap secret.** Generate at least 32 random letters and numbers, for example
      with a password manager. You will enter it once, to create the owner account.

3. Start the server:

    ```sh
    docker compose up -d
    ```

The [example settings file](../deploy/.env.example) lists the optional settings.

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

If your proxy runs in a container or on another machine, change
[which proxy the server trusts](../docs/server-configuration.md#proxies-with-docker-compose).
For other proxy software, see the [proxy requirements](../docs/server-configuration.md#https-and-proxies).

## Create the owner account

Open your HTTPS address, enter the bootstrap secret from `.env` and choose the owner
password. The secret stops working once the account exists, so you can leave it in `.env`.

## Install companions

**Devices > Add device** downloads the apps from GitHub for the version your server
is running. Nothing needs configuring on the server. To update devices from the
dashboard, [import a release](releasing.md#offer-an-update-to-existing-devices). To
serve downloads yourself instead, set up a
[signed release catalog](../docs/implementation/stage07-updates.md).

Companions pair with the address in your browser, so open the dashboard at its
public HTTPS address. Pair and test one computer first, as described in the
[pilot rollout](runbook.md#first-rollout). To sync skills on the Docker host,
install a native companion there too.

## Look after the server

[Back up, upgrade and restore](docker-maintenance.md) covers the rest. Make a backup
before your first upgrade.
