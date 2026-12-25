import { shell, until } from './adb';
import { press } from './ui';

/** The local alerts of the app (app-android.md §10), read from the system and touched in its shade. */

/** Waits until the app has posted an alert whose title has `title`. */
export async function notified(title: string): Promise<void> {
  await until(`the alert '${title}'`, async () => (await shell('dumpsys notification --noredact')).includes(title), 60_000);
}

export async function tapNotification(title: string): Promise<void> {
  await shell('cmd statusbar expand-notifications');
  await press(`'${title}' in the shade`, (node) => node.app === 'com.android.systemui' && node.text.includes(title));
}
