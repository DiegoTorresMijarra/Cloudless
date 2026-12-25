import { expect, test } from '@playwright/test';
import { appFailures, newAppFailures } from '../android/crashes';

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

test('reports a native crash of the app, any of its processes', () => {
  const logcat = [
    '12-25 10:00:00.000  4242  4250 F libc    : Fatal signal 11 (SIGSEGV), code 1, fault addr 0x0 in tid 4250 (DefaultDispatch), pid 4242 (cecloud.android)',
    'F/libc    ( 4243): Fatal signal 6 (SIGABRT), code -1 in tid 4243 (ud.android:auth), pid 4243 (ud.android:auth)',
    'F/DEBUG   (  100): pid: 4242, tid: 4250, name: DefaultDispatch  >>> app.devicecloud.android <<<',
    '12-25 10:00:00.100   100   100 F DEBUG   : pid: 4243, tid: 4243, name: ud.android:auth  >>> app.devicecloud.android:auth <<<',
  ].join('\n');

  expect(appFailures(logcat)).toEqual(logcat.split('\n'));
});

test('ignores the native crashes of other processes', () => {
  const logcat = [
    'F/libc    (  900): Fatal signal 11 (SIGSEGV), code 1 in tid 900 (RenderThread), pid 900 (ndroid.systemui)',
    'F/libc    (  901): Fatal signal 11 (SIGSEGV), code 1 in tid 901 (CrRendererMain), pid 901 (ocessService0:0)',
    'F/DEBUG   (  100): pid: 902, tid: 902, name: id.android.test  >>> app.devicecloud.android.test <<<',
  ].join('\n');

  expect(appFailures(logcat)).toEqual([]);
});

test('tells the failures written since another reading of the log', () => {
  const old = '12-26 11:00:00.000   512   530 E ActivityManager: ANR in app.devicecloud.android';
  const fresh = '12-25 10:00:00.000  4242  4242 E AndroidRuntime: Process: app.devicecloud.android, PID: 4242';

  // By line, not by time: a case moves the clock of the phone, and an older line may carry a later hour.
  expect(newAppFailures([old], [old, fresh])).toEqual([fresh]);
  expect(newAppFailures([old, fresh], [old, fresh])).toEqual([]);
});
