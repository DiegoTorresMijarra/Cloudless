#!/usr/bin/env bash
# Generates the installation certificate of the Data Protection ring (ADR-0046, issue 0448) ONCE:
#   deploy/init-secrets.sh            # writes deploy/secrets/dataprotection.pfx if it does not exist yet
# It never overwrites an existing certificate: losing it makes the ring unreadable (see README.md, «Certificado del anillo»).
#
# The certificate is created by the server image itself (`keyring create-certificate`, RSA 3072, PFX without password),
# running as the non-root user of the container (uid 1654), so the file ends owned by 1654 with mode 0400: the server
# can read it through the compose secret and nobody else on the machine can. Copying it for the backup needs sudo.
#
# Optional:
#   SECRETS_DIR=<dir>          where to write dataprotection.pfx (default: deploy/secrets, git-ignored)
#   DEVICECLOUD_IMAGE=<image>  image to run (default: devicecloud-server:$SERVER_VERSION, built here if missing)
#   EXTRA_CA_DIR=<dir>         dir with .crt to build the image behind a TLS-inspecting proxy
set -euo pipefail

cd "$(dirname "$0")"
secrets_dir="${SECRETS_DIR:-./secrets}"
cert_name="dataprotection.pfx"
container_uid="1654:1654" # user "app" of the runtime image (Dockerfile), same as `user:` in docker-compose.yml

if [[ -z "${SERVER_VERSION:-}" && -f .env ]]; then
  SERVER_VERSION="$(sed -n 's/^SERVER_VERSION=//p' .env | tail -n1)"
fi
image="${DEVICECLOUD_IMAGE:-devicecloud-server:${SERVER_VERSION:-0.0.0-dev}}"

if [[ -e "$secrets_dir/$cert_name" ]]; then
  echo "$secrets_dir/$cert_name already exists: it is never overwritten. Nothing to do."
  exit 0
fi

if ! docker image inspect "$image" >/dev/null 2>&1; then
  echo "Building $image (needed to generate the certificate)..."
  build_args=(-f ../src/Server/DeviceCloud.Host/Dockerfile --build-arg "VERSION=${SERVER_VERSION:-0.0.0-dev}" -t "$image")
  [[ -n "${EXTRA_CA_DIR:-}" ]] && build_args+=(--build-context "extra-ca=$EXTRA_CA_DIR")
  docker build "${build_args[@]}" .. >/dev/null
fi

mkdir -p "$secrets_dir"
chmod 700 "$secrets_dir"
# The container user (1654) writes into a scratch directory; the file is then moved, keeping its owner and mode 0400.
scratch="$(mktemp -d "$secrets_dir/.init-XXXXXX")"
trap 'rm -rf "$scratch"' EXIT
chmod 777 "$scratch"

docker run --rm --network none --read-only --tmpfs /tmp --user "$container_uid" \
  -v "$(cd "$scratch" && pwd):/out" "$image" keyring create-certificate --out "/out/$cert_name"

# mv -n: if another run created it in the meantime, the existing certificate wins.
mv -n "$scratch/$cert_name" "$secrets_dir/$cert_name"
[[ -e "$scratch/$cert_name" ]] && { echo "$secrets_dir/$cert_name appeared meanwhile; the new one was discarded." >&2; exit 1; }
echo "Certificate written to $secrets_dir/$cert_name. Make the backup copy NOW (deploy/README.md, «Certificado del anillo»)."
