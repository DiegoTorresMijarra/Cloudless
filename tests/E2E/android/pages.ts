import type { Page } from '@playwright/test';

/** What every screen of the app has: its content, or the notice that the app cannot start. The outlet of the router is there before. */
const DRAWN = 'app-root :is(#main, app-shell-error)';

/** False for a page that does not answer in time: it is not on screen either. */
async function answers(question: Promise<boolean>): Promise<boolean> {
  let timer: NodeJS.Timeout | undefined;
  const silent = new Promise<boolean>((resolve) => (timer = setTimeout(() => resolve(false), 5_000)));
  try {
    return await Promise.race([question.catch(() => false), silent]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * The page the person sees, or null yet: visible and with the app drawn. Being visible is not enough. Capacitor only
 * destroys the WebView of an activity when it leaves its window, so one relaunched before its first frame leaves in the
 * process a page half loaded that says it is visible and never draws anything.
 *
 * It asks through a locator on purpose, as the specs do: a page whose locators do not answer is of no use to them.
 */
export async function pageOnScreen(pages: readonly Page[], origin: string): Promise<Page | null> {
  for (const page of pages) {
    if (!page.url().startsWith(origin)) continue;
    if (!(await answers(page.evaluate(() => document.visibilityState === 'visible')))) continue;
    if (await answers(page.locator(DRAWN).count().then((drawn) => drawn > 0))) return page;
  }
  return null;
}
