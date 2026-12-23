import { readFile } from 'node:fs/promises';
import type { Page, Request } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { wav, webm, zipEntries } from '../support/media';
import { api, childId, createFolder, jpeg, setAce, waitForThumbnail } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0157: preview panel over the explorer and downloads through tickets.
const main = (page: Page) => page.getByRole('main');
const panel = (page: Page) => page.getByRole('dialog');
const fileLink = (page: Page, name: string) => main(page).getByTestId('node-name').filter({ hasText: name });
const unreadable = 'No existe o no tienes acceso';
const pdf = Buffer.from('%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n');

async function userWithToken(prefix: string) {
  const user = await createActiveUser('user', prefix);
  return { ...user, token: await accessTokenFor(user.userName, userPassword), root: await personalRootNodeId(user.userName) };
}

async function folderWith(owner: { token: string; root: string }, name: string, files: { path: string; content: Buffer }[]) {
  const folder = await createFolder(owner.token, owner.root, name);
  await uploadFiles(owner.token, folder, files, 3);
  return folder;
}

async function axeInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

/** Writes a setting of the administration as the PWA does: with the version it was read at. */
async function changeSetting(token: string, key: string, change: { value: number } | 'reset'): Promise<number> {
  const listed = await api(token, 'GET', '/api/admin/settings');
  const settings = (await listed.json()) as { key: string; version: number }[];
  const version = settings.find((setting) => setting.key === key)!.version;
  const response = await fetch(`${pwaUrl}/api/admin/settings/${key}${change === 'reset' ? '/reset' : ''}`, {
    method: change === 'reset' ? 'POST' : 'PUT',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'if-match': `"${version}"` },
    body: change === 'reset' ? undefined : JSON.stringify(change),
  });
  return response.status;
}

const state = (page: Page, selector: 'video' | 'audio') =>
  panel(page)
    .locator(selector)
    .evaluate((media: HTMLMediaElement) => ({ time: media.currentTime, paused: media.paused, src: media.getAttribute('src') }));

const seek = (page: Page, selector: 'video' | 'audio', seconds: number) =>
  panel(page)
    .locator(selector)
    .evaluate((media: HTMLMediaElement, to) => {
      media.currentTime = to;
      void media.play();
    }, seconds);

/** Waits until the player has metadata, so a seek is a seek and not the initial position. */
async function ready(page: Page, selector: 'video' | 'audio'): Promise<void> {
  await expect(panel(page).locator(selector)).toHaveCount(1);
  await expect.poll(() => panel(page).locator(selector).evaluate((media: HTMLMediaElement) => media.readyState)).toBeGreaterThan(0);
}

test.describe('Vista previa y descargas @mobile', () => {
  test('galería de imágenes: tres en tamaño M, sin el PDF, con foco atrapado y axe', async ({ page }) => {
    test.setTimeout(150_000);
    const lucia = await userWithToken('lucia');
    await login(page, lucia.userName, userPassword);
    const colors = { 'a.jpg': '#c0392b', 'c.jpg': '#27ae60', 'd.jpg': '#2980b9' };
    const images = await Promise.all(Object.entries(colors).map(async ([path, color]) => ({ path, content: await jpeg(page, color) })));
    const folder = await folderWith(lucia, 'Fotos', [...images, { path: 'b.pdf', content: pdf }]);
    for (const image of images) await waitForThumbnail(lucia.token, await childId(lucia.token, folder, image.path));
    const thumbnails: string[] = [];
    page.on('request', (request) => {
      if (request.url().includes('/thumbnail?size=m')) thumbnails.push(request.url());
    });
    await page.goto(`/files/${folder}`);

    await fileLink(page, 'a.jpg').click();

    const image = panel(page).getByTestId('preview-image');
    const shown = async (name: string) => {
      await expect(panel(page).getByRole('heading', { level: 2 })).toHaveText(name);
      await expect(image).toHaveAttribute('src', /^blob:/);
      await expect.poll(() => image.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
    };
    await shown('a.jpg');
    await panel(page).getByRole('button', { name: 'Siguiente', exact: true }).click();
    await shown('c.jpg');
    await panel(page).getByRole('button', { name: 'Siguiente', exact: true }).click();
    await shown('d.jpg');
    await expect(panel(page).getByRole('button', { name: 'Siguiente', exact: true })).toBeDisabled();
    expect(thumbnails.length).toBeGreaterThanOrEqual(3);
    await axeInBothThemes(page, 'panel de vista previa');
    await page.keyboard.press('ArrowLeft');
    await shown('c.jpg');
    for (let i = 0; i < 6; i++) {
      await page.keyboard.press('Tab');
      expect(await panel(page).evaluate((dialog) => dialog.contains(document.activeElement))).toBe(true);
    }
    await page.keyboard.press('Escape');

    await expect(panel(page)).toHaveCount(0);
    await expect(fileLink(page, 'a.jpg')).toBeFocused();
  });

  test('un vídeo de 50 MB salta a la mitad con peticiones Range; un MP4 que no se puede reproducir ofrece «Descargar»', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Subir 50 MB una vez basta');
    test.setTimeout(300_000);
    const lucia = await userWithToken('lucia');
    await login(page, lucia.userName, userPassword);
    const video = await webm(page, 600, 50 * 1024 * 1024);
    expect(video.length).toBeGreaterThanOrEqual(50 * 1024 * 1024);
    // An MP4 by its first bytes with nothing playable inside: the server says video/mp4.
    const broken = Buffer.concat([Buffer.from('\0\0\0\x18ftypisom\0\0\x02\0isomiso2', 'latin1'), Buffer.alloc(4096)]);
    const folder = await folderWith(lucia, 'Videos', [
      { path: 'roto.mp4', content: broken },
      { path: 'viaje.webm', content: video },
    ]);
    const ranges: string[] = [];
    page.context().on('request', (request: Request) => {
      const range = request.headers()['range'];
      if (request.url().includes('/api/content/') && range) ranges.push(range);
    });
    await page.goto(`/files/${folder}`);

    await fileLink(page, 'viaje.webm').click();
    await ready(page, 'video');
    await seek(page, 'video', 300);

    await expect.poll(async () => (await state(page, 'video')).time).toBeGreaterThan(300.5);
    expect(ranges.some((range) => Number(/bytes=(\d+)-/.exec(range)?.[1]) > 1024 * 1024)).toBe(true);
    await page.keyboard.press('Escape');

    await fileLink(page, 'roto.mp4').click();
    await expect(panel(page).getByText('El navegador no puede reproducir este fichero')).toBeVisible();
    await expect(panel(page).getByRole('button', { name: 'Descargar', exact: true })).toBeVisible();
  });

  test('un HTML subido no se ejecuta: solo «Descargar»', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const script = Buffer.from('<!doctype html><script>document.title = "pwned"; alert("pwned")</script>');
    const folder = await folderWith(lucia, 'Web', [{ path: 'pagina.html', content: script }]);
    const dialogs: string[] = [];
    page.on('dialog', (dialog) => {
      dialogs.push(dialog.message());
      void dialog.dismiss();
    });
    await login(page, lucia.userName, userPassword);
    await page.goto(`/files/${folder}`);
    await expect(fileLink(page, 'pagina.html')).toBeVisible();
    const title = await page.title();

    await fileLink(page, 'pagina.html').click();

    const download = panel(page).getByRole('button', { name: 'Descargar', exact: true });
    await expect(download).toBeVisible();
    await expect(panel(page).locator('img, video, audio, iframe, object, embed, a[href]')).toHaveCount(0);
    const [file] = await Promise.all([page.waitForEvent('download'), download.click()]);
    expect(file.suggestedFilename()).toBe('pagina.html');
    expect(await readFile(await file.path())).toEqual(script);
    expect(await page.title()).toBe(title);
    expect(dialogs).toEqual([]);
  });

  test('un PDF se abre en una pestaña sin opener; sin visor se descarga', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const folder = await folderWith(lucia, 'Docs', [{ path: 'informe.pdf', content: pdf }]);
    await page.addInitScript(() => {
      const viewer = () => localStorage.getItem('e2e-no-pdf') !== '1';
      Object.defineProperty(Navigator.prototype, 'pdfViewerEnabled', { configurable: true, get: viewer });
    });
    await login(page, lucia.userName, userPassword);
    await page.goto(`/files/${folder}`);

    await fileLink(page, 'informe.pdf').click();
    const link = panel(page).getByTestId('preview-pdf');
    await expect(link).toHaveAttribute('target', '_blank');
    await expect(link).toHaveAttribute('rel', 'noopener');
    await expect(link).toHaveAttribute('href', /^\/api\/content\//);
    const tabRequest = page.context().waitForEvent('request', (request) => request.url().includes('/api/content/'));
    const [tab] = await Promise.all([page.context().waitForEvent('page'), link.click()]);
    await tabRequest;
    // `Page.opener()` of Playwright reports the opening page even with `rel=noopener`: ask the tab itself.
    expect(await tab.evaluate(() => window.opener)).toBeNull();
    await tab.close();

    await page.evaluate(() => localStorage.setItem('e2e-no-pdf', '1'));
    await page.reload();
    await fileLink(page, 'informe.pdf').click();
    const [file] = await Promise.all([page.waitForEvent('download'), panel(page).getByRole('button', { name: 'Descargar', exact: true }).click()]);
    expect(file.suggestedFilename()).toBe('informe.pdf');
  });

  test('error: carpeta demasiado grande para ZIP', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Cambia un ajuste global y prepara 150 ficheros: una vez basta');
    test.setTimeout(150_000);
    const lucia = await userWithToken('lucia');
    const byte = Buffer.from('x');
    const folder = await folderWith(
      lucia,
      'Muchas',
      Array.from({ length: 150 }, (_, i) => ({ path: `f${i}.txt`, content: byte })),
    );
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const setting = 'Storage:Zip:MaxFiles';
    expect(await changeSetting(root, setting, { value: 100 })).toBe(200);
    try {
      await login(page, lucia.userName, userPassword);
      await page.goto(`/files/${folder}`);

      const zip = main(page).getByRole('button', { name: 'Descargar como ZIP', exact: true });
      await expect(zip).toBeVisible();
      await zip.click();

      // The server counts by blocks and stops past the maximum, so «al menos» is any figure from 101 on.
      await expect(panel(page)).toContainText(/al menos (10[1-9]|1[1-4]\d|150) ficheros/);
      await expect(panel(page)).toContainText('el máximo para descargar en ZIP es 100 ficheros');
      await expect(panel(page)).toContainText('usa el export a disco');
      await axeInBothThemes(page, 'diálogo de ZIP demasiado grande');
    } finally {
      expect(await changeSetting(root, setting, 'reset')).toBe(200);
    }
  });

  test('descarga de una carpeta en ZIP', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const byte = Buffer.from('x');
    await folderWith(lucia, 'Tres', ['uno.txt', 'dos.txt', 'tres.txt'].map((path) => ({ path, content: byte })));
    await login(page, lucia.userName, userPassword);
    await page.goto(`/files/${lucia.root}`);

    await main(page).getByRole('button', { name: 'Acciones de Tres', exact: true }).click();
    const zip = page.getByRole('menuitem', { name: 'Descargar como ZIP', exact: true });
    await expect(zip).toBeVisible();
    const [file] = await Promise.all([page.waitForEvent('download'), zip.click()]);

    expect(file.suggestedFilename()).toBe('Tres.zip');
    const entries = zipEntries(await readFile(await file.path()));
    expect(entries.map((name) => name.split('/').pop()).sort()).toEqual(['dos.txt', 'tres.txt', 'uno.txt']);
  });

  test('permiso denegado: se retira la ACE con el vídeo abierto', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Subir un vídeo grande una vez basta');
    test.setTimeout(240_000);
    const lucia = await userWithToken('lucia');
    const pablo = await createActiveUser('user', 'pablo');
    await login(page, pablo.userName, userPassword);
    const folder = await folderWith(lucia, 'Compartida', [{ path: 'video.webm', content: await webm(page, 600, 30 * 1024 * 1024) }]);
    await setAce(lucia.token, folder, pablo.id, { allow: ['read'] });
    await page.goto(`/files/${folder}`);
    await fileLink(page, 'video.webm').click();
    await ready(page, 'video');

    const removed = await api(lucia.token, 'DELETE', `/api/nodes/${folder}/acl/entries/user/${pablo.id}`);
    expect(removed.status).toBeLessThan(300);
    await seek(page, 'video', 500);

    await expect(panel(page).getByText(unreadable)).toBeVisible();
  });
});

// These two stand in for the server clock, which this stack cannot move: the ticket in use starts answering as an
// expired one. The service worker is blocked because page.route does not see what it fetches.
test.describe('Ticket caducado @mobile', () => {
  test.use({ serviceWorkers: 'block' });

  /** Once `expire()` is called, the tickets used so far answer `404 content_ticket_invalid`; new ones work. */
  async function expiringTickets(page: Page) {
    const used = new Set<string>();
    const expired = new Set<string>();
    await page.route('**/api/content/*', (route) =>
      expired.has(route.request().url())
        ? route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{"status":404,"code":"content_ticket_invalid"}' })
        : (used.add(route.request().url()), route.continue()),
    );
    return { used, expire: () => used.forEach((url) => expired.add(url)) };
  }

  test('audio con el ticket caducado: al reproducir pide otro y suena', async ({ page }) => {
    test.setTimeout(150_000);
    const lucia = await userWithToken('lucia');
    const folder = await folderWith(lucia, 'Audio', [{ path: 'voz.wav', content: wav(900) }]);
    await login(page, lucia.userName, userPassword);
    const tickets = await expiringTickets(page);
    await page.goto(`/files/${folder}`);
    await fileLink(page, 'voz.wav').click();
    await ready(page, 'audio');
    const first = (await state(page, 'audio')).src;

    tickets.expire();
    // Far from what is buffered, so pressing play needs the server.
    await seek(page, 'audio', 800);

    await expect.poll(async () => (await state(page, 'audio')).src).not.toBe(first);
    await expect.poll(async () => (await state(page, 'audio')).time).toBeGreaterThan(800.5);
    await expect(panel(page)).not.toContainText(unreadable);
  });

  test('vídeo de más de 1 h: con el ticket agotado sigue desde la misma posición', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Subir un vídeo grande una vez basta');
    test.setTimeout(240_000);
    const lucia = await userWithToken('lucia');
    await login(page, lucia.userName, userPassword);
    const folder = await folderWith(lucia, 'Larga', [{ path: 'larga.webm', content: await webm(page, 4500, 40 * 1024 * 1024) }]);
    const tickets = await expiringTickets(page);
    await page.goto(`/files/${folder}`);
    await fileLink(page, 'larga.webm').click();
    await ready(page, 'video');
    await seek(page, 'video', 3700);
    await expect.poll(async () => (await state(page, 'video')).time).toBeGreaterThan(3700.5);
    const first = (await state(page, 'video')).src;

    tickets.expire();
    // Behind and far from both ends of what has been read, so the player has to ask the server.
    await seek(page, 'video', 2000);

    await expect.poll(async () => (await state(page, 'video')).src).not.toBe(first);
    await expect.poll(async () => (await state(page, 'video')).time).toBeGreaterThan(2000.5);
    expect((await state(page, 'video')).time).toBeLessThan(2100);
  });
});
