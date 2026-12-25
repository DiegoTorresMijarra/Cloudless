import { expect, test } from '@playwright/test';
import { chmodSync, existsSync, readFileSync, writeFileSync } from 'node:fs';
import { delimiter } from 'node:path';
import { confirmDialog, dumpXml, press, waitNode } from '../android/ui';

/**
 * An `adb` that answers as the emulator would: `DC_DUMP` is the screen, empty when `uiautomator` cannot read it. Each
 * touch goes to the file `DC_TAPS`, and after `DC_CLOSES` of them the screen has nothing left.
 */
const fake = `#!/usr/bin/env bash
shift 2
taps=0
[[ -f "\${DC_TAPS:-}" ]] && taps=$(wc -l < "$DC_TAPS")
if (( taps >= \${DC_CLOSES:-1000} )); then DC_DUMP='<?xml version="1.0"?><hierarchy></hierarchy>'; fi
case "$*" in
  *"input tap"*) echo "\${*:2}" >> "$DC_TAPS" ;;
  *"uiautomator dump"*) [[ -n "$DC_DUMP" ]] || echo "ERROR: could not get idle state." ;;
  *mCurrentFocus*) echo "  mCurrentFocus=Window{1 u10 com.example/.Launcher}" ;;
  *dc-ui.xml*) if [[ -n "$DC_DUMP" ]]; then echo "$DC_DUMP"; else echo "cat: dc-ui.xml: No such file or directory"; fi ;;
esac
`;

const env = { ...process.env };

test.beforeEach(({}, info) => {
  const script = info.outputPath('adb');
  writeFileSync(script, fake);
  chmodSync(script, 0o755);
  process.env['PATH'] = `${info.outputDir}${delimiter}${env['PATH']}`;
  process.env['ANDROID_SERIAL'] = 'emulator-fake';
  process.env['DC_TAPS'] = info.outputPath('taps');
});

test.afterEach(() => {
  process.env = { ...env };
});

test('says why there is no dump of the screen', async () => {
  process.env['DC_DUMP'] = '';
  await expect(dumpXml()).rejects.toThrow('could not get idle state');
});

test('a wait that fails says what uiautomator answered and which window had the focus', async () => {
  process.env['DC_DUMP'] = '';
  await expect(waitNode('the dialog', () => true, 100)).rejects.toThrow(/the dialog[\s\S]*could not get idle state[\s\S]*com\.example\/\.Launcher/);
});

test('a wait that fails says what was on the screen, without the text of the fields', async () => {
  process.env['DC_DUMP'] =
    '<?xml version="1.0"?><hierarchy><node text="Welcome" class="android.widget.TextView" package="com.example" enabled="true" bounds="[0,0][1,1]" />' +
    '<node text="typed" class="android.widget.EditText" package="com.example" enabled="true" bounds="[0,0][1,1]" /></hierarchy>';
  const failure = await waitNode('the dialog', () => false, 100).then(() => '', String);
  expect(failure).toContain('com.example');
  expect(failure).toContain('Welcome');
  expect(failure).not.toContain('typed');
});

const node = (attributes: string, x: number) => `<node ${attributes} package="com.example" bounds="[${x},0][${x + 2},2]" />`;
const dialog = (enabled = true) =>
  '<?xml version="1.0"?><hierarchy>' +
  node('text="Connect to localhost" enabled="true"', 0) +
  node(`text="CONNECT" resource-id="android:id/button1" enabled="${enabled}"`, 10) +
  '</hierarchy>';
const taps = () => (existsSync(process.env['DC_TAPS']!) ? readFileSync(process.env['DC_TAPS']!, 'utf8').trim().split('\n') : []);
const connect = (node: { id: string }) => node.id === 'android:id/button1';

test('touches a dialog again when the first touch is lost', async () => {
  Object.assign(process.env, { DC_DUMP: dialog(), DC_CLOSES: '2' });
  await confirmDialog('localhost');
  expect(taps()).toEqual(['input tap 11 1', 'input tap 11 1']);
});

test('touches once a dialog that closes, and waits before touching again', async () => {
  Object.assign(process.env, { DC_DUMP: dialog(), DC_CLOSES: '1' });
  await press('«Connect»', connect, { everyMs: 60_000 });
  expect(taps()).toHaveLength(1);
});

test('fails saying so when the dialog stays open after several touches', async () => {
  process.env['DC_DUMP'] = dialog();
  await expect(press('«Connect»', connect, { timeoutMs: 3_000, everyMs: 100 })).rejects.toThrow(/still on screen after 4 touches/);
  expect(taps()).toHaveLength(4);
});

test('does not touch a button that is not enabled yet', async () => {
  process.env['DC_DUMP'] = dialog(false);
  await expect(press('«Connect»', connect, { timeoutMs: 1_000, everyMs: 100 })).rejects.toThrow(/«Connect»/);
  expect(taps()).toEqual([]);
});
