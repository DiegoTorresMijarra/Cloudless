import { expect, test } from '@playwright/test';
import { chmodSync, writeFileSync } from 'node:fs';
import { delimiter } from 'node:path';
import { dumpXml, waitNode } from '../android/ui';

/** An `adb` that answers as the emulator would: `DC_DUMP` is the screen, empty when `uiautomator` cannot read it. */
const fake = `#!/usr/bin/env bash
shift 2
case "$*" in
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
