#!/usr/bin/env bash
# A Device Cloud server for the manual tests, with HTTPS on the LAN and apart from any other installation: its own compose
# project, volumes, passwords and certificate (tests/Manual/.lan/, git-ignored).
#
#   tests/Manual/lan-server.sh up <LAN address> [free %]   build and start; leaves the CA in .lan/device-cloud-ca.crt. With a
#       percentage (1-50), the health panel warns when less than that is free (default 10)
#   tests/Manual/lan-server.sh code               installation code of the first start
#   tests/Manual/lan-server.sh compose <args...>  any docker compose order on this server (logs, stop, start...)
#   tests/Manual/lan-server.sh cut [cycles] [down_s] [up_s]   network cuts (10, 20 and 60)
#   tests/Manual/lan-server.sh destroy            stop it and delete its data
#
# DC_MANUAL_HTTPS_PORT (443) must stay 443 for the app: change it only if another service uses the port.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
state="$here/.lan"
env_file="$state/env"
project=devicecloud-manual

usage() { sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 1; }
need_env() { [[ -f "$env_file" ]] || { echo "Start it first: $0 up <LAN address>" >&2; exit 1; }; }
dc() {
  docker compose -p "$project" --env-file "$env_file" --project-directory "$root/deploy" \
    -f "$root/deploy/docker-compose.yml" -f "$here/compose.lan.yml" --profile proxy "$@"
}
secret() { od -An -N24 -tx1 /dev/urandom | tr -d ' \n'; }

case "${1:-}" in
  up)
    ip="${2:-}"
    [[ "$ip" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || usage
    free="${3:-10}"
    [[ "$free" =~ ^[0-9]+$ && "$free" -ge 1 && "$free" -le 50 ]] || usage
    port="${DC_MANUAL_HTTPS_PORT:-443}"
    url="https://$ip"; [[ "$port" == 443 ]] || url="$url:$port"
    mkdir -p "$state"; chmod 700 "$state"
    if [[ ! -f "$env_file" ]]; then
      (umask 077; printf 'POSTGRES_PASSWORD=%s\nBLOBSTORE_ACCESS_KEY=%s\nBLOBSTORE_SECRET_KEY=%s\n' \
        "$(secret)" "$(secret)" "$(secret)" > "$env_file")
    fi
    # The passwords stay; the address may change from one day to another.
    sed -i '/^\(DOMAIN\|PUBLIC_URL\|SERVER_\|POSTGRES_PORT\|INTERNAL_\|PROXY_\|NETWORK_\|MANUAL_\|DATAPROTECTION_\)/d' "$env_file"
    cat >> "$env_file" <<ENV
DOMAIN=$ip
PUBLIC_URL=$url
SERVER_VERSION=0.0.0-manual
SERVER_PORT=18080
POSTGRES_PORT=15432
INTERNAL_SUBNET=172.29.77.0/24
PROXY_IP=172.29.77.10
PROXY_HTTP_PORT=${DC_MANUAL_HTTP_PORT:-80}
PROXY_HTTPS_PORT=$port
NETWORK_FORWARDED_HEADERS_ENABLED=true
MANUAL_FREE_SPACE_WARN_PERCENT=$free
DATAPROTECTION_CERT_FILE=$state/dataprotection.pfx
ENV
    build=(-f "$root/src/Server/DeviceCloud.Host/Dockerfile" --build-arg VERSION=0.0.0-manual -t devicecloud-server:0.0.0-manual)
    [[ -n "${EXTRA_CA_DIR:-}" ]] && build+=(--build-context "extra-ca=$EXTRA_CA_DIR")
    docker build "${build[@]}" "$root"
    SECRETS_DIR="$state" SERVER_VERSION=0.0.0-manual "$root/deploy/init-secrets.sh"
    dc up -d --no-build
    for _ in $(seq 60); do
      dc cp caddy:/data/caddy/pki/authorities/local/root.crt "$state/device-cloud-ca.crt" >/dev/null 2>&1 \
        && curl -fsS --max-time 5 --cacert "$state/device-cloud-ca.crt" "$url/health" >/dev/null 2>&1 \
        && { echo "Ready: $url   CA: $state/device-cloud-ca.crt"; exit 0; }
      sleep 2
    done
    echo "The server does not answer at $url. See: $0 compose logs --tail 50" >&2
    exit 1 ;;
  code)
    need_env
    dc logs devicecloud-server | grep -A1 'Installation code' | tail -2 ;;
  compose)
    need_env; shift; dc "$@" ;;
  cut)
    need_env; shift
    # Caddy, not the server: the phone loses the connection as it would with the Wi-Fi. It goes back with the same address,
    # the only one whose forwarded headers the server takes.
    cycles="${1:-10}"; down="${2:-20}"; up="${3:-60}"
    caddy="$(dc ps -q caddy)"; net="${project}_default"
    back() { docker network connect --ip 172.29.77.10 --alias caddy "$net" "$caddy" 2>/dev/null || true; }
    trap back EXIT
    for i in $(seq "$cycles"); do
      echo "$(date -Is) cycle=$i DOWN ${down}s" | tee -a "$state/cuts.log"
      docker network disconnect "$net" "$caddy"
      sleep "$down"
      back
      echo "$(date -Is) cycle=$i UP   ${up}s" | tee -a "$state/cuts.log"
      sleep "$up"
    done ;;
  destroy)
    need_env
    read -rp "Delete the server of the manual tests and ALL its data? Type yes: " answer
    [[ "$answer" == yes ]] || exit 1
    dc down -v
    rm -rf "$state" ;;
  *) usage ;;
esac
