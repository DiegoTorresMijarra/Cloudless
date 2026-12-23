import type { Page } from '@playwright/test';
import { pwaUrl } from '../support/config';
import { expect, test } from '../support/fixtures';
import { watchInjection } from '../support/hostile';
import { hostileFiles, sandboxedPdfAlert } from '../support/hostile-content';
import { accessTokenFor, createActiveUser, userPassword } from '../support/identity';
import { api, childIds, createFolder } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0175: no uploaded file runs in the origin of the PWA, whatever way it is opened.
const main = (page: Page) => page.getByRole('main');

/** Marks of the PWA page that hostile content must neither see nor change. */
const plant = (page: Page) =>
  page.evaluate(() => {
    document.cookie = 'canary=1; path=/';
    localStorage.setItem('canary', '1');
  });

const marks = (page: Page) =>
  page.evaluate(() => ({
    global: (window as unknown as { __xss?: string }).__xss ?? null,
    cookie: document.cookie.includes('xss='),
    stored: localStorage.getItem('xss'),
    canary: localStorage.getItem('canary'),
  }));

const untouched = { global: null, cookie: false, stored: null, canary: '1' };

/** Opens `url` as a tab of the PWA page, opener included, and says whether it was rendered or downloaded. */
async function openFromPwa(page: Page, url: string): Promise<{ tab: Page; outcome: 'download' | 'rendered' }> {
  const opened = page.context().waitForEvent('page');
  const fromOpener = page.waitForEvent('download', { timeout: 60_000 }).then(() => 'download' as const);
  await page.evaluate((target) => void window.open(target, '_blank'), url);
  const tab = await opened;
  const fromTab = tab.waitForEvent('download', { timeout: 60_000 }).then(() => 'download' as const);
  const loaded = tab
    .waitForURL((current) => current.href.includes(new URL(url, pwaUrl).pathname), { waitUntil: 'load', timeout: 60_000 })
    .then(() => 'rendered' as const);
  for (const pending of [fromOpener, fromTab, loaded]) pending.catch(() => undefined);
  return { tab, outcome: await Promise.any([fromOpener, fromTab, loaded]) };
}

async function prepare() {
  const user = await createActiveUser('user', 'e2e-xss');
  const bearer = await accessTokenFor(user.userName, userPassword);
  const folderId = await createFolder(bearer, await personalRootNodeId(user.userName), 'Hostil');
  await uploadFiles(bearer, folderId, Object.values(hostileFiles).map((file) => ({ path: file.name, content: file.content })));
  const ids = await childIds(bearer, folderId);
  const ticket = async (name: string, disposition: 'inline' | 'attachment') => {
    const response = await api(bearer, 'POST', `/api/nodes/${ids.get(name)}/content-tickets`, { disposition });
    expect(response.status, `ticket of ${name}`).toBe(201);
    return (await response.json()) as { url: string; disposition: string; contentType: string };
  };
  return { user, folderId, ticket };
}

test.describe('XSS por contenido (0175)', () => {
  test('HTML, SVG e imágenes falsas no ejecutan nada por la URL del ticket', async ({ page, context }) => {
    test.setTimeout(180_000);
    const findings = await watchInjection(context);
    const { user, folderId, ticket } = await prepare();
    await login(page, user.userName, userPassword);
    await page.goto(`/files/${folderId}`);
    await plant(page);

    const expected = {
      html: { inline: 'download', type: 'application/octet-stream' },
      svg: { inline: 'download', type: 'application/octet-stream' },
      fakeJpeg: { inline: 'rendered', type: 'image/jpeg' },
      fakeGif: { inline: 'rendered', type: 'image/gif' },
    } as const;
    for (const [kind, want] of Object.entries(expected)) {
      const { name } = hostileFiles[kind as keyof typeof expected];
      for (const disposition of ['inline', 'attachment'] as const) {
        const issued = await ticket(name, disposition);
        if (disposition === 'inline') expect(issued.contentType, name).toBe(want.type);
        const { tab, outcome } = await openFromPwa(page, issued.url);
        expect(outcome, `${name} ${disposition}`).toBe(disposition === 'attachment' ? 'download' : want.inline);
        // What a rendered tab would have run has run by its load event.
        if (outcome === 'rendered') expect((await marks(tab).catch(() => untouched)).global, name).toBeNull();
        await tab.close();
        expect(await marks(page), `${name} ${disposition}`).toEqual(untouched);
        expect(findings.filter((f) => f.startsWith('dialog')), `${name} ${disposition}`).toEqual([]);
      }
    }
  });

  test('ni la vista previa ni «Descargar» de la PWA ejecutan el contenido', async ({ page, context }) => {
    test.setTimeout(180_000);
    const findings = await watchInjection(context);
    const { user, folderId } = await prepare();
    await login(page, user.userName, userPassword);
    await page.goto(`/files/${folderId}`);
    await plant(page);
    const dialog = page.getByRole('dialog');

    for (const kind of ['html', 'svg', 'fakeJpeg', 'fakeGif'] as const) {
      const { name } = hostileFiles[kind];
      await page.getByRole('button', { name: `Acciones de ${name}`, exact: true }).click();
      await page.getByRole('menuitem', { name: 'Vista previa', exact: true }).click();
      await expect(dialog.getByRole('heading', { level: 2 })).toHaveText(name);
      // A fake JPEG is an image for the server: it asks for a thumbnail, finds none and offers the download.
      if (kind === 'fakeJpeg') await expect(dialog.getByRole('status')).toHaveText('No hay miniatura de este fichero.');
      const download = page.waitForEvent('download');
      await dialog.getByTestId('preview-download').click();
      expect((await download).suggestedFilename()).toBe(name);
      await dialog.getByRole('button', { name: 'Cerrar', exact: true }).click();
      await expect(dialog).toBeHidden();
      expect(await marks(page), name).toEqual(untouched);
    }
    await expect(main(page).getByTestId('node-name')).toHaveCount(Object.keys(hostileFiles).length);
    expect(findings).toEqual([]);
  });

  test('el JavaScript de un PDF no llega al origen de la PWA', async ({ page, context }, info) => {
    test.setTimeout(180_000);
    const findings = await watchInjection(context);
    const { user, folderId, ticket } = await prepare();
    await login(page, user.userName, userPassword);
    await page.goto(`/files/${folderId}`);
    await plant(page);
    const { name } = hostileFiles.pdf;

    // Download: nothing runs.
    const saved = await openFromPwa(page, (await ticket(name, 'attachment')).url);
    expect(saved.outcome).toBe('download');
    await saved.tab.close();
    expect(findings).toEqual([]);

    // Preview. With a viewer (Chromium) the PWA links to the ticket in a tab without opener, where the viewer runs the
    // script; without one (Chrome Headless Shell) it only offers the download.
    const viewer = await page.evaluate(() => navigator.pdfViewerEnabled);
    info.annotations.push({ type: 'pdf', description: viewer ? 'browser with PDF viewer' : 'browser without PDF viewer' });
    await page.getByRole('button', { name: `Acciones de ${name}`, exact: true }).click();
    await page.getByRole('menuitem', { name: 'Vista previa', exact: true }).click();
    const dialog = page.getByRole('dialog');
    if (viewer) {
      const opened = context.waitForEvent('page');
      await dialog.getByTestId('preview-pdf').click();
      const tab = await opened;
      await expect.poll(() => findings.length, { timeout: 30_000 }).toBeGreaterThan(0);
      expect(findings).toEqual([sandboxedPdfAlert]);
      await tab.close();
    } else {
      await expect(dialog.getByRole('status')).toHaveText('No hay vista previa de este fichero.');
      await expect(dialog.getByTestId('preview-pdf')).toHaveCount(0);
      const download = page.waitForEvent('download');
      await dialog.getByTestId('preview-download').click();
      expect((await download).suggestedFilename()).toBe(name);
      expect(findings).toEqual([]);
    }
    expect(await marks(page)).toEqual(untouched);
  });
});
