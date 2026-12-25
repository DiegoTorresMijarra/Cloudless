import { test } from '@playwright/test';
import { clearApp, deviceTime, expectNoAppFailures, keepEvidence, launch } from './app';
import { waitNode, type UiNode } from './ui';

/** The only thing the app can show with the WebView of the Android 10 image (app-android.md §3.5); run.sh picks it. */
test.skip(!process.env.E2E_OLD_WEBVIEW, 'the WebView of this image runs the app');

let since = '';
test.beforeAll(async () => {
  since = await deviceTime();
});
test.afterAll(async () => {
  if (since) await expectNoAppFailures(since);
});

test.afterEach(async ({}, info) => {
  if (info.status !== info.expectedStatus) await keepEvidence(info.title);
});

const says = (part: string) => (node: UiNode) => node.text.includes(part) || node.description.includes(part);

test('an old WebView gets the notice instead of the app', async () => {
  await clearApp();
  await launch();
  await waitNode('the title of the notice', says('Actualiza el WebView'), 60_000);
  await waitNode('what cannot be shown', says('no puede mostrarse'));
  await waitNode('that the backups go on', says('siguen funcionando'));
});
