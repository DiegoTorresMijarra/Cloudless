#!/usr/bin/env bash
# Spike S6 (issue 0065): runs every (library, sample) pair in its own process and writes results/*.tsv.
# Prerequisites: ./make-samples.sh done and `dotnet build -c Release` (or -p:MagickFlavor=Q8) in this directory.
# Usage: ./run-benchmarks.sh [repeat]   (default 5; the first run is reported apart: it includes JIT and loading the natives)
set -euo pipefail
cd "$(dirname "$0")"
repeat="${1:-5}"
dll=bin/Release/net10.0/s6-heic-harness.dll
mkdir -p results out
dotnet "$dll" --header > results/timings.tsv
printf 'config\tfile\tlib_out\tpsnr_db\n' > results/quality.tsv

run() { # label lib threads file
  local label="$1" lib="$2" threads="$3" file="$4"
  dotnet "$dll" --lib "$lib" --file "samples/$file" --out "out/$label" --repeat "$repeat" --threads "$threads" |
    sed "s/^$lib/$label/" >> results/timings.tsv
}

for f in $(ls samples); do
  run skia skia 1 "$f"
  run magick-1t magick 1 "$f"
  run magick-4t magick 4 "$f"
done

# Quality of the M thumbnail against a Lanczos reference made by ImageMagick from the same input (CLI, not the library under test).
for f in photo12.jpg photo12-exif6.jpg photo12.png photo12.webp photo12.heic photo12-10bit.heic photo48.jpg photo48.heic; do
  ref="out/ref-$f.png"
  convert "samples/$f" -auto-orient -filter Lanczos -resize '1024x1024>' "$ref"
  for cfg in skia magick-1t; do
    got="out/$cfg/${cfg%%-*}-$f.M.webp"
    [ -f "$got" ] || continue
    dims=$(identify -format '%wx%h' "$ref")
    convert "$got" -resize "${dims}!" /tmp/s6-cmp.png
    psnr=$(compare -metric PSNR /tmp/s6-cmp.png "$ref" null: 2>&1 || true)
    printf "%s\t%s\t%s\t%s\n" "$cfg" "$f" "$(basename "$got")" "$psnr" >> results/quality.tsv
  done
done
cat results/timings.tsv
cat results/quality.tsv
