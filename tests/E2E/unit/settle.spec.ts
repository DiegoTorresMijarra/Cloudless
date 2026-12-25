import { expect, test } from '@playwright/test';
import { mainWindow, settled } from '../android/settle';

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
