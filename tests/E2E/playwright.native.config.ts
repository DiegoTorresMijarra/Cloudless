import { defineConfig, devices } from '@playwright/test';

// The Android build of the PWA in a browser, with a fake native bridge: no stack and no global setup.
// Needs `npx ng build --configuration android` in src/Web/devicecloud-pwa first.
const executablePath = process.env.E2E_CHROMIUM_PATH || undefined;

export default defineConfig({
  testDir: './native',
  reporter: [['list']],
  outputDir: 'test-results/native',
  use: { ...devices['Pixel 7'], serviceWorkers: 'block', launchOptions: executablePath ? { executablePath } : {} },
});
