#!/usr/bin/env bash
# Runs `:engine:serverContractTest` against a real server: the image of src/Server/DeviceCloud.Host/Dockerfile with PostgreSQL and
# the FileSystem blob store. Only the containers and the network created here are removed at the end.
#
#   DC_CONTRACT_SERVER_IMAGE  an image already built, used as it is
#   EXTRA_CA_DIR              folder with the *.crt of a TLS proxy, for the image build
set -euo pipefail

android="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$android/../../../.." && pwd)"
name="dc-android-contract-$$"
image="${DC_CONTRACT_SERVER_IMAGE:-devicecloud-server:android-contract}"
work="$(mktemp -d)"

cleanup() {
  status=$?
  if [ "$status" -ne 0 ]; then
    docker logs "$name-server" 2>&1 | sed 's/Installation code: .*/Installation code: [redacted]/' | tail -n 40 || true
  fi
  docker rm -f -v "$name-server" "$name-postgres" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

if [ -z "${DC_CONTRACT_SERVER_IMAGE:-}" ]; then
  build=(build -q -f "$repo/src/Server/DeviceCloud.Host/Dockerfile" --build-arg VERSION=0.0.0-contract -t "$image")
  if [ -n "${EXTRA_CA_DIR:-}" ]; then build+=(--build-context "extra-ca=$EXTRA_CA_DIR"); fi
  docker "${build[@]}" "$repo"
fi

docker run --rm --network none --user "$(id -u):$(id -g)" -v "$work:/out" "$image" \
  keyring create-certificate --out /out/dataprotection.pfx >/dev/null

password="$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"
# The registry fails now and then (a 502 in CI): the download is tried again, and the last failure is the one that stops the script.
for attempt in 1 2 3; do
  docker image inspect postgres:17-alpine >/dev/null 2>&1 && break
  docker pull -q postgres:17-alpine >/dev/null && break
  [ "$attempt" = 3 ] && exit 1
  sleep 10
done
docker network create "$name" >/dev/null
docker run -d --name "$name-postgres" --network "$name" --network-alias postgres \
  -e POSTGRES_DB=devicecloud -e POSTGRES_USER=devicecloud -e "POSTGRES_PASSWORD=$password" postgres:17-alpine >/dev/null
# Over TCP: the server of the initialization only listens on the socket.
for _ in $(seq 1 60); do
  docker exec "$name-postgres" pg_isready -h 127.0.0.1 -U devicecloud >/dev/null 2>&1 && break
  sleep 1
done

port="$(python3 -I -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')"
url="http://localhost:$port"
# Created, then given the certificate, then started: the file does not need to be readable through a mount.
docker create --name "$name-server" --network "$name" -p "127.0.0.1:$port:8080" \
  -e "ConnectionStrings__DeviceCloud=Host=postgres;Database=devicecloud;Username=devicecloud;Password=$password" \
  -e Ingest__Staging__RootPath=/var/lib/devicecloud/staging \
  -e Storage__DataPath=/var/lib/devicecloud/data \
  -e Storage__BlobStore__Provider=FileSystem \
  -e Storage__BlobStore__FileSystem__RootPath=/var/lib/devicecloud/data/blobs \
  -e "Identity__PublicUrls__0=$url" \
  -e Identity__RateLimitPerMinute=1000 \
  -e Backup__ProtocolRequestsPerMinute=6000 \
  -e Backup__MaxRunsPerDevicePerDay=1000 \
  -e Ingest__InteractiveTusRequestsPerMinute=60000 \
  -e DataProtection__CertificatePath=/run/secrets/dataprotection_cert \
  "$image" >/dev/null
mkdir -p "$work/root/run/secrets"
cp "$work/dataprotection.pfx" "$work/root/run/secrets/dataprotection_cert"
chmod 644 "$work/root/run/secrets/dataprotection_cert"
docker cp "$work/root/run" "$name-server:/"
docker start "$name-server" >/dev/null

for _ in $(seq 1 120); do
  curl -fsS --noproxy '*' "$url/health" >/dev/null 2>&1 && break
  sleep 1
done
curl -fsS --noproxy '*' "$url/health" >/dev/null

code="$(docker logs "$name-server" 2>&1 | grep -oE 'Installation code: [0-9A-Z-]{14}' | tail -n 1 | awk '{print $3}')"
[ -n "$code" ]

cd "$android"
DC_CONTRACT_SERVER_URL="$url" DC_CONTRACT_INSTALLATION_CODE="$code" ./gradlew :engine:serverContractTest "$@"
