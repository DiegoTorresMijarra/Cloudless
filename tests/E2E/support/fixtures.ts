import { test as base, expect } from '@playwright/test';
import { resetData } from './data';

type Fixtures = {
  /** Runs before every test so each one starts from the same data. Auto fixture. */
  freshData: void;
  /** Console errors and uncaught page errors seen during the test. */
  consoleErrors: string[];
};

export const test = base.extend<Fixtures>({
  freshData: [
    async ({}, use) => {
      await resetData();
      await use();
    },
    { auto: true },
  ],
  consoleErrors: async ({ page }, use) => {
    const errors: string[] = [];
    page.on('console', (m) => {
      if (m.type() === 'error') errors.push(m.text());
    });
    page.on('pageerror', (e) => errors.push(e.message));
    await use(errors);
  },
});

export { expect };
