FROM node:26.12.1-bookworm-slim@sha256:88e480776c6149ff1d098cd304f44bf18057fb5d284a3329b78162d29821e28c AS web
WORKDIR /src
ENV HUSKY=0
RUN npm install --global pnpm@11.9.0
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml .prettierrc.json ./
COPY apps/web/package.json apps/web/
COPY packages/api-client/package.json packages/api-client/
COPY packages/contracts/package.json packages/contracts/
RUN pnpm install --frozen-lockfile
COPY apps/web/ apps/web/
COPY packages/api-client/ packages/api-client/
COPY packages/contracts/openapi/ packages/contracts/openapi/
RUN pnpm api:generate && pnpm build:web

FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS server
WORKDIR /src
ENV CI=true DOTNET_CLI_TELEMETRY_OPTOUT=1
COPY Directory.Build.props global.json VERSION ./
COPY apps/server/*.csproj apps/server/packages.lock.json apps/server/
COPY packages/contracts/*.csproj packages/contracts/packages.lock.json packages/contracts/
COPY packages/release-trust/*.csproj packages/release-trust/packages.lock.json packages/release-trust/
COPY packages/sync-core/*.csproj packages/sync-core/packages.lock.json packages/sync-core/
RUN dotnet restore apps/server/Skillhold.Server.csproj --locked-mode
COPY apps/server/ apps/server/
COPY packages/contracts/ packages/contracts/
COPY packages/release-trust/ packages/release-trust/
COPY packages/sync-core/ packages/sync-core/
ARG SKILLHOLD_BUILD_VERSION
ARG SKILLHOLD_SOURCE_REVISION
RUN test -n "$SKILLHOLD_BUILD_VERSION" && test -n "$SKILLHOLD_SOURCE_REVISION" && \
    dotnet publish apps/server/Skillhold.Server.csproj --configuration Release --no-restore --output /publish \
        -p:OpenApiGenerateDocumentsOnBuild=false -p:UseAppHost=false \
        -p:SkillholdBuildVersion="$SKILLHOLD_BUILD_VERSION" -p:SourceRevisionId="$SKILLHOLD_SOURCE_REVISION"

FROM busybox:1.37.0-musl@sha256:f6a95d611e0a8780fabdb2aec43e31275b2720dfefa3e41b16835bfc42454478 AS probe

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4
ARG SKILLHOLD_BUILD_VERSION
ARG SKILLHOLD_SOURCE_REVISION
LABEL org.opencontainers.image.title="Skillhold Server" \
      org.opencontainers.image.source="https://github.com/Wiktor102/skills-sync" \
      org.opencontainers.image.version="$SKILLHOLD_BUILD_VERSION" \
      org.opencontainers.image.revision="$SKILLHOLD_SOURCE_REVISION"
WORKDIR /app
COPY --from=server /publish/ ./
COPY --from=web /src/apps/web/dist/ ./wwwroot/
COPY --from=probe /bin/busybox /usr/local/bin/wget
RUN install -d -o 1654 -g 1654 -m 0700 /var/lib/skillhold
USER 1654:1654
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=5s --start-period=60s --retries=3 \
    CMD ["/usr/local/bin/wget", "-q", "-Y", "off", "-T", "3", "-O", "/dev/null", "http://127.0.0.1:8080/health/ready"]
ENTRYPOINT ["/bin/sh", "-c", "umask 077; exec dotnet Skillhold.Server.dll"]
