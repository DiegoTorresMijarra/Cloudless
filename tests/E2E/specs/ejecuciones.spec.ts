import type { Page } from '@playwright/test';
import { assignUserToAdmin } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { createJob, jobBody, setUp } from '../support/jobs';
import { api } from '../support/nodes';
import { login } from '../support/pages';
import { completeRun, uploadingRun } from '../support/runs';

// Issue 0170: the Runs of a Job (/jobs/:jobId) and the report of one (/runs/:runId).
const DENIED = 'Solo el propietario o el superadmin';

async function prepare(paths?: string[]) {
  const owner = await setUp();
  const jobId = await createJob(owner.bearer, jobBody(owner.deviceId, owner.targetId));
  const runId = await uploadingRun(owner, jobId, paths);
  return { ...owner, jobId, runId };
}

const state = (page: Page) => page.getByTestId('run-state');
const reason = (page: Page) => page.getByTestId('run-reason');
const cancelButton = (page: Page) => page.getByRole('button', { name: 'Cancelar Ejecución', exact: true });
const confirmButton = (page: Page) => page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar la Ejecución', exact: true });

async function openRun(page: Page, userName: string, password: string, runId: string): Promise<void> {
  await login(page, userName, password);
  await page.goto(`/runs/${runId}`);
  await expect(state(page)).toBeVisible();
}

test.describe('Ejecuciones de un Job', () => {
  test('el informe muestra contadores e incidencias con su ruta del servidor @mobile', async ({ page }) => {
    const run = await prepare();
    await completeRun(run.deviceToken, run.runId, [
      { source: 'Docs', path: '', code: 'client_source_not_found' },
      { source: 'Docs', path: 'uno.txt', code: 'client_file_locked' },
      { source: 'Docs', path: 'dos.txt', code: 'client_symlink_skipped' },
    ]);
    await login(page, run.user.userName, userPassword);
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
    await page.getByTestId('device-row').getByRole('link', { name: 'Copias', exact: true }).click();
    await page.getByRole('link', { name: 'Ver Ejecuciones', exact: true }).click();
    await expect(page.getByTestId('run-row')).toHaveCount(1);
    await expect(page.getByTestId('run-row')).toContainText('Completada con errores');
    await expect(page.getByTestId('job-device')).toContainText('Último contacto del Dispositivo');
    await page.getByTestId('run-row').getByRole('link').click();
    await expect(page.getByTestId('run-stats')).toContainText('Vistos');
    // The three of the origin of the Device plus the file of the plan that was never uploaded (backup.md §6).
    await expect(page.getByTestId('run-issue')).toHaveCount(4);
    const notUploaded = page.getByTestId('run-issue').filter({ hasText: 'No se llegó a subir' });
    await expect(notUploaded).toHaveCount(1);
    await expect(notUploaded).toContainText('Error');
    await expect(notUploaded).toContainText('Docs / informe.txt');
    await expect(page.getByTestId('run-issue').filter({ hasText: 'uno.txt' })).toHaveCount(1);
    await expect(page.getByTestId('run-issue').filter({ hasText: 'dos.txt' })).toHaveCount(1);
    await expect(page.getByTestId('run-issue').filter({ hasText: 'Enlace simbólico omitido' })).toContainText('Aviso');
    await expect(page.getByTestId('run-issue').filter({ hasText: 'No se encontró el origen «Docs» en el equipo' })).toHaveCount(1);
    await expect(page.locator('main')).not.toContainText('C:\\');
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `run with issues ${scheme}`);
    }
  });

  test('el propietario cancela una Ejecución activa', async ({ page }) => {
    const run = await prepare();
    await openRun(page, run.user.userName, userPassword, run.runId);
    await expect(state(page)).toContainText('Subiendo');
    await cancelButton(page).click();
    await confirmButton(page).click();
    await expect(state(page)).toContainText('Cancelada');
    await expect(reason(page)).toContainText('cancelada por el usuario');
    await expect(cancelButton(page)).toHaveCount(0);
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  });

  test('si la Ejecución terminó entre medias se dice y se recarga', async ({ page }) => {
    const run = await prepare();
    await openRun(page, run.user.userName, userPassword, run.runId);
    await cancelButton(page).click();
    await expect(confirmButton(page)).toBeVisible();
    await completeRun(run.deviceToken, run.runId);
    await confirmButton(page).click();
    await expect(page.getByRole('alert')).toContainText('La Ejecución ya había terminado');
    // Its file was never uploaded, so it ends with errors (backup.md §6).
    await expect(state(page)).toHaveText('Completada con errores');
    await expect(cancelButton(page)).toHaveCount(0);
  });

  test('el admin gestor lee el informe pero no cancela', async ({ page }) => {
    const run = await prepare();
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const marta = await createActiveUser('admin', 'e2e-marta');
    await assignUserToAdmin(root, marta.id, run.user.id);
    await openRun(page, marta.userName, userPassword, run.runId);
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Documentos');
    await expect(page.locator('main')).not.toContainText('C:\\');
    await expect(cancelButton(page)).toHaveAttribute('aria-disabled', 'true');
    await expect(cancelButton(page)).toHaveAccessibleDescription(DENIED);
    await cancelButton(page).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('alertdialog')).toHaveCount(0);
    const bearer = await accessTokenFor(marta.userName, userPassword);
    const response = await api(bearer, 'POST', `/api/backup/runs/${run.runId}/cancel`);
    expect(response.status).toBe(403);
    expect(await response.json()).toMatchObject({ code: 'run_not_manageable' });
  });

  test('el superadmin cancela una Ejecución ajena', async ({ page }) => {
    const run = await prepare();
    await openRun(page, superadmin.userName, superadmin.password, run.runId);
    await cancelButton(page).click();
    await confirmButton(page).click();
    await expect(state(page)).toContainText('Cancelada');
    await expect(reason(page)).toContainText('cancelada por el superadmin');
  });

  test('el informe se recorre con teclado sin infracciones de accesibilidad @mobile', async ({ page }) => {
    const run = await prepare();
    await openRun(page, run.user.userName, userPassword, run.runId);
    await expect(page.getByTestId('run-no-issues')).toBeVisible();
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `run ${scheme}`);
    }
    await page.getByTestId('run-back').focus();
    await page.keyboard.press('Tab');
    await expect(cancelButton(page)).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(confirmButton(page)).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(cancelButton(page)).toBeFocused();
    await page.getByTestId('run-back').press('Enter');
    await expect(page.getByTestId('run-row')).toHaveCount(1);
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `job runs ${scheme}`);
    }
  });

  test('el admin gestor ve el permiso perdido de un móvil, sin la ruta del cliente', async ({ page }) => {
    const owner = await setUp('android', 'Pixel');
    const source = 'Cámara y galería';
    const jobId = await createJob(owner.bearer, {
      ...jobBody(owner.deviceId, owner.targetId, 'Fotos'),
      sources: [{ name: source, clientPath: 'content://media/external/file' }],
    });
    const runId = await uploadingRun(owner, jobId, ['foto.jpg'], undefined, source);
    await completeRun(owner.deviceToken, runId, [{ source, path: '', code: 'client_source_access_lost' }]);
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const marta = await createActiveUser('admin', 'e2e-marta');
    await assignUserToAdmin(root, marta.id, owner.user.id);
    await openRun(page, marta.userName, userPassword, runId);
    const issue = page.getByTestId('run-issue').filter({ hasText: `Se perdió el acceso al origen «${source}»` });
    await expect(issue).toContainText(
      'La app perdió el permiso sobre este origen: vuelve a elegir la carpeta o concede el acceso desde «Este móvil». No se ha borrado nada',
    );
    await expect(issue).toContainText('permiso de ubicación de las fotos');
    await expect(page.locator('main')).not.toContainText('content://');
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `run access lost ${scheme}`);
    }
  });
});
