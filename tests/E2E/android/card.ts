import { shell, until } from './adb';

/** The SD card of the emulator: a virtual disk of the system, formatted as removable storage. */
export interface Card {
  /** Where its files are. */
  path: string;
  /** Its folder on the server (app-android.md §4.4). */
  folder: string;
  eject(): Promise<void>;
}

export async function insertCard(): Promise<Card> {
  await shell('sm set-virtual-disk true');
  const disk = await until('the virtual disk', async () => (await shell('sm list-disks')).split('\n')[0].trim(), 60_000);
  await shell(`sm partition ${disk} public`);
  const [volume, , uuid] = await until(
    'the card to be mounted',
    async () => (await shell('sm list-volumes public')).split('\n').map((line) => line.trim().split(/\s+/)).find((v) => v[1] === 'mounted' && v[2] !== 'null'),
    120_000,
  );
  return {
    path: `/storage/${uuid}`,
    folder: `sd-${uuid.toLowerCase()}`,
    eject: async () => {
      await shell(`sm unmount ${volume}`);
    },
  };
}

export async function removeCard(): Promise<void> {
  await shell('sm set-virtual-disk false');
}
