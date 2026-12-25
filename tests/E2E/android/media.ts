import { createHash, randomBytes } from 'node:crypto';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { adb, shell, until } from './adb';

/** The files of the phone. */
export const photosFolder = '/sdcard/DCIM/dc-e2e';
export const documentsFolder = '/sdcard/Documents/dc-e2e';

/** A real 1x1 JPEG; bytes after its end make every photo different and leave it valid. */
const pixel = Buffer.from(
  '/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wgALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxA=',
  'base64',
);

export interface PhoneFile {
  name: string;
  sha256: string;
}

export const sha256 = (content: Buffer) => createHash('sha256').update(content).digest('hex');

/** Writes files in a folder of the phone. */
export async function write(folder: string, contents: Map<string, Buffer>): Promise<PhoneFile[]> {
  const local = await mkdtemp(join(tmpdir(), 'dc-e2e-'));
  try {
    for (const [name, content] of contents) await writeFile(join(local, name), content);
    await shell(`mkdir -p ${folder}`);
    await adb('push', `${local}/.`, `${folder}/`);
  } finally {
    await rm(local, { recursive: true, force: true });
  }
  return [...contents].map(([name, content]) => ({ name, sha256: sha256(content) })).sort((a, b) => a.name.localeCompare(b.name));
}

/** Leaves the phone with exactly these photos in its gallery and these documents. */
export async function seed(photos: number, documents: number): Promise<{ photos: PhoneFile[]; documents: PhoneFile[] }> {
  await shell('rm -rf /sdcard/DCIM/* /sdcard/Pictures/* /sdcard/Movies/* /sdcard/Documents/*');
  const named = (count: number, extension: string, content: () => Buffer) =>
    new Map(Array.from({ length: count }, (_, i) => [`${extension === 'jpg' ? 'photo' : 'doc'}-${String(i + 1).padStart(2, '0')}.${extension}`, content()]));
  const seeded = {
    photos: await write(photosFolder, named(photos, 'jpg', () => Buffer.concat([pixel, randomBytes(24)]))),
    documents: await write(documentsFolder, named(documents, 'txt', () => Buffer.from(`document ${randomBytes(24).toString('hex')}\n`))),
  };
  // Android 10 does not index by itself what adb writes.
  await shell(`for f in ${photosFolder}/*; do am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d file://$f >/dev/null; done`);
  await until(`${photos} photos in the media library`, async () => {
    const rows = await shell("content query --uri content://media/external/images/media --projection _display_name");
    return rows.split('\n').filter((row) => row.startsWith('Row:')).length === photos;
  });
  return seeded;
}
