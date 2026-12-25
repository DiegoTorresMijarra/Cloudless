import { expect, test } from '@playwright/test';
import { appFailures } from '../android/crashes';

test('reports an ANR and an uncaught exception of the app', () => {
  const logcat = [
    'E/ActivityManager(  512): ANR in app.devicecloud.android (app.devicecloud.android/.MainActivity)',
    'E/AndroidRuntime( 4242): FATAL EXCEPTION: main',
    'E/AndroidRuntime( 4242): Process: app.devicecloud.android, PID: 4242',
    'E/AndroidRuntime( 4243): Process: app.devicecloud.android:signin, PID: 4243',
  ].join('\r\n');

  expect(appFailures(logcat)).toEqual(logcat.split('\r\n').filter((line) => !line.includes('FATAL')));
});

test('ignores the failures of other processes', () => {
  const logcat = [
    'E/ActivityManager(  512): ANR in com.android.systemui',
    'E/ActivityManager(  512): ANR in app.devicecloud.android.test',
    'E/AndroidRuntime(  900): Process: com.google.android.apps.messaging, PID: 900',
    'E/AndroidRuntime(  901): Process: app.devicecloud.androidx, PID: 901',
    'I/ActivityManager(  512): Start proc 4242:app.devicecloud.android/u0a123',
  ].join('\n');

  expect(appFailures(logcat)).toEqual([]);
});
