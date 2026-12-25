// The WebView the app asks for (WebViewNotice.MINIMUM_VERSION) must run what `ng build` emits
// (app-android.md §3.5): fails when the build target of @angular/build goes above it.
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const pwa = fileURLToPath(new URL('..', import.meta.url));
// Not an export of the package, so it is loaded by path; an upgrade that moves it fails here.
const { getSupportedBrowsers } = createRequire(import.meta.url)(
  `${pwa}node_modules/@angular/build/src/utils/supported-browsers.js`,
);
const source = readFileSync(
  `${pwa}android/devicecloud-backup/src/main/java/app/devicecloud/backup/bridge/WebViewNotice.kt`,
  'utf8',
);

const target = Math.min(
  ...getSupportedBrowsers(pwa, { warn() {} })
    .filter((browser) => browser.startsWith('chrome '))
    .map((browser) => Number.parseInt(browser.slice('chrome '.length), 10)),
);
const minimum = Number(/const val MINIMUM_VERSION = (\d+)/.exec(source)?.[1]);

if (!(minimum >= target)) {
  console.error(`ng build targets Chrome ${target}, above WebViewNotice.MINIMUM_VERSION (${minimum})`);
  process.exit(1);
}
