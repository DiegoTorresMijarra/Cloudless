#!/usr/bin/env bash
# Starts/stops the stack under test: server + PostgreSQL + RustFS (profile rustfs, S1 has no result yet)
# + nginx serving the PWA build (test-only alternative until issue 0035).
#   ./stack.sh up      builds the PWA (unless E2E_SKIP_PWA_BUILD=1), builds the server image and waits for health
#   ./stack.sh down    removes containers, networks and volumes of the e2e project
# Optional: EXTRA_CA_DIR=<dir with .crt> to build the server image behind a TLS-inspecting proxy.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
pwa="$root/src/Web/devicecloud-pwa"
project="devicecloud-e2e"
env_file="$(mktemp)"
# Test-only certificate of the Data Protection ring (ADR-0046, issue 0022): the Host refuses to start without it.
# Until issue 0448 (deploy/init-secrets.sh) generates it, the overlay generates one and mounts it.
cert_dir="$(mktemp -d)"
trap 'rm -f "$env_file"; rm -rf "$cert_dir"' EXIT

cat > "$env_file" <<ENV
POSTGRES_PASSWORD=e2e-password
BLOBSTORE_ACCESS_KEY=e2e-access
BLOBSTORE_SECRET_KEY=e2e-secret-e2e-secret
POSTGRES_PORT=${E2E_POSTGRES_PORT:-25433}
BLOBSTORE_S3_PORT=${E2E_S3_PORT:-29001}
SERVER_PORT=${E2E_SERVER_PORT:-8080}
SERVER_BIND=127.0.0.1
DOMAIN=localhost
E2E_PWA_PORT=${E2E_PWA_PORT:-4200}
E2E_PWA_DIST=$pwa/dist/devicecloud-pwa/browser
E2E_NGINX_CONF=$here/nginx.conf
E2E_DP_CERT=$cert_dir/dataprotection.pfx
ENV
openssl req -x509 -newkey rsa:3072 -nodes -keyout "$cert_dir/key.pem" -out "$cert_dir/cert.pem" -days 36500 \
  -subj "/CN=DeviceCloud Data Protection" >/dev/null 2>&1
openssl pkcs12 -export -inkey "$cert_dir/key.pem" -in "$cert_dir/cert.pem" -out "$cert_dir/dataprotection.pfx" -passout pass: >/dev/null 2>&1
chmod 644 "$cert_dir/dataprotection.pfx" # readable by the non-root user of the container; throwaway test certificate

compose() {
  docker compose -p "$project" --env-file "$env_file" --project-directory "$root/deploy" \
    -f "$root/deploy/docker-compose.yml" -f "$here/docker-compose.e2e.yml" --profile rustfs "$@"
}

case "${1:-}" in
  up)
    if [[ "${E2E_SKIP_PWA_BUILD:-0}" != 1 ]]; then
      (cd "$pwa" && npm ci && npx ng build)
    fi
    [[ -f "$pwa/dist/devicecloud-pwa/browser/index.html" ]] || { echo "PWA build output not found" >&2; exit 1; }
    if [[ -n "${EXTRA_CA_DIR:-}" ]]; then
      docker build --build-context "extra-ca=$EXTRA_CA_DIR" -f "$root/src/Server/DeviceCloud.Host/Dockerfile" \
        --build-arg VERSION=0.0.0-dev -t devicecloud-server:0.0.0-dev "$root" >/dev/null
      compose up -d --no-build --wait
    else
      compose up -d --build --wait
    fi
    ;;
  down) compose down -v --remove-orphans ;;
  *) echo "usage: $0 up|down" >&2; exit 2 ;;
esac
