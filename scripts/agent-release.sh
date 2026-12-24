#!/usr/bin/env bash
# Release of the agent packages (issue 0209): public key, requirements, manifest, minisign signatures and verification.
#
#   agent-release.sh public-key FILE
#   agent-release.sh check-release --public-key-file FILE --has-secret true|false --has-password true|false
#   agent-release.sh manifest --version X.Y.Z --dir DIR [--published-at RFC3339]
#   agent-release.sh sign     --version X.Y.Z --dir DIR --public-key-file FILE
#   agent-release.sh verify   --version X.Y.Z --dir DIR --public-key-file FILE
#
# sign takes the private key from MINISIGN_SECRET_KEY (its content) or MINISIGN_SECRET_KEY_FILE, and its password from
# MINISIGN_PASSWORD; without that variable it is asked once on the terminal (or read from the standard input). Neither goes in an argument nor in the output.
set -euo pipefail
umask 077

die() { echo "agent-release: $*" >&2; exit 1; }

repository=$(cd "$(dirname "$0")/.." && pwd)
manifest_name=release-manifest.json

# The key line of a minisign .pub file, or nothing while there is none.
public_key() {
  [ -f "$1" ] || return 0
  tr -d '\r' < "$1" | grep -xE 'RW[A-Za-z0-9+/]{54}' | head -n 1 || true
}

how_to() {
  cat >&2 <<'HELP'

Para publicar una release hacen falta la clave pública real y la privada como secreto:
  1. En tu equipo, fuera del repositorio: minisign -G -p minisign.pub -s <carpeta segura>/minisign.key
  2. Copia minisign.pub sobre installers/agent-signing-key.pub y haz commit (solo la pública).
  3. GitHub, Settings > Secrets and variables > Actions, crea MINISIGN_SECRET_KEY (el contenido completo de
     minisign.key) y MINISIGN_PASSWORD (su contraseña).
No pegues nunca la clave privada ni su contraseña en un chat, un issue o un commit. Más detalle, y cómo firmar en
local, en docs/setup/release-signing.md.
HELP
}

check_release() {
  [ -n "$(public_key "$key_file")" ] || { echo "agent-release: No hay clave pública de firma en $key_file (es el marcador provisional o no es una clave minisign)." >&2; how_to; exit 1; }
  if head -n 1 "$key_file" | grep -qiE 'test|provisional' || public_key "$key_file" | grep -qi 'testOnly'; then
    echo "agent-release: $key_file contiene una clave de pruebas o provisional: una clave de pruebas nunca firma una release." >&2
    how_to
    exit 1
  fi
  [ "$has_secret" = true ] || { echo "agent-release: Falta el secreto MINISIGN_SECRET_KEY (la clave privada)." >&2; how_to; exit 1; }
  [ "$has_password" = true ] || { echo "agent-release: Falta el secreto MINISIGN_PASSWORD (la contraseña de la clave privada)." >&2; how_to; exit 1; }
}

# product os arch kind fileName, one package per line.
expected() {
  echo "devicecloud-agent-pc windows x64 msi devicecloud-agent-$version-x64.msi"
  echo "devicecloud-agent-pc linux x64 deb devicecloud-agent_${version}_amd64.deb"
  echo "devicecloud-agent-pc linux x64 tar.gz devicecloud-agent-$version-linux-x64.tar.gz"
}

# The protocol of the server of this same commit.
protocol() {
  sed -n "s/.*const int $1 = \([0-9]*\);.*/\1/p" "$repository/src/Server/Inbound/DeviceCloud.Api/Backup/ProtocolVersion.cs"
}

manifest() {
  local current minimum product os arch kind name hash packages=''
  current=$(protocol Current)
  minimum=$(protocol Minimum)
  if [ -z "$current" ] || [ -z "$minimum" ]; then die "cannot read the protocol version of the server"; fi
  while read -r product os arch kind name; do
    [ -f "$dir/$name" ] || die "the package $name is missing in $dir"
    hash=$(sha256sum < "$dir/$name" | cut -d' ' -f1)
    packages+=$(jq -n --arg product "$product" --arg os "$os" --arg arch "$arch" --arg kind "$kind" --arg name "$name" \
      --argjson size "$(stat -c %s "$dir/$name")" --arg sha256 "sha256:$hash" \
      '{product: $product, os: $os, arch: $arch, kind: $kind, fileName: $name, size: $size, sha256: $sha256,
        signatureFileName: ($name + ".minisig")}')
  done < <(expected)
  jq -s --arg version "$version" --arg date "${published_at:-$(date -u +%Y-%m-%dT%H:%M:%SZ)}" \
    --argjson current "$current" --argjson minimum "$minimum" \
    '{version: $version, publishedAt: $date, protocol: {current: $current, minimum: $minimum}, packages: .}' \
    <<< "$packages" > "$dir/$manifest_name"
  chmod 644 "$dir/$manifest_name"
}

sign() {
  local key name secret password=${MINISIGN_PASSWORD:-}
  key=$(public_key "$key_file")
  [ -n "$key" ] || die "there is no public key in $key_file"
  [ -f "$dir/$manifest_name" ] || die "there is no $manifest_name in $dir: run manifest first"
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
  secret=${MINISIGN_SECRET_KEY_FILE:-}
  if [ -z "$secret" ]; then
    [ -n "${MINISIGN_SECRET_KEY:-}" ] || die "set MINISIGN_SECRET_KEY or MINISIGN_SECRET_KEY_FILE"
    secret=$work/secret.key
    printf '%s\n' "$MINISIGN_SECRET_KEY" > "$secret"
  fi
  unset MINISIGN_SECRET_KEY MINISIGN_PASSWORD
  # Typed once for all the files. It stays in this shell: minisign gets it through a pipe written by a builtin.
  if [ -z "$password" ]; then
    if [ -t 0 ]; then
      IFS= read -rsp 'Contraseña de la clave privada: ' password
      echo >&2
    else
      IFS= read -r password || true
    fi
  fi
  # Signatures go to the scratch folder and replace the old ones only if every one verifies with the public key.
  # minisign writes its own "Password:" for each file even when piped: its messages are shown only if it fails.
  # The list comes on its own descriptor, so that nothing inside the loop can consume it.
  while read -r -u 3 name; do
    [ -f "$dir/$name" ] || die "the package $name is missing in $dir"
    local trusted="devicecloud-agent $version $name"
    printf '%s\n' "$password" | minisign -S -s "$secret" -m "$dir/$name" -x "$work/$name.minisig" -t "$trusted" >/dev/null 2>"$work/minisign.log" ||
      { cat "$work/minisign.log" >&2; die "cannot sign $name (wrong password or damaged private key)"; }
    minisign -Vm "$dir/$name" -x "$work/$name.minisig" -P "$key" >/dev/null 2>&1 ||
      die "la clave privada no corresponde a la pública de $key_file ($name)"
  done 3< <(expected | awk '{print $5}'; echo "$manifest_name")
  chmod 644 "$work"/*.minisig
  mv "$work"/*.minisig "$dir/"
}

check_signature() { # file name, key
  [ -f "$dir/$1" ] || die "$1 is missing"
  [ -f "$dir/$1.minisig" ] || die "the signature $1.minisig is missing"
  minisign -Vm "$dir/$1" -P "$2" >/dev/null 2>&1 || die "the signature of $1 does not verify: the file or its signature changed"
}

verify() {
  local key product os arch kind name entry
  key=$(public_key "$key_file")
  [ -n "$key" ] || die "there is no public key in $key_file"
  # The manifest first: nothing it says is used before its signature is checked.
  check_signature "$manifest_name" "$key"
  jq -e --arg version "$version" '.version == $version and (.packages | length) == 3' "$dir/$manifest_name" >/dev/null ||
    die "$manifest_name is not the one of version $version with its three packages"
  while read -r product os arch kind name; do
    check_signature "$name" "$key"
    entry=$(printf '%s %s %s %s %s %s sha256:%s %s.minisig' "$product" "$os" "$arch" "$kind" "$name" \
      "$(stat -c %s "$dir/$name")" "$(sha256sum < "$dir/$name" | cut -d' ' -f1)" "$name")
    jq -r '.packages[] | "\(.product) \(.os) \(.arch) \(.kind) \(.fileName) \(.size) \(.sha256) \(.signatureFileName)"' \
      "$dir/$manifest_name" | grep -qxF -- "$entry" || die "$name does not match $manifest_name"
  done < <(expected)
}

command=${1:-}
[ $# -gt 0 ] && shift
if [ "$command" = public-key ]; then public_key "${1:?}"; exit 0; fi

version="" dir="" key_file="" published_at="" has_secret="" has_password=""
while [ $# -gt 0 ]; do
  case $1 in
    --version) version=${2:?}; shift 2 ;;
    --dir) dir=${2:?}; shift 2 ;;
    --public-key-file) key_file=${2:?}; shift 2 ;;
    --published-at) published_at=${2:?}; shift 2 ;;
    --has-secret) has_secret=${2:?}; shift 2 ;;
    --has-password) has_password=${2:?}; shift 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done

case $command in
  check-release) [ -n "$key_file" ] || die "--public-key-file is required"; check_release ;;
  manifest | sign | verify)
    [[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || die "--version must be X.Y.Z or X.Y.Z-pre"
    [ -d "$dir" ] || die "--dir is required"
    [ "$command" = manifest ] || [ -n "$key_file" ] || die "--public-key-file is required"
    "$command"
    ;;
  *) die "unknown command: ${command:-(none)}" ;;
esac
