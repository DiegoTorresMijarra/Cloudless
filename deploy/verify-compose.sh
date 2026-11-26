#!/usr/bin/env bash
# Verifies the compose scenarios of issue 0012. Usage:
#   deploy/verify-compose.sh config      # fast, no containers: required variables and every profile renders (used in CI)
#   deploy/verify-compose.sh stack       # builds and starts server + postgres + rustfs, checks /health, user, read-only fs
#   deploy/verify-compose.sh proxy       # + Caddy: /health through TLS, server not published outside loopback
#   deploy/verify-compose.sh exclusive   # seaweedfs + rustfs together fail on the port
#   deploy/verify-compose.sh all
# Optional: EXTRA_CA_DIR=<dir with .crt> to build behind a TLS-inspecting proxy.
set -euo pipefail

cd "$(dirname "$0")"
work="$(mktemp -d)"
env_file="$work/test.env"
project="dcverify"

cat > "$env_file" <<EOF
POSTGRES_PASSWORD=test-password
BLOBSTORE_ACCESS_KEY=test-access
BLOBSTORE_SECRET_KEY=test-secret-test-secret
POSTGRES_PORT=${VERIFY_POSTGRES_PORT:-25432}
BLOBSTORE_S3_PORT=${VERIFY_S3_PORT:-29000}
SERVER_PORT=${VERIFY_SERVER_PORT:-28080}
SERVER_BIND=127.0.0.1
PROXY_HTTP_PORT=${VERIFY_HTTP_PORT:-28081}
PROXY_HTTPS_PORT=${VERIFY_HTTPS_PORT:-28443}
DOMAIN=localhost
NETWORK_FORWARDED_HEADERS_ENABLED=true
EOF

compose() { docker compose -p "$project" --env-file "$env_file" "$@"; }
fail() { echo "FAIL: $*" >&2; exit 1; }
cleanup() {
  compose --profile rustfs --profile seaweedfs --profile proxy down -v --remove-orphans >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

build_flag="--build"
if [[ -n "${EXTRA_CA_DIR:-}" ]]; then
  # `docker compose build` has no --build-context flag: build the image once with docker and let compose reuse it.
  docker build --build-context "extra-ca=$EXTRA_CA_DIR" -f ../src/Server/DeviceCloud.Host/Dockerfile \
    --build-arg VERSION=0.0.0-dev -t devicecloud-server:0.0.0-dev .. >/dev/null
  build_flag="--no-build"
fi

check_config() {
  echo "== config: missing POSTGRES_PASSWORD fails naming the variable"
  grep -v '^POSTGRES_PASSWORD=' "$env_file" > "$work/incomplete.env"
  if out="$(docker compose --env-file "$work/incomplete.env" config -q 2>&1)"; then fail "config passed without POSTGRES_PASSWORD"; fi
  grep -q 'POSTGRES_PASSWORD' <<<"$out" || fail "error does not name POSTGRES_PASSWORD: $out"

  echo "== config: every profile renders"
  compose config -q
  for profile in rustfs seaweedfs proxy; do compose --profile "$profile" config -q; done
  compose --profile rustfs --profile proxy config -q
  echo "== config: OBSERVABILITY_OTLP_ENABLED reaches the server as Observability__Otlp__Enabled"
  { cat "$env_file"; echo "OBSERVABILITY_OTLP_ENABLED=true"; } > "$work/otlp.env"
  docker compose --env-file "$work/otlp.env" config | grep -q 'Observability__Otlp__Enabled: "true"' \
    || fail "OBSERVABILITY_OTLP_ENABLED=true does not render Observability__Otlp__Enabled: \"true\""
  echo "== config: both blobstore profiles are documented as exclusive"
  grep -q 'MUTUALLY EXCLUSIVE' docker-compose.yml || fail "docker-compose.yml does not document the exclusion"
  compose --profile rustfs --profile seaweedfs config -q
  echo "config OK"
}

wait_health() { # url, extra curl args...
  local url="$1"; shift
  for _ in $(seq 1 30); do
    if [[ "$(curl -s -o /dev/null -w '%{http_code}' "$@" "$url" || true)" == 200 ]]; then return 0; fi
    sleep 1
  done
  fail "$url did not answer 200"
}

check_stack() {
  echo "== stack: rustfs up --wait"
  compose --profile rustfs up -d $build_flag --wait
  wait_health "http://127.0.0.1:${VERIFY_SERVER_PORT:-28080}/health"
  local cid; cid="$(compose ps -q devicecloud-server)"
  for svc in postgres blobstore-rustfs devicecloud-server; do
    [[ "$(docker inspect -f '{{.State.Health.Status}}' "$(compose ps -q "$svc")" 2>/dev/null || echo none)" =~ healthy|none ]] || fail "$svc not healthy"
  done
  [[ "$(docker inspect -f '{{.State.Health.Status}}' "$cid")" == healthy ]] || fail "server not healthy"

  echo "== stack: runs as non-root with a read-only filesystem"
  [[ "$(compose exec -T devicecloud-server id -u)" != 0 ]] || fail "server runs as root"
  if compose exec -T devicecloud-server touch /app/should-fail 2>/dev/null; then fail "wrote outside the volumes"; fi
  compose exec -T devicecloud-server touch /var/lib/devicecloud/staging/ok || fail "cannot write the staging volume"
  compose exec -T devicecloud-server touch /var/lib/devicecloud/data/ok || fail "cannot write the data volume"
  echo "stack OK"
  compose --profile rustfs down -v --remove-orphans >/dev/null
}

check_waits_for_postgres() {
  echo "== server waits for PostgreSQL"
  compose --profile rustfs config | awk '/devicecloud-server:/,0' | grep -q 'condition: service_healthy' || fail "depends_on postgres is not service_healthy"
  echo "depends_on OK"
}

check_proxy() {
  echo "== proxy: rustfs + proxy up --wait"
  compose --profile rustfs --profile proxy up -d $build_flag --wait
  wait_health "https://localhost:${VERIFY_HTTPS_PORT:-28443}/health" -k --resolve "localhost:${VERIFY_HTTPS_PORT:-28443}:127.0.0.1"
  local binding
  binding="$(docker inspect -f '{{json .NetworkSettings.Ports}}' "$(compose ps -q devicecloud-server)")"
  grep -q '"HostIp":"127.0.0.1"' <<<"$binding" || fail "server is published beyond loopback: $binding"
  grep -q '"HostIp":"0.0.0.0"' <<<"$binding" && fail "server is published on all interfaces: $binding"
  [[ "$(docker inspect -f '{{(index .NetworkSettings.Networks "'"$project"'_default").IPAddress}}' "$(compose ps -q caddy)")" == 172.28.0.10 ]] || fail "Caddy has not the fixed IP"
  echo "== proxy: with the server down, Caddy logs never contain the ticket"
  compose stop devicecloud-server >/dev/null
  curl -sk -o /dev/null --resolve "localhost:${VERIFY_HTTPS_PORT:-28443}:127.0.0.1" "https://localhost:${VERIFY_HTTPS_PORT:-28443}/api/content/TICKETSECRET?x=1&t=TICKETSECRET" || true
  sleep 1
  local caddy_logs; caddy_logs="$(compose logs --no-color caddy 2>&1)"
  grep -q 'TICKETSECRET' <<<"$caddy_logs" && fail "Caddy logged the ticket: $(grep TICKETSECRET <<<"$caddy_logs" | head -3)"
  grep -q 'api/content' <<<"$caddy_logs" || echo "note: the failed request left no log line mentioning the route"
  echo "proxy OK"
  compose --profile rustfs --profile proxy down -v --remove-orphans >/dev/null
}

check_exclusive() {
  echo "== exclusive: seaweedfs + rustfs together fail on the S3 port"
  if out="$(compose --profile rustfs --profile seaweedfs up -d 2>&1)"; then fail "both blobstores started"; fi
  if grep -qiE 'Too Many Requests|failed to resolve|pull access denied|no such host' <<<"$out"; then
    echo "SKIP: the seaweedfs image could not be pulled here, the port conflict was not exercised"; return 0
  fi
  grep -qiE 'port is already allocated|address already in use|bind' <<<"$out" || fail "failure is not about the port: $out"
  echo "exclusive OK"
}

case "${1:-config}" in
  config) check_config ;;
  stack) check_config; check_waits_for_postgres; check_stack ;;
  proxy) check_proxy ;;
  exclusive) check_exclusive ;;
  all) check_config; check_waits_for_postgres; check_stack; check_proxy; check_exclusive ;;
  *) echo "unknown scenario: $1" >&2; exit 2 ;;
esac
