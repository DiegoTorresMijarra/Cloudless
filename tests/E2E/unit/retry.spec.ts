import { expect, test } from '@playwright/test';
import { atMostEvery, frontPackage, inFront, mainPid } from '../android/retry';

const app = 'app.devicecloud.android';

test('the app is in front only when the activity on top is its own, for that user', () => {
  const resumed = (user: number, component: string) => `  topResumedActivity=ActivityRecord{1a2b u${user} ${component} t12}`;
  expect(inFront(resumed(10, `${app}/.MainActivity`), '10', app)).toBe(true);
  expect(inFront(resumed(0, `${app}/.MainActivity`), '10', app)).toBe(false);
  expect(inFront(resumed(0, 'com.android.chrome/org.chromium.chrome.browser.firstrun.FirstRunActivity'), '0', app)).toBe(false);
  // The one on top wins over what else is resumed.
  expect(inFront(`  mResumedActivity: ActivityRecord{3c u0 ${app}/.MainActivity t1}\n${resumed(0, 'com.android.chrome/.Main')}`, '0', app)).toBe(false);
  // Android 10 has no line for the one on top.
  expect(inFront(`    mResumedActivity: ActivityRecord{3c u0 ${app}/.MainActivity t1}`, '0', app)).toBe(true);
  expect(inFront('', '0', app)).toBe(false);
});

test('takes the main process of the user in front, not the one of the sign-in nor of another user', () => {
  const ps = [
    '  PID USER           NAME',
    ` 100 u0_a216        ${app}`,
    ` 200 u10_a216       ${app}:auth`,
    ` 300 u10_a216       ${app}`,
    ` 400 u1_a216        ${app}`,
  ].join('\n');
  expect(mainPid(ps, '10', app)).toBe('300');
  expect(mainPid(ps, '0', app)).toBe('100');
  expect(mainPid(ps, '11', app)).toBeNull();
});

test('repeats an action only when what it acts on changes or after a long while', async () => {
  let time = 0;
  const done: string[] = [];
  const act = atMostEvery(10_000, () => time);
  const poll = (key: string) => act(key, async () => void done.push(`${key}@${time}`));
  for (; time <= 10_500; time += 500) await poll('a');
  expect(done).toEqual(['a@0', 'a@10000']);
  await poll('b');
  expect(done).toEqual(['a@0', 'a@10000', 'b@11000']);
});

test('tells which app is in front', () => {
  const chrome = '  topResumedActivity=ActivityRecord{1a u0 com.android.chrome/org.chromium.chrome.browser.ChromeTabbedActivity t9}';
  expect(frontPackage(`  mResumedActivity: ActivityRecord{3c u0 ${app}/.MainActivity t1}\n${chrome}`, '0')).toBe('com.android.chrome');
  expect(frontPackage(chrome, '10')).toBeNull();
  expect(frontPackage('', '0')).toBeNull();
});
