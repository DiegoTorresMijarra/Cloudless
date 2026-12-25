#!/usr/bin/env bash
# Smoke test of the server image with the agent packages (issue 0209): starts the image with PostgreSQL, completes the setup,
# signs in and checks that GET /api/agent-releases offers exactly what release-manifest.json says, and that a download matches.
#
#   scripts/smoke-server-image.sh <image> <packages-dir> <public-key-file>
#
# Needs docker, curl, jq and openssl. Everything it creates has its own name and is removed on exit. SMOKE_PORT (18209).
set -euo pipefail
image=${1:?usage: smoke-server-image.sh <image> <packages-dir> <public-key-file>}
packages=${2:?packages folder}
public_key=$("$(dirname "$0")/agent-release.sh" public-key "${3:?public key file}")
port=${SMOKE_PORT:-18209}
url=http://localhost:$port
name=dc-smoke-$$
work=$(mktemp -d)
cleanup() {
  docker rm -f "$name-server" "$name-db" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT
fail() { echo "smoke: $*" >&2; docker logs --tail 40 "$name-server" >&2 2>/dev/null || true; exit 1; }
wait_for() { # seconds, command...
  local left=$1
  shift
  until "$@" >/dev/null 2>&1; do
    left=$((left - 1))
    [ "$left" -gt 0 ] || return 1
    sleep 1
  done
}

password=$(openssl rand -hex 16)
docker network create "$name" >/dev/null
docker run -d --name "$name-db" --network "$name" -e POSTGRES_USER=devicecloud -e "POSTGRES_PASSWORD=$password" \
  -e POSTGRES_DB=devicecloud postgres:17-alpine >/dev/null
wait_for 60 docker exec "$name-db" pg_isready -h 127.0.0.1 -U devicecloud || fail "PostgreSQL did not start"

# Throwaway Data Protection certificate (ADR-0046), created by the image as deploy/init-secrets.sh does.
mkdir "$work/secrets"
chmod 777 "$work/secrets"
docker run --rm --network none --user 1654:1654 -v "$work/secrets:/out" "$image" keyring create-certificate --out /out/ring.pfx >/dev/null
docker run -d --name "$name-server" --network "$name" -p "127.0.0.1:$port:8080" \
  -e "ConnectionStrings__DeviceCloud=Host=$name-db;Port=5432;Database=devicecloud;Username=devicecloud;Password=$password" \
  -e Storage__BlobStore__Provider=FileSystem -e Storage__BlobStore__FileSystem__RootPath=/var/lib/devicecloud/data/blobs \
  -e "Identity__PublicUrls__0=$url" -e DataProtection__CertificatePath=/run/secrets/ring.pfx \
  -v "$work/secrets/ring.pfx:/run/secrets/ring.pfx:ro" "$image" >/dev/null
wait_for 90 curl -fsS "$url/health" || fail "the server did not answer /health"

code=""
read_code() { code=$(docker logs "$name-server" 2>&1 | grep -oE 'Installation code: [0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}' | tail -n 1 | awk '{print $3}'); [ -n "$code" ]; }
wait_for 30 read_code || fail "no installation code in the logs"
user_password="Pw-$(openssl rand -hex 12)"
jar=$work/cookies
post_json() { curl -sS --fail-with-body -c "$jar" -b "$jar" -H 'content-type: application/json' --data-binary @- "$url$1"; }
jq -n --arg c "$code" --arg p "$user_password" '{installationCode: $c, userName: "smoke", displayName: "Smoke", password: $p}' |
  post_json /api/setup >"$work/answer" || fail "setup failed: $(cat "$work/answer")"
jq -n --arg p "$user_password" '{userName: "smoke", password: $p}' | post_json /api/auth/login >/dev/null || fail "login failed"

# Authorization code with PKCE, as the PWA does.
verifier=$(openssl rand -hex 32)
challenge=$(printf '%s' "$verifier" | openssl dgst -sha256 -binary | openssl base64 -A | tr '+/' '-_' | tr -d '=')
location=$(curl -sS -b "$jar" -o /dev/null -w '%{redirect_url}' -G "$url/connect/authorize" \
  --data-urlencode client_id=devicecloud-pwa --data-urlencode "redirect_uri=$url/auth/callback" --data-urlencode response_type=code \
  --data-urlencode 'scope=openid profile offline_access dc.api' --data-urlencode "code_challenge=$challenge" \
  --data-urlencode code_challenge_method=S256 --data-urlencode "state=$(openssl rand -hex 8)")
auth_code=$(printf '%s' "$location" | sed -n 's/.*[?&]code=\([^&]*\).*/\1/p')
[ -n "$auth_code" ] || fail "/connect/authorize gave no code"
token=$(curl -fsS "$url/connect/token" --data-urlencode grant_type=authorization_code --data-urlencode client_id=devicecloud-pwa \
  --data-urlencode "code=$auth_code" --data-urlencode "code_verifier=$verifier" --data-urlencode "redirect_uri=$url/auth/callback" |
  jq -er .access_token) || fail "no access token"

curl -fsS -H "authorization: Bearer $token" "$url/api/agent-releases" > "$work/catalog.json" || fail "GET /api/agent-releases failed"
offered='{version, protocol, packages: [.packages[] | {product, os, arch, kind, fileName, size, sha256, androidVersionCode, androidMinSdk, signingCertificateSha256}] | sort_by(.fileName)}'
if ! diff <(jq -S "$offered" "$packages/release-manifest.json") <(jq -S "$offered" "$work/catalog.json"); then
  fail "the catalogue of the image does not match the manifest"
fi
[ "$(jq -r .signingPublicKey "$work/catalog.json")" = "$public_key" ] || fail "the image does not offer the expected public key"
while read -r download signature file; do
  curl -fsS -H "authorization: Bearer $token" -o "$work/$file" "$url$download" || fail "cannot download $file"
  curl -fsS -H "authorization: Bearer $token" -o "$work/$file.minisig" "$url$signature" || fail "cannot download $file.minisig"
  minisign -Vm "$work/$file" -x "$work/$file.minisig" -P "$public_key" >/dev/null || fail "$file does not verify after the download"
done < <(jq -r '.packages[] | "\(.downloadUrl) \(.signatureUrl) \(.fileName)"' "$work/catalog.json")
echo "smoke: the image offers $(jq '.packages | length' "$work/catalog.json") packages of version $(jq -r .version "$work/catalog.json"), all verified"
