import type { Page } from '@playwright/test';
import { assignUserToAdmin } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { createJob, jobBody, setUp } from '../support/jobs';
import { api } from '../support/nodes';
import { login } from '../support/pages';
import { syncRun } from '../support/runs';
import { uploadFiles } from '../support/uploads';

// Issue 0171: confirm or reject the mass deletion a Run retains (Q75, Q83).
const CONTENT = 'contenido';
const NOT_PENDING = 'Este borrado ya no está pendiente de aprobación';

/** The first path is a very long one without spaces, which must wrap instead of widening the page. */
const paths = (count: number) =>
  Array.from({ length: count }, (_, i) => `fotos/${String(i).padStart(3, '0')}${i === 0 ? '-' + 'x'.repeat(180) : ''}.jpg`);

/**
 * A Job "Cámara" that propagates deletions, with `count` copied files that the Device then declares deleted: all of its
 * source, so the deletion waits for the owner. The content is uploaded once, so the Run only links it.
 */
async function prepare(count = 150) {
  const owner = await setUp();
  const jobId = await createJob(owner.bearer, { ...jobBody(owner.deviceId, owner.targetId, 'Cámara'), deleteMode: 'propagate' });
  await uploadFiles(owner.bearer, owner.targetId, [{ path: 'semilla.txt', content: Buffer.from(CONTENT) }]);
  const files = paths(count);
  await syncRun(owner.deviceToken, jobId, files, [], CONTENT);
  await syncRun(owner.deviceToken, jobId, [], files);
  const list = await (await api(owner.bearer, 'GET', `/api/backup/jobs/${jobId}/pending-deletions`)).json();
  expect(list).toMatchObject([{ state: 'pending', fileCount: count }]);
  return { ...owner, jobId, files, pendingId: (list as { id: string }[])[0].id };
}

const notice = (page: Page) => page.getByTestId('pending-notice');
const rows = (page: Page) => page.getByTestId('pending-items').getByRole('listitem');
const review = (page: Page) => page.getByRole('button', { name: 'Revisar los ficheros', exact: true });
const send = (page: Page) => page.getByRole('button', { name: 'Enviar a la papelera', exact: true });
const box = (page: Page, count: number) => page.getByRole('checkbox', { name: `Entiendo que se enviarán ${count} ficheros a la papelera`, exact: true });

async function openJob(page: Page, userName: string, password: string, jobId: string): Promise<void> {
  await login(page, userName, password);
  await page.goto(`/jobs/${jobId}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Cámara');
}

async function axe(page: Page, name: string): Promise<void> {
  for (const scheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme: scheme });
    await expectNoA11yViolations(page, `${name} ${scheme}`);
  }
}

test.describe('Borrados masivos de un Job', () => {
  test('lucia revisa las rutas y envía 150 ficheros a la papelera desde la lista de Jobs @mobile', async ({ page }) => {
    const data = await prepare();
    await login(page, data.user.userName, userPassword);
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
    await page.getByTestId('device-row').getByRole('link', { name: 'Copias', exact: true }).click();
    await expect(page.getByTestId('job-pending')).toContainText('150 ficheros');
    await page.getByTestId('job-pending').getByRole('link', { name: 'Revisar el borrado', exact: true }).click();
    await expect(notice(page)).toContainText('150 ficheros');
    await review(page).click();
    await expect(rows(page)).toHaveCount(100);
    await page.getByTestId('pending-detail').getByRole('button', { name: 'Cargar más', exact: true }).click();
    await expect(rows(page)).toHaveCount(150);
    await expect(rows(page)).toHaveText(data.files.map((path) => `Docs / ${path}`));
    await expect(send(page)).toHaveAttribute('aria-disabled', 'true');
    await box(page, 150).check();
    await send(page).click();
    await expect(page.getByTestId('pending-result')).toContainText('150 enviados a la papelera');
    await expect(notice(page)).toHaveCount(0);
    await expect(page.getByTestId('pending-result')).toBeFocused();
  });

  test('lucia rechaza el borrado y los ficheros siguen en el servidor @mobile', async ({ page }) => {
    const data = await prepare(50);
    await openJob(page, data.user.userName, userPassword, data.jobId);
    await review(page).click();
    await expect(rows(page)).toHaveCount(50);
    await page.getByRole('button', { name: 'Rechazar', exact: true }).click();
    await expect(page.getByTestId('pending-message')).toContainText('No se ha borrado nada');
    await expect(notice(page)).toHaveCount(0);
    await expect(page.getByTestId('pending-message')).toBeFocused();
    const detail = await (await api(data.bearer, 'GET', `/api/backup/pending-deletions/${data.pendingId}?limit=1`)).json();
    expect(detail).toMatchObject({ state: 'rejected' });
    // Declaring them again retains them again: they were still active.
    await syncRun(data.deviceToken, data.jobId, [], data.files);
    await page.reload();
    await expect(notice(page)).toContainText('50 ficheros');
  });

  test('si una Ejecución posterior lo sustituye, se dice y se recarga el aviso', async ({ page }) => {
    const data = await prepare(60);
    await openJob(page, data.user.userName, userPassword, data.jobId);
    await review(page).click();
    await box(page, 60).check();
    await syncRun(data.deviceToken, data.jobId, [], data.files.slice(0, 55));
    await send(page).click();
    await expect(page.getByTestId('pending-message')).toHaveText(NOT_PENDING);
    await expect(notice(page)).toContainText('55 ficheros');
    await review(page).click();
    await expect(box(page, 55)).not.toBeChecked();
  });

  for (const who of ['marta', 'el superadmin'] as const) {
    test(`${who} solo ve el contador, sin aviso ni rutas`, async ({ page }) => {
      const data = await prepare(50);
      let viewer = { userName: superadmin.userName, password: superadmin.password };
      if (who === 'marta') {
        const root = await accessTokenFor(superadmin.userName, superadmin.password);
        const marta = await createActiveUser('admin', 'e2e-marta');
        await assignUserToAdmin(root, marta.id, data.user.id);
        viewer = { userName: marta.userName, password: userPassword };
      }
      const bearer = await accessTokenFor(viewer.userName, viewer.password);
      for (const url of [`/api/backup/jobs/${data.jobId}/pending-deletions`, `/api/backup/pending-deletions/${data.pendingId}`]) {
        expect((await api(bearer, 'GET', url)).status, url).toBe(404);
      }
      const asked: string[] = [];
      page.on('request', (request) => asked.push(request.url()));
      await openJob(page, viewer.userName, viewer.password, data.jobId);
      await expect(page.getByTestId('run-row').filter({ hasText: '50 pendientes de borrar' })).toHaveCount(1);
      await expect(notice(page)).toHaveCount(0);
      expect(asked.filter((url) => url.includes('pending-deletions'))).toEqual([]);
    });
  }

  test('el borrado se confirma con teclado sin infracciones de accesibilidad @mobile', async ({ page }) => {
    const data = await prepare(50);
    await openJob(page, data.user.userName, userPassword, data.jobId);
    await expect(notice(page)).toBeVisible();
    await axe(page, 'pending notice');
    await review(page).focus();
    await page.keyboard.press('Enter');
    await expect(rows(page)).toHaveCount(50);
    await axe(page, 'pending detail');
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
    await box(page, 50).focus();
    await page.keyboard.press('Space');
    await page.keyboard.press('Tab');
    await expect(send(page)).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByTestId('pending-result')).toContainText('50 enviados a la papelera');
    await expect(page.getByTestId('pending-result')).toBeFocused();
    await axe(page, 'pending result');
  });
});
