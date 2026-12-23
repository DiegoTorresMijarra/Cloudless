import { defineConfig, devices } from '@playwright/test';
import { pwaUrl } from './support/config';

// Local only: use a preinstalled Chromium (E2E_CHROMIUM_PATH). CI installs the browser with
// "npx playwright install --with-deps chromium".
const executablePath = process.env.E2E_CHROMIUM_PATH || undefined;

export default defineConfig({
  testDir: './specs',
  globalSetup: './support/global-setup.ts',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'playwright-report' }]],
  outputDir: 'test-results',
  use: {
    baseURL: pwaUrl,
    // Artifacts only when a test fails.
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    // E2E_VIDEO=off where ffmpeg is not installed (it comes with "playwright install", not with a preinstalled Chromium).
    video: process.env.E2E_VIDEO === 'off' ? 'off' : 'retain-on-failure',
    serviceWorkers: 'allow',
    launchOptions: executablePath ? { executablePath } : {},
  },
  // Sample page of shared/ui: a development/E2E build of the PWA, not the image (see README).
  webServer: {
    command: 'node support/components-server.mjs 4300',
    url: 'http://127.0.0.1:4300/',
    reuseExistingServer: !process.env.CI,
    timeout: 180_000,
  },
  projects: [
    // First start (issue 0035): creates the superadmin the other specs use, so it runs once and before them.
    { name: 'setup', testMatch: /.*\.setup\.ts/, use: { ...devices['Desktop Chrome'] } },
    { name: 'chromium', dependencies: ['setup'], use: { ...devices['Desktop Chrome'] } },
    // Only the specs tagged @mobile (in the title of a test or describe) also run on a phone viewport.
    { name: 'mobile', dependencies: ['setup'], grep: /@mobile/, use: { ...devices['Pixel 7'] } },
  ],
});
