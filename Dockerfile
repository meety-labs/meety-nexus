# Container image of Meety Nexus: the server with both web applications. Non-root, without a shell.
# Versions of the base images: same as in .woodpecker/ci.yaml.
#
# For several platforms the first stages run on the platform of the build machine, because their
# output is the same everywhere. Only the last stage differs, and it only copies, so no emulation is
# needed. BUILDPLATFORM is set by BuildKit; never give it a default with ARG.
#
#   docker build -t meety-nexus:local --build-arg SOURCE_REVISION_ID=$(git rev-parse HEAD) .

ARG NODE_IMAGE=node:24.19.0-slim
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-noble
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled

# ---- the web client --------------------------------------------------------------------------
FROM --platform=${BUILDPLATFORM:-linux} ${NODE_IMAGE} AS client
# The folders as in the repository: the build reads the version from src/Directory.Build.props.
WORKDIR /src/Meety.Nexus.Web
COPY src/Meety.Nexus.Web/package.json src/Meety.Nexus.Web/package-lock.json src/Meety.Nexus.Web/.npmrc ./
RUN npm ci --no-audit
COPY src/Directory.Build.props /src/
COPY src/Meety.Nexus.Web/ ./
RUN npx tsc -b && npx vite build --outDir /out/client --emptyOutDir

# ---- Nexus Admin -----------------------------------------------------------------------------
FROM --platform=${BUILDPLATFORM:-linux} ${NODE_IMAGE} AS admin
WORKDIR /src
COPY src/Meety.Nexus.Admin/package.json src/Meety.Nexus.Admin/package-lock.json src/Meety.Nexus.Admin/.npmrc ./
RUN npm ci --no-audit
COPY src/Meety.Nexus.Admin/ ./
RUN npx tsc -b && npx vite build --outDir /out/admin --emptyOutDir

# ---- the server ------------------------------------------------------------------------------
FROM --platform=${BUILDPLATFORM:-linux} ${SDK_IMAGE} AS server
ARG SOURCE_REVISION_ID=""
ARG SOURCE_BRANCH=""
ARG REPOSITORY_URL=""
WORKDIR /src
# The same analyzer settings as in CI: its paths start at src/, as they do from here.
COPY .editorconfig /.editorconfig
COPY src/global.json src/nuget.config src/Directory.Build.props src/Directory.Build.targets src/Directory.Packages.props ./
COPY src/Meety.Nexus.Server/Meety.Nexus.Server.csproj src/Meety.Nexus.Server/packages.lock.json Meety.Nexus.Server/
RUN dotnet restore Meety.Nexus.Server/Meety.Nexus.Server.csproj --locked-mode
COPY src/Meety.Nexus.Server/ Meety.Nexus.Server/
# CI may put the commit into .source-revision: for a tag its own variable can name the tag instead.
RUN revision="${SOURCE_REVISION_ID}"; \
    if [ -s Meety.Nexus.Server/.source-revision ]; then revision="$(cat Meety.Nexus.Server/.source-revision)"; fi; \
    dotnet publish Meety.Nexus.Server/Meety.Nexus.Server.csproj -c Release --no-restore -o /out/app \
      -p:SourceRevisionId="${revision}" \
      -p:SourceBranch="${SOURCE_BRANCH}" \
      -p:RepositoryUrl="${REPOSITORY_URL}" \
      -p:EnableSourceControlManagerQueries=false \
      -p:UseAppHost=false \
 && mkdir -p /out/run/nexus /out/files && chmod 700 /out/run/nexus /out/files

# ---- runtime ---------------------------------------------------------------------------------
FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
COPY --from=server /out/app ./
COPY --from=client /out/client ./wwwroot/client
COPY --from=admin /out/admin ./wwwroot/admin
# The socket for commands, open to the server's user only (1654 = $APP_UID in .NET images).
COPY --from=server --chown=1654:1654 /out/run/nexus /run/nexus
# Files of messages. A volume mounted here for the first time takes over the owner.
COPY --from=server --chown=1654:1654 /out/files /var/lib/nexus/files
USER $APP_UID
# The base image sets ASPNETCORE_HTTP_PORTS, which would only cause a warning.
ENV ASPNETCORE_HTTP_PORTS= \
    ASPNETCORE_URLS=http://*:8090 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0 \
    Logging__Console__FormatterName=json \
    Logging__Console__FormatterOptions__TimestampFormat=yyyy-MM-ddTHH:mm:ss.fffZ \
    Logging__Console__FormatterOptions__UseUtcTimestamp=true \
    Nexus__Admin__ListenUrl=http://*:8091 \
    Nexus__Admin__SocketPath=/run/nexus/admin.sock
EXPOSE 8090 8091
HEALTHCHECK --interval=15s --timeout=5s --start-period=40s --start-interval=2s --retries=3 \
  CMD ["dotnet", "Meety.Nexus.Server.dll", "--probe"]
ENTRYPOINT ["dotnet", "Meety.Nexus.Server.dll"]
