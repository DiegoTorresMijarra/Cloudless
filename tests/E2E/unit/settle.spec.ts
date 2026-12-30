import { expect, test } from '@playwright/test';
import { clearData, installSettled, mainWindow, settled } from '../android/settle';

const windows = (hash: string, seq: number) => `  Window #7 Window{${hash} u10 app.devicecloud.android/app.devicecloud.android.MainActivity}:
    mDisplayId=0
    mFullConfiguration={1.0 en_US as.${seq} s.5 fontWeightAdjustment=0}
    mLastReportedConfiguration={1.0 en_US as.${seq} s.5 fontWeightAdjustment=0}
  Window #8 Window{48fc7f6 u10 com.example/com.example.Launcher}:
    mFullConfiguration={1.0 en_US as.99 s.5 fontWeightAdjustment=0}
`;

test('the window of the app is told by its instance and its configuration, not by those of others', () => {
  const read = (dump: string) => mainWindow(dump, '10', 'app.devicecloud.android');
  expect(read(windows('77c24f5', 6))).toContain('77c24f5');
  expect(read(windows('77c24f5', 6))).toContain('as.6');
  expect(read(windows('77c24f5', 6))).not.toContain('as.99');
  expect(read(windows('77c24f5', 7))).not.toBe(read(windows('77c24f5', 6)));
  expect(mainWindow(windows('77c24f5', 6), '0', 'app.devicecloud.android')).toBeNull();
});

test('settles only when the same value has lasted the quiet time', async () => {
  const values = [null, 'a', 'a', 'b'];
  const started = Date.now();
  let reads = 0;
  const value = await settled('the window', async () => (reads < values.length ? values[reads++]! : (reads++, 'b')), 1_200);
  expect(value).toBe('b');
  // Three reads of half a second before 'b' appears, and then the quiet time.
  expect(Date.now() - started).toBeGreaterThanOrEqual(2_700);
});

const app = 'app.devicecloud.android';
const stop = (second: number, reason: string, name = app) =>
  `12-29 23:48:${second}.820   654   711 I ActivityManager: Force stopping ${name} appid=10216 user=-1: ${reason}`;

/** A device whose broadcasts are never idle, as when one is stuck for a process that does not start. */
function neverIdle(log: string[], onClear: () => void = () => {}) {
  const commands: string[] = [];
  const shell = async (command: string) => {
    commands.push(command);
    if (command.includes('wait-for-broadcast')) throw new Error(`adb shell ${command} failed (null): `);
    if (command === `pm clear ${app}`) onClear();
    return command.startsWith('logcat') ? log.join('\n') : '';
  };
  return { shell, commands };
}

test('clearing the data does not wait for the whole system to be idle, only for its kill', async () => {
  const log = [stop(10, 'clearApplicationUserData')];
  let killed = false;
  // The kill comes after `pm clear` has answered: an earlier one and that of another app do not count.
  const device = neverIdle(log, () => {
    log.push(stop(11, 'clear data'), stop(12, 'clearApplicationUserData', 'com.example'));
    setTimeout(() => (killed = !!log.push(stop(13, 'clearApplicationUserData'))), 700);
  });
  await clearData(device.shell, app);
  expect(killed).toBe(true);
});

test('clearing the data fails when its kill does not happen', async () => {
  const device = neverIdle([stop(10, 'clearApplicationUserData')]);
  await expect(clearData(device.shell, app, 800)).rejects.toThrow(/timed out waiting for the kill of .*clearApplicationUserData/);
});

test('an install is settled once the old package is stopped, whatever the broadcasts do', async () => {
  const log = [stop(10, 'clear data'), stop(11, 'installPackageLI')];
  const device = neverIdle(log);
  let killed = false;
  setTimeout(() => (killed = !!log.push(stop(12, 'pkg removed'))), 700);
  await installSettled(device.shell, app);
  expect(killed).toBe(true);
  expect(device.commands).toContain('pm wait-for-handler --timeout 60000');
});

test('the stop of an install before the data was cleared does not count', async () => {
  const device = neverIdle([stop(10, 'pkg removed'), stop(11, 'clear data')]);
  await expect(installSettled(device.shell, app, 800)).rejects.toThrow(/timed out waiting for the kill of .*pkg removed/);
});
