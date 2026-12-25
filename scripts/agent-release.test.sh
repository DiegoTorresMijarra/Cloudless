#!/usr/bin/env bash
# Tests of scripts/agent-release.sh (issue 0209). Needs minisign and jq. Every key is made here, encrypted, and thrown away.
set -u
here=$(cd "$(dirname "$0")" && pwd)
script=$here/agent-release.sh
command -v minisign >/dev/null || { echo "minisign is needed" >&2; exit 2; }
command -v jq >/dev/null || { echo "jq is needed" >&2; exit 2; }
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0

check() { local what=$1; shift; if "$@" >"$work/out" 2>&1; then echo "ok   $what"; else echo "FAIL $what"; sed 's/^/     /' "$work/out" | head -5; failures=$((failures + 1)); fi; }
# The command has to fail AND say why.
refused() { # description, expected message, command...
  local what=$1 message=$2
  shift 2
  if "$@" >"$work/out" 2>&1; then echo "FAIL $what (accepted)"; failures=$((failures + 1))
  elif grep -qF -- "$message" "$work/out"; then echo "ok   $what"
  else echo "FAIL $what (no '$message')"; sed 's/^/     /' "$work/out" | head -5; failures=$((failures + 1)); fi
}

password="throwaway-$RANDOM$RANDOM"
keypair() { printf '%s\n%s\n' "$password" "$password" | minisign -G -f -p "$work/$1.pub" -s "$work/$1.key" >/dev/null 2>&1; }
keypair real
keypair other
key=$(tail -n 1 "$work/real.pub")
printf 'untrusted comment: TEST ONLY disposable key\n%s\n' "$key" > "$work/test.pub"
printf 'untrusted comment: PROVISIONAL - no release key yet\n' > "$work/provisional.pub"

echo "# public key"
check "the key is read from a minisign .pub file" test "$("$script" public-key "$work/real.pub" 2>/dev/null)" = "$key"
check "the provisional file has no key" test -z "$("$script" public-key "$work/provisional.pub" 2>&1)"
check "the repository has no private key" test -z "$(cd "$here/.." && git grep -lE 'minisign (encrypted )?secret key|untrusted comment: .*secret key' -- ':!scripts/agent-release*' ':!docs' 2>/dev/null)"

echo "# release requirements"
printf '# documented\n%s\n' "$(printf 'AB:%.0s' {1..31})AB" > "$work/cert.sha256"
printf '# PROVISIONAL - no release certificate yet\n' > "$work/no-cert.sha256"
require() { # key file, has secret, has password [, certificate file, has keystore, has keystore password]
  "$script" check-release --public-key-file "$1" --has-secret "$2" --has-password "$3" \
    --android-cert-file "${4:-$work/cert.sha256}" --has-keystore "${5:-true}" --has-keystore-password "${6:-true}"
}
check "a real key with both secrets is accepted" require "$work/real.pub" true true
refused "no public key yet" "No hay clave pública" require "$work/provisional.pub" true true
refused "no public key file" "No hay clave pública" require "$work/nothing.pub" true true
refused "a test key never signs a release" "de pruebas" require "$work/test.pub" true true
refused "no private key secret" "MINISIGN_SECRET_KEY" require "$work/real.pub" false true
refused "no password secret" "MINISIGN_PASSWORD" require "$work/real.pub" true false
refused "the message gives the steps" "minisign -G" require "$work/provisional.pub" false false
refused "no Android keystore secret" "ANDROID_KEYSTORE_BASE64" require "$work/real.pub" true true "$work/cert.sha256" false true
refused "no Android keystore password secret" "ANDROID_KEYSTORE_PASSWORD" require "$work/real.pub" true true "$work/cert.sha256" true false
refused "no documented certificate fingerprint" "huella" require "$work/real.pub" true true "$work/no-cert.sha256"
refused "the Android message gives the steps" "keytool -genkeypair" require "$work/real.pub" true true "$work/cert.sha256" false false

echo "# manifest, signatures and verification"
v=1.5.0
msi=devicecloud-agent-$v-x64.msi deb=devicecloud-agent_${v}_amd64.deb tgz=devicecloud-agent-$v-linux-x64.tar.gz
mkdir "$work/dist"
apk=devicecloud-android-$v.apk
for f in "$msi" "$deb" "$tgz" "$apk"; do echo "content of $f" > "$work/dist/$f"; done
certificate=$(tail -n 1 "$work/cert.sha256")
jq -n --arg c "$certificate" '{androidVersionCode: 10500, androidMinSdk: 29, signingCertificateSha256: $c}' > "$work/apk-info.json"
sign() { # dir, key name
  MINISIGN_SECRET_KEY=$(cat "$work/$2.key") MINISIGN_PASSWORD=$password "$script" sign --version $v --dir "$1" --public-key-file "$work/real.pub"
}
verify() { "$script" verify --version $v --dir "$1" --public-key-file "${2:-$work/real.pub}"; }
build() { "$script" manifest --version "$v" --dir "$1" --published-at 2026-12-01T10:00:00Z --apk-info "${2:-$work/apk-info.json}"; }

check "the manifest is generated" build "$work/dist"
check "the packages and the manifest are signed" sign "$work/dist" real
cp "$work/out" "$work/sign.log"
refute_in() { ! grep -qF -- "$1" "$2"; }
check "the password is not printed" refute_in "$password" "$work/sign.log"
check "the set verifies" verify "$work/dist"
check "minisign verifies every package with the public key" sh -c "cd '$work/dist' && for f in '$msi' '$deb' '$tgz' '$apk' release-manifest.json; do minisign -Vm \"\$f\" -P '$key' || exit 1; done"
# shellcheck disable=SC2016 # jq variables, not shell ones
check "the manifest has the format of backup.md 15.3" jq -e --arg f "$deb" '.version=="1.5.0" and .protocol.current>=.protocol.minimum
  and (.packages|length)==4 and (.packages[]|select(.fileName==$f)|.os=="linux" and .kind=="deb" and .arch=="x64"
  and .product=="devicecloud-agent-pc" and (.sha256|startswith("sha256:")) and .signatureFileName==$f+".minisig")' "$work/dist/release-manifest.json"
# shellcheck disable=SC2016 # jq variables, not shell ones
check "the APK is one more package, with its Android fields" jq -e --arg f "$apk" --arg c "$certificate" '.packages[]|select(.fileName==$f)
  |.product=="devicecloud-android" and .os=="android" and .arch=="universal" and .kind=="apk" and .signatureFileName==$f+".minisig"
  and .androidVersionCode==10500 and .androidMinSdk==29 and .signingCertificateSha256==$c' "$work/dist/release-manifest.json"
check "only the APK has Android fields" jq -e '[.packages[]|select(has("androidVersionCode"))]|length==1' "$work/dist/release-manifest.json"
refused "a signature with another key is refused" "no corresponde" sign "$work/dist" other

tampered() { rm -rf "$work/t"; cp -R "$work/dist" "$work/t"; }
for f in "$msi" "$deb" "$tgz" "$apk"; do
  tampered; echo x >> "$work/t/$f"
  refused "a changed package is detected: $f" "$f" verify "$work/t"
done
tampered; cp "$work/t/$msi.minisig" "$work/t/$deb.minisig"
refused "a changed signature is detected" "$deb" verify "$work/t"
tampered; rm "$work/t/$tgz.minisig"
refused "a missing signature is detected" "$tgz.minisig" verify "$work/t"
tampered; jq '.protocol.current = 9' "$work/dist/release-manifest.json" > "$work/t/release-manifest.json"
refused "a changed manifest is detected" "release-manifest.json" verify "$work/t"
tampered; echo x >> "$work/t/$deb"; build "$work/t" >/dev/null 2>&1
refused "a package and its manifest changed together are detected" "release-manifest.json" verify "$work/t"
tampered; rm "$work/t/$deb"
refused "a missing package is detected" "$deb" verify "$work/t"
refused "no manifest without all the packages" "$deb" build "$work/t"
tampered; rm "$work/t/$apk"
refused "no manifest without the APK" "$apk" build "$work/t"
tampered; jq 'del(.signingCertificateSha256)' "$work/apk-info.json" > "$work/incomplete.json"
refused "no manifest with an incomplete description of the APK" "apk-info" build "$work/t" "$work/incomplete.json"
jq '.androidVersionCode = 10400' "$work/apk-info.json" > "$work/stale.json"
refused "no manifest with the APK of another version" "versionCode" build "$work/t" "$work/stale.json"
refused "verification with another key fails" "release-manifest.json" verify "$work/dist" "$work/other.pub"

# By hand there is no MINISIGN_PASSWORD: the password is typed, once, on a real terminal.
typed() { # dir
  MINISIGN_SECRET_KEY_FILE="$work/real.key" PASSWORD="$password" python3 -I - "$script" sign --version $v --dir "$1" \
    --public-key-file "$work/real.pub" <<'PY'
import os, pty, select, sys, time
password = os.environ.pop("PASSWORD")
pid, terminal = pty.fork()
if pid == 0:
    os.execvp(sys.argv[1], sys.argv[1:])
output, answered, end = b"", 0, time.time() + 60
while time.time() < end:
    if not select.select([terminal], [], [], 1)[0]:
        continue
    try:
        chunk = os.read(terminal, 1024)
    except OSError:
        break
    if not chunk:
        break
    output += chunk
    prompts = output.count(b"assword:") + output.count("Contrase\u00f1a de la clave privada:".encode())
    if prompts > answered:
        time.sleep(0.3)
        os.write(terminal, (password + "\n").encode())
        answered = prompts
else:
    os.kill(pid, 9)
status = os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1])
print(output.decode(errors="replace").replace(password, "<the password was echoed>"))
print(f"exit={status} prompts={answered}")
sys.exit(status)
PY
}
tampered; rm "$work/t"/*.minisig
check "signing with a typed password" typed "$work/t"
cp "$work/out" "$work/typed.log"
check "the password is typed only once" grep -qx 'exit=0 prompts=1' "$work/typed.log"
check "the typed password is not echoed" refute_in "<the password was echoed>" "$work/typed.log"
check "what was signed by hand verifies" verify "$work/t"

echo "# rehearsal of the release with the test builds and a disposable key"
mkdir "$work/test-builds"
for f in devicecloud-agent-1.5.0-test-x64.msi devicecloud-agent_1.5.0_amd64-test.deb devicecloud-agent-1.5.0-linux-x64-test.tar.gz; do
  echo "$f" > "$work/test-builds/$f"
done
# The only part that needs the Android SDK: the rehearsal signs a real APK with a disposable keystore.
"$here/android-test-apk.sh" "$work/test-builds/app-release-unsigned.apk" 1.5.0 10500
check "the rehearsal signs and verifies the test builds" "$here/agent-release-rehearsal.sh" 1.5.0 "$work/test-builds" "$work/rehearsal"
check "its output verifies with its public key" "$script" verify --version 1.5.0 --dir "$work/rehearsal/packages" --public-key-file "$work/rehearsal/key.pub"
check "its APK verifies with the fingerprint of its keystore" "$here/android-release.sh" verify --apk "$work/rehearsal/packages/$apk" \
  --version 1.5.0 --cert-file "$work/rehearsal/certificate.sha256"
check "no private key is left behind" test -z "$(grep -rl 'encrypted secret key' "$work/rehearsal")"
check "no keystore is left behind" test -z "$(find "$work/rehearsal" -name '*.p12' -o -name '*.jks' -o -name '*.keystore')"
refused "a release refuses the rehearsal key" "de pruebas" "$script" check-release --public-key-file "$work/rehearsal/key.pub" \
  --has-secret true --has-password true --android-cert-file "$work/cert.sha256" --has-keystore true --has-keystore-password true
refused "a release refuses the rehearsal certificate" "de pruebas" require "$work/real.pub" true true "$work/rehearsal/certificate.sha256"

echo "$failures failures"
[ "$failures" = 0 ]
