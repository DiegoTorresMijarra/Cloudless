import { expect, test, type Page } from '@playwright/test';
import { pageOnScreen } from '../android/pages';

const origin = 'https://localhost/';
const never = new Promise<never>(() => {});

function page(options: { url?: string; visible?: Promise<boolean> | boolean; drawn?: Promise<number> | number }): Page {
  const { url = `${origin}setup`, visible = true, drawn = 1 } = options;
  return {
    url: () => url,
    evaluate: () => Promise.resolve(visible),
    locator: () => ({ count: () => Promise.resolve(drawn) }),
  } as unknown as Page;
}

test('the page an activity relaunched before its first frame left half loaded is not the one on screen', async () => {
  const left = page({ drawn: 0 });
  const shown = page({});
  expect(await pageOnScreen([left, shown], origin)).toBe(shown);
  expect(await pageOnScreen([shown, left], origin)).toBe(shown);
  // Alone it is not taken either: the caller asks again.
  expect(await pageOnScreen([left], origin)).toBeNull();
});

test('neither a hidden page nor one of another origin is on screen', async () => {
  expect(await pageOnScreen([page({ visible: false }), page({ url: 'about:blank' })], origin)).toBeNull();
});

test('a page that does not answer does not keep the others waiting for ever', async () => {
  const shown = page({});
  const gone = { ...page({}), evaluate: () => Promise.reject(new Error('Target closed')) } as unknown as Page;
  expect(await pageOnScreen([page({ visible: never }), page({ drawn: never }), gone, shown], origin)).toBe(shown);
});
