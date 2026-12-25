import { defineConfig } from '@playwright/test';

/**
 * End-to-end test of the Android app against the real server (issue 0254). Run it through ./run.sh, which starts the
 * stack, installs the app in the emulator and sets the environment. One file is one group of scenarios and starts clean;
 * the tests of a file are its steps, in order, except where they are independent cases (story.ts).
 */
export default defineConfig({
  testDir: '.',
  workers: 1,
  retries: 0,
  timeout: 6 * 60_000,
  reporter: [['list']],
  outputDir: '../.android/artifacts/playwright',
});
