# Build context: repository root.
#   docker build -f src/Server/DeviceCloud.Host/Dockerfile --build-arg VERSION=0.1.0 -t devicecloud-server .

# Optional extra CA certificates (*.crt) for builds behind a TLS-inspecting proxy. Empty by default; supply a directory with
#   docker build --build-context extra-ca=<dir with .crt files> ...
FROM scratch AS extra-ca

# Signed agent packages and release-manifest.json (issue 0209, backup.md 15.3). Empty by default, so the image starts with an empty
# catalogue; the release supplies them with
#   docker build --build-context agent-packages=<dir> --build-arg AGENT_SIGNING_PUBLIC_KEY=<public key> ...
FROM scratch AS agent-packages

# PWA (issue 0035, Q30): the Host serves the output of `ng build` on the same origin as the API. Node 22, as in the CI.
# package.json and package-lock.json first, so the `npm ci` layer is cached until a dependency changes.
FROM node:22-bookworm AS pwa
WORKDIR /pwa
COPY --from=extra-ca / /usr/local/share/ca-certificates/extra/
RUN update-ca-certificates
ENV NODE_EXTRA_CA_CERTS=/etc/ssl/certs/ca-certificates.crt \
    NG_CLI_ANALYTICS=false
COPY src/Web/devicecloud-pwa/package.json src/Web/devicecloud-pwa/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/Web/devicecloud-pwa ./
RUN npx ng build

# Stage 1: only the project files (csproj), so the restore layer is cached until a csproj or a package version changes.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS project-files
WORKDIR /repo
COPY src ./src
RUN find src -type f ! -name '*.csproj' -delete

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
# The native libraries of Magick.NET (HEIC) and SkiaSharp ship for every platform (about 700 MB in total): publish for the one of the image only.
# Framework-dependent (the runtime image has it), so only the native assets of the RID are added. amd64 -> linux-x64, arm64 -> linux-arm64.
ARG TARGETARCH
WORKDIR /repo
COPY --from=extra-ca / /usr/local/share/ca-certificates/extra/
RUN update-ca-certificates
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY --from=project-files /repo/src ./src
RUN RID="linux-$([ "${TARGETARCH:-amd64}" = "arm64" ] && echo arm64 || echo x64)" \
    && dotnet restore src/Server/DeviceCloud.Host/DeviceCloud.Host.csproj -r "$RID"
COPY src ./src
RUN RID="linux-$([ "${TARGETARCH:-amd64}" = "arm64" ] && echo arm64 || echo x64)" \
    && dotnet publish src/Server/DeviceCloud.Host/DeviceCloud.Host.csproj -c Release --no-restore -r "$RID" --self-contained false \
    -p:Version=${VERSION} -p:UseAppHost=false -o /app/publish

# Final image: ASP.NET runtime only (no SDK), non-root user "app" (uid 1654) that ships with the base image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG VERSION=0.0.0-dev
ARG REVISION=unknown
ARG AGENT_SIGNING_PUBLIC_KEY=""
LABEL org.opencontainers.image.title="Device Cloud server" \
      org.opencontainers.image.description="Self-hosted Device Cloud server (DeviceCloud.Host)" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}" \
      org.opencontainers.image.source="https://github.com/diegotorresmijarra/cloudless" \
      org.opencontainers.image.licenses="NOASSERTION"
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0 \
    DOTNET_EnableDiagnostics=0 \
    Ingest__Staging__RootPath=/var/lib/devicecloud/staging \
    Storage__DataPath=/var/lib/devicecloud/data \
    Pwa__RootPath=/app/pwa \
    Agent__SigningPublicKey="${AGENT_SIGNING_PUBLIC_KEY}"
# Writable locations (named volumes in compose): staging for tus uploads and data. They inherit this ownership.
RUN mkdir -p /var/lib/devicecloud/staging /var/lib/devicecloud/data \
    && chown -R app:app /var/lib/devicecloud
COPY --from=build /app/publish .
# Read-only for the "app" user (root owns the files); Pwa:RootPath points the Host to it.
COPY --from=pwa /pwa/dist/devicecloud-pwa/browser ./pwa
# Agent:PackagesPath (default /app/agent-packages).
COPY --from=agent-packages / ./agent-packages
USER app
EXPOSE 8080
# No curl/wget in the image: probe /health with bash's /dev/tcp.
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "DeviceCloud.Host.dll"]
