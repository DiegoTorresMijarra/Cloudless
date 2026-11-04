#!/usr/bin/env bash
# S3 - generate the test set and its SHA-256 manifest (run on the server/laptop, then copy to the phone with adb push).
# Usage: make-testdata.sh [out_dir=./testdata] [total_gb=5]
# Layout: one big file (~60%) + 20 medium files + 500 small files (100-999 KiB).
# Reproducible: every file's size and content derive from a fixed seed (AES-CTR keystream of /dev/zero),
# so two runs with the same arguments produce the same MANIFEST.sha256.
set -euo pipefail
out="${1:-./testdata}"
gb="${2:-5}"
mkdir -p "$out/big" "$out/medium" "$out/small"
total_mb=$((gb * 1024))
big_mb=$((total_mb * 60 / 100))
med_mb=$(((total_mb - big_mb - 275) / 20))   # small files add ~275 MB

gen() { # gen <file> <size_bytes> <seed>; openssl gets SIGPIPE when head stops, which is expected
  (set +o pipefail; openssl enc -aes-128-ctr -pass "pass:$3" -nosalt -pbkdf2 </dev/zero 2>/dev/null | head -c "$2" >"$1")
}
mib=$((1024 * 1024))
gen "$out/big/big-0001.bin" "$((big_mb * mib))" "s3-big"
for i in $(seq -w 1 20); do gen "$out/medium/m-$i.bin" "$((med_mb * mib))" "s3-m-$i"; done
for i in $(seq -w 1 500); do gen "$out/small/s-$i.bin" "$(((10#$i * 7919 % 900 + 100) * 1024))" "s3-s-$i"; done
(cd "$out" && find . -type f ! -name MANIFEST.sha256 -print0 | LC_ALL=C sort -z | xargs -0 sha256sum >MANIFEST.sha256)
du -sh "$out"
echo "manifest: $out/MANIFEST.sha256 ($(wc -l <"$out/MANIFEST.sha256") files)"
