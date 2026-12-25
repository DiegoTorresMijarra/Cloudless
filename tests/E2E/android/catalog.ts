import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { copyFile, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { serverContainer } from '../support/identity';
import { until } from './adb';

/** The catalog of the app updates the server publishes (backup.md §16); run.sh mounts it in the server. */
const work = join(__dirname, '..', '.android');

/** Leaves `apk` of run.sh as the only package of the catalog, as `version`, and waits for a server that serves it. */
export async function publish(apk: 'next' | 'other', version: string, back: () => Promise<unknown>): Promise<string> {
  const folder = process.env.ANDROID_E2E_PACKAGES;
  if (!folder) throw new Error('run it with android/run.sh, which sets ANDROID_E2E_PACKAGES');
  const fileName = `devicecloud-android-${version}.apk`;
  await copyFile(join(work, 'update', `${apk}.apk`), join(folder, fileName));
  const content = await readFile(join(folder, fileName));
  // The server does not check the signature and the app does not read it (app-android.md §11).
  await writeFile(join(folder, `${fileName}.minisig`), 'untrusted comment: not checked by this test\n');
  const manifest = {
    version,
    publishedAt: new Date().toISOString(),
    protocol: { current: 1, minimum: 1 },
    packages: [
      {
        product: 'devicecloud-android',
        os: 'android',
        arch: 'universal',
        kind: 'apk',
        fileName,
        size: content.length,
        sha256: `sha256:${createHash('sha256').update(content).digest('hex')}`,
        signatureFileName: `${fileName}.minisig`,
        androidVersionCode: 2,
        androidMinSdk: 29,
        // Only shown to the user; the app compares the certificates of the file with its own.
        signingCertificateSha256: Array(32).fill('AB').join(':'),
      },
    ],
  };
  await writeFile(join(folder, 'release-manifest.json'), JSON.stringify(manifest, null, 2));
  // The catalog is read once per process.
  execFileSync('docker', ['restart', serverContainer], { stdio: 'ignore' });
  await until('the server to be back', back, 120_000);
  return fileName;
}
