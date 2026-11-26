import { defineConfig } from '@playwright/test';

// Tests of the suite's own helpers: no stack, no browser, no global setup.
export default defineConfig({
  testDir: './unit',
  reporter: [['list']],
  outputDir: 'test-results-unit',
});
