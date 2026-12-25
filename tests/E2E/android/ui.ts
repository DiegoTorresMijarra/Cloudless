import { adb, shell, until } from './adb';
import { atMostEvery } from './retry';

/**
 * The windows that are not the web of the app (native confirmations, the isolated sign-in, the system picker), read with
 * `uiautomator dump` and touched with `input`, from the host.
 */
export interface UiNode {
  text: string;
  id: string;
  className: string;
  description: string;
  app: string;
  enabled: boolean;
  x: number;
  y: number;
}

const unescape = (value: string) =>
  value.replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&');

/** Not in `/sdcard`, which belongs to a user of the phone and one of the cases changes the user in front. */
const dumpFile = '/data/local/tmp/dc-ui.xml';

export async function dumpXml(): Promise<string> {
  const said = await shell(`rm -f ${dumpFile}; uiautomator dump ${dumpFile} 2>&1 || true`);
  const xml = (await adb('exec-out', `cat ${dumpFile} 2>/dev/null || true`)).toString();
  // `uiautomator` exits 0 when it cannot read the screen: what it says is the only clue.
  if (!xml.startsWith('<?xml')) throw new Error(`uiautomator dump gave no screen: ${said || '(no output)'}`);
  return xml;
}

export async function dump(): Promise<UiNode[]> {
  const xml = await dumpXml();
  return [...xml.matchAll(/<node ([^>]*?)\/?>/g)].map(([, attributes]) => {
    const get = (name: string) => unescape(new RegExp(`(?:^| )${name}="([^"]*)"`).exec(attributes)?.[1] ?? '');
    const [x1, y1, x2, y2] = (get('bounds').match(/\d+/g) ?? ['0', '0', '0', '0']).map(Number);
    return {
      text: get('text'),
      id: get('resource-id'),
      className: get('class'),
      description: get('content-desc'),
      app: get('package'),
      enabled: get('enabled') === 'true',
      x: Math.round((x1 + x2) / 2),
      y: Math.round((y1 + y2) / 2),
    };
  });
}

export async function waitNode(what: string, match: (node: UiNode) => boolean, timeoutMs = 30_000): Promise<UiNode> {
  let screen = 'never read';
  const probe = async () => {
    const nodes = await dump();
    screen = describe(nodes);
    return nodes.find((node) => node.enabled && match(node));
  };
  try {
    return await until(what, probe, timeoutMs);
  } catch (error) {
    throw await withScreen((error as Error).message, screen);
  }
}

async function withScreen(message: string, screen: string): Promise<Error> {
  const focus = await shell('dumpsys window | grep mCurrentFocus || true').catch(String);
  return new Error(`${message}\nlast screen read: ${screen}\n${focus}`);
}

/** The apps and texts on screen, for a failure message. Never what a field holds. */
function describe(nodes: UiNode[]): string {
  const apps = [...new Set(nodes.map((node) => node.app))].join(', ');
  const texts = nodes.filter((node) => node.text && node.className !== 'android.widget.EditText').map((node) => node.text);
  return `${apps} [${texts.slice(0, 20).join(' | ')}]`;
}

export async function tap(node: UiNode): Promise<void> {
  await shell(`input tap ${node.x} ${node.y}`);
}

const TOUCHES = 4;

/**
 * Touches what `match` finds and ends when nothing matches any more: a loaded emulator loses touches. Only if it is still
 * there after `everyMs` is it touched again, where it is then.
 */
export async function press(what: string, match: (node: UiNode, screen: UiNode[]) => boolean, { timeoutMs = 30_000, everyMs = 5_000 } = {}): Promise<void> {
  const act = atMostEvery(everyMs);
  let touches = 0;
  let screen = 'never read';
  const probe = async () => {
    const nodes = await dump();
    screen = describe(nodes);
    const found = nodes.filter((node) => match(node, nodes));
    if (touches > 0 && found.length === 0) return true;
    const target = found.find((node) => node.enabled);
    if (target) {
      await act(what, async () => {
        // The last touch has had its time too.
        if (touches === TOUCHES) throw new Error(`${what}: still on screen after ${TOUCHES} touches`);
        await tap(target);
        touches++;
      });
    }
    return false;
  };
  try {
    await until(what, probe, timeoutMs + TOUCHES * everyMs);
  } catch (error) {
    const stuck = touches === TOUCHES ? `${what}: still on screen after ${TOUCHES} touches` : (error as Error).message;
    throw await withScreen(stuck, screen);
  }
}

/** Types in the focused field; only the characters of the test users and passwords. */
export async function type(value: string): Promise<void> {
  if (!/^[A-Za-z0-9._-]+$/.test(value)) throw new Error('unsupported characters for input text');
  await shell(`input text '${value}'`);
}

export async function hideKeyboard(): Promise<void> {
  if ((await shell('dumpsys input_method')).includes('mInputShown=true')) await shell('input keyevent KEYCODE_BACK');
}

/**
 * Types `value` in a field and reads it back: on a loaded emulator `input text` loses characters. A secret is compared by
 * its length only, as the field shows it masked, and never appears in a message.
 */
export async function fill(field: () => Promise<UiNode>, value: string, { secret = false } = {}): Promise<void> {
  const holds = (text: string) => (secret ? text.length === value.length : text === value);
  for (let attempt = 1; ; attempt++) {
    await tap(await field());
    if (attempt > 1) await shell(`input keyevent KEYCODE_MOVE_END ${Array(value.length * 2).fill('KEYCODE_DEL').join(' ')}`);
    await type(value);
    await hideKeyboard();
    let shown = '';
    try {
      await until('the typed value', async () => holds((shown = (await field()).text)), 10_000);
      return;
    } catch {
      if (attempt < 3) continue;
    }
    // A WebView that shows nothing of a password leaves nothing to compare.
    if (secret && shown.length === 0) return console.warn('the password field shows no characters: not checked');
    throw new Error(`the ${secret ? 'password' : 'text'} field holds ${shown.length} characters instead of the ${value.length} typed`);
  }
}

/** The positive button of the native dialog that asks `question` (a part of its title or message). */
export async function confirmDialog(question: string): Promise<void> {
  await press(`the positive button of '${question}'`, (node, screen) => node.id === 'android:id/button1' && screen.some((other) => other.text.includes(question)));
}

/**
 * The system folder picker, down to `path` of the shared storage, where `file` is, and both confirmations.
 * The labels are the ones of an emulator in English.
 */
export async function chooseFolder(path: string[], file: string): Promise<void> {
  const model = await shell('getprop ro.product.model');
  // The screen may take longer than a poll to change: tapping again then would act on the next one.
  const act = atMostEvery(5_000);
  await until(
    `the picker to show ${path.join('/')}`,
    async () => {
      const nodes = await dump();
      if (nodes.some((node) => node.text === file)) return true;
      const named = (name: string) => nodes.find((node) => node.enabled && node.text === name);
      // The deepest folder of the path that is on screen; else the root of the shared storage, in the drawer.
      const next =
        [...path].reverse().map(named).find(Boolean) ??
        named(model) ??
        named('Internal storage') ??
        named('Show internal storage') ??
        nodes.find((node) => node.description === 'Show roots') ??
        nodes.find((node) => node.description === 'More options');
      if (next) await act(`${next.x},${next.y},${next.text},${next.description}`, () => tap(next));
      return false;
    },
    90_000,
  );
  // «Allow» is the same button of the next dialog.
  await press('«Use this folder»', (node) => node.id === 'android:id/button1' && !/^allow$/i.test(node.text));
  await press('«Allow»', (node) => node.id === 'android:id/button1' && /allow/i.test(node.text));
}
