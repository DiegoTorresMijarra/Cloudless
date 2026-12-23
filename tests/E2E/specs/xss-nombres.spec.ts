import { expect, test } from '../support/fixtures';
import { payloads, watchInjection } from '../support/hostile';
import { buildWorld, tour } from '../support/screen-tour';

// Issue 0175: names with markup and Angular template syntax are shown as they are on every screen of E5.
test.describe('XSS por nombres (0175)', () => {
  for (const payload of payloads) {
    test(`el nombre ${payload.value} se ve literal en todas las pantallas y no ejecuta nada`, async ({ page, context }, info) => {
      test.setTimeout(360_000);
      const findings = await watchInjection(context);
      await page.goto('/login');
      const world = await buildWorld(page, payload.value);
      const visited = await tour(page, world, findings);
      expect(findings).toEqual([]);
      expect(visited.length).toBeGreaterThan(50);
      info.annotations.push({ type: 'screens', description: visited.join(', ') });
    });
  }
});
