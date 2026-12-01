#!/usr/bin/env bash
# Spike S6 (issue 0065): generates the test samples. Nothing is downloaded: images are synthetic (ImageMagick plasma + noise).
# Needs: imagemagick (convert) and libheif-examples + libheif-plugin-x265 (heif-enc). Output: ./samples (git-ignored).
set -euo pipefail
cd "$(dirname "$0")"
out=samples
mkdir -p "$out"
export MAGICK_MEMORY_LIMIT=2GiB MAGICK_MAP_LIMIT=2GiB MAGICK_AREA_LIMIT=1GiB MAGICK_DISK_LIMIT=8GiB

mark() { # red square in the stored top-left corner: lets us check the EXIF orientation after decoding
  convert "$1" -fill red -draw "rectangle 0,0 $2,$2" "$3"
}

# Photographic-like base: plasma + noise (so the codecs do real work, not a flat gradient).
convert -seed 42 -size 4000x3000 plasma:fractal -attenuate 0.15 +noise Gaussian -depth 8 "$out/base12.png"
convert "$out/base12.png" -resize 200% -attenuate 0.10 +noise Gaussian -depth 8 "$out/base48.png"

for mp in 12 48; do
  side=300; [ "$mp" = 48 ] && side=600
  mark "$out/base$mp.png" "$side" "$out/photo$mp.png"
  convert "$out/photo$mp.png" -quality 90 "$out/photo$mp.jpg"
  convert "$out/photo$mp.png" -quality 85 "$out/photo$mp.webp"
  heif-enc -q 60 --no-alpha "$out/photo$mp.png" -o "$out/photo$mp.heic" >/dev/null
done

# JPEG with EXIF orientation 6 (rotate 90 CW to display), stored 4000x3000, marker at the stored top-left.
python3 -I set-exif-orientation.py "$out/photo12.jpg" "$out/photo12-exif6.jpg" 6

# HEIC 10 bit (HDR-like bit depth) from a 16-bit RGB PNG.
convert "$out/photo12.png" -depth 16 -define png:bit-depth=16 -define png:color-type=2 "$out/photo12-16.png"
heif-enc -q 60 -b 10 --no-alpha "$out/photo12-16.png" -o "$out/photo12-10bit.heic" >/dev/null
rm "$out/photo12-16.png"

# HEIC with several images in one file (burst-like): the first input is the primary one.
convert -size 2000x1500 plasma:fractal -depth 8 "$out/extra1.png"
convert -size 1000x750 plasma:fractal -depth 8 "$out/extra2.png"
heif-enc -q 60 --no-alpha "$out/photo12.png" "$out/extra1.png" "$out/extra2.png" -o "$out/photo12-multi.heic" >/dev/null
rm "$out/extra1.png" "$out/extra2.png"

# HEIC with an embedded thumbnail (heif-enc -t), like the ones phones write.
heif-enc -q 60 --no-alpha -t 320 "$out/photo12.png" -o "$out/photo12-thumb.heic" >/dev/null

# Decompression bomb: 15000x10000 = 150 MP, single colour (tiny file). The limit is 100 MP (storage.md 6.10).
python3 -I make-bomb.py "$out/bomb150mp.png"

# Not an image with an image extension, and a truncated JPEG.
head -c 4096 /dev/urandom > "$out/garbage.jpg"
head -c 200000 "$out/photo12.jpg" > "$out/truncated.jpg"

rm "$out/base12.png" "$out/base48.png"
ls -l "$out"
