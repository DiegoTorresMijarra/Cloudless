import type { Page } from '@playwright/test';

/**
 * Media made on the fly, so the suite needs no binary fixtures and no ffmpeg (issue 0157). The Chromium of the
 * environment may not play H.264, so the video is a WebM (VP8): every frame is the key frame inside a lossy WebP of
 * noise drawn by the browser.
 */

/** A silent mono WAV of `seconds`, 16 bits at 16 kHz (32 000 bytes per second). */
export function wav(seconds: number): Buffer {
  const rate = 16_000;
  const data = Buffer.alloc(rate * 2 * seconds);
  const header = Buffer.alloc(44);
  header.write('RIFF', 0);
  header.writeUInt32LE(36 + data.length, 4);
  header.write('WAVEfmt ', 8);
  header.writeUInt32LE(16, 16);
  header.writeUInt16LE(1, 20);
  header.writeUInt16LE(1, 22);
  header.writeUInt32LE(rate, 24);
  header.writeUInt32LE(rate * 2, 28);
  header.writeUInt16LE(2, 32);
  header.writeUInt16LE(16, 34);
  header.write('data', 36);
  header.writeUInt32LE(data.length, 40);
  return Buffer.concat([header, data]);
}

/** An element of EBML (the container of WebM) with an 8-byte size. */
function element(id: number, ...content: Buffer[]): Buffer {
  const data = Buffer.concat(content);
  const size = Buffer.alloc(8);
  size.writeBigUInt64BE(BigInt(data.length));
  size[0] = 0x01;
  const hex = id.toString(16);
  return Buffer.concat([Buffer.from(hex.length % 2 ? `0${hex}` : hex, 'hex'), size, data]);
}

function uint(id: number, value: number): Buffer {
  const data = Buffer.alloc(8);
  data.writeBigUInt64BE(BigInt(value));
  return element(id, data);
}

function float(id: number, value: number): Buffer {
  const data = Buffer.alloc(8);
  data.writeDoubleBE(value);
  return element(id, data);
}

const text = (id: number, value: string): Buffer => element(id, Buffer.from(value));

/** The `VP8 ` chunk of a lossy WebP: one key frame. */
function vp8Frame(webp: Buffer): Buffer {
  const at = webp.indexOf('VP8 ', 12);
  if (at < 0) throw new Error('the browser did not give a lossy WebP');
  return webp.subarray(at + 8, at + 8 + webp.readUInt32LE(at + 4));
}

/** A playable and seekable WebM of `seconds` that weighs at least `minBytes`. */
export async function webm(page: Page, seconds: number, minBytes: number): Promise<Buffer> {
  const width = 640;
  const height = 360;
  const dataUrls = await page.evaluate(
    ([w, h]) =>
      Array.from({ length: 4 }, () => {
        const canvas = document.createElement('canvas');
        canvas.width = w;
        canvas.height = h;
        const context = canvas.getContext('2d')!;
        const image = context.createImageData(w, h);
        for (let i = 0; i < image.data.length; i++) image.data[i] = i % 4 === 3 ? 255 : Math.random() * 256;
        context.putImageData(image, 0, 0);
        return canvas.toDataURL('image/webp', 0.95);
      }),
    [width, height],
  );
  const frames = dataUrls.map((url) => vp8Frame(Buffer.from(url.split(',')[1], 'base64')));
  const count = Math.max(Math.ceil(minBytes / Math.min(...frames.map((f) => f.length))), Math.ceil(seconds / 30));
  const step = Math.floor((seconds * 1000) / count);
  const clusters = Array.from({ length: count }, (_, i) =>
    element(0x1f43b675, uint(0xe7, i * step), element(0xa3, Buffer.from([0x81, 0, 0, 0x80]), frames[i % frames.length])),
  );
  const info = element(0x1549a966, uint(0x2ad7b1, 1_000_000), text(0x4d80, 'e2e'), text(0x5741, 'e2e'), float(0x4489, seconds * 1000));
  const tracks = element(
    0x1654ae6b,
    element(0xae, uint(0xd7, 1), uint(0x73c5, 1), uint(0x83, 1), text(0x86, 'V_VP8'), element(0xe0, uint(0xb0, width), uint(0xba, height))),
  );
  // Cues go before the clusters; their integers have a fixed width, so their size does not depend on the positions.
  const cues = (positions: number[]) =>
    element(0x1c53bb6b, ...positions.map((at, i) => element(0xbb, uint(0xb3, i * step), element(0xb7, uint(0xf7, 1), uint(0xf1, at)))));
  let position = info.length + tracks.length + cues(clusters.map(() => 0)).length;
  const positions = clusters.map((cluster) => {
    const at = position;
    position += cluster.length;
    return at;
  });
  const header = element(
    0x1a45dfa3,
    uint(0x4286, 1),
    uint(0x42f7, 1),
    uint(0x42f2, 4),
    uint(0x42f3, 8),
    text(0x4282, 'webm'),
    uint(0x4287, 2),
    uint(0x4285, 2),
  );
  return Buffer.concat([header, element(0x18538067, info, tracks, cues(positions), ...clusters)]);
}

/** Names of the entries of a ZIP, read from its central directory. */
export function zipEntries(zip: Buffer): string[] {
  const names: string[] = [];
  const signature = Buffer.from([0x50, 0x4b, 0x01, 0x02]);
  for (let at = zip.indexOf(signature); at >= 0; at = zip.indexOf(signature, at + 4)) {
    names.push(zip.subarray(at + 46, at + 46 + zip.readUInt16LE(at + 28)).toString('utf8'));
  }
  return names;
}
