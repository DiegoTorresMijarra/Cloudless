import { expect, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { APP, SERVER, config, fakeDevice, launch, skipWithoutBundle, test } from './fake-shell';

skipWithoutBundle();

const SAF = 'content://com.android.externalstorage.documents';
const TREE = `${SAF}/tree/primary%3ADocumentos`;
const DOC = `${SAF}/document/primary%3ADocuments%2Finforme.pdf`;
const GALLERY = 'content://media/external/file';

const button = (page: Page, name: string) => page.getByRole('button', { name, exact: true });
const form = (page: Page) => page.getByTestId('job-form');
const lucias = { credentialState: 'active', deviceId: 'd1', deviceName: 'Pixel de Lucía', ownerUserName: 'lucia', ownerDisplayName: 'Lucía Sanz' };

const job = (sources: object[]) => ({
  id: 'j1',
  deviceId: 'd1',
  name: 'Móvil',
  targetFolderId: 'f1',
  deviceRootNodeId: 'r1',
  deviceRootPath: 'Lucía/Copias/Pixel',
  deviceRootReused: false,
  sources,
  schedule: { kind: 'interval', intervalMinutes: 60, cron: null, timeZone: 'Europe/Madrid', wifiOnly: true, chargingOnly: false },
  filters: { include: null, exclude: null, maxFileSizeBytes: null, excludeHidden: false },
  deleteMode: 'propagate',
  enabled: true,
  runRequestedAt: null,
  revision: 3,
  lastRun: null,
});

/** Signs `lucia` in on her linked phone and opens «Este móvil»: the tokens do not survive a `goto`. */
async function open(page: Page, sources: object[], jobStatus: object[] = []) {
  const app = await launch(page, { config: config([SERVER]) });
  app.server.user = 'lucia';
  app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía'));
  app.server.jobs = [job(sources)];
  app.phone.status = { ...lucias, jobs: jobStatus, battery: { optimizationExempt: true, powerSaveOrIdle: false } };
  await page.goto(`${APP}/login`);
  await button(page, 'Iniciar sesión').click();
  await page.getByRole('link', { name: 'Este móvil', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Este móvil', exact: true })).toBeVisible();
  return app;
}

async function edit(page: Page): Promise<void> {
  await page.getByRole('link', { name: 'Ver las copias', exact: true }).click();
  await button(page, 'Editar').click();
  await expect(form(page)).toBeVisible();
}

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`orígenes del móvil, tema ${colorScheme} (issue 0248)`, () => {
    test.use({ colorScheme });

    test('el formulario añade carpeta, fichero y galería, propone «Conservar» y guarda las URIs tal cual', async ({ page }) => {
      const app = await open(page, [{ name: 'Música', clientPath: '/storage/emulated/0/Music', filters: null }]);
      app.phone.pickers.folder = { clientPath: TREE, displayName: 'Documentos', local: true };
      app.phone.pickers.document = { clientPath: DOC, displayName: 'informe.pdf' };
      app.phone.pickers.media = { missingPermissions: ['media_location'], blocked: false };
      await edit(page);
      await button(page, 'Elegir carpeta…').click();
      await expect(form(page)).toContainText('Origen elegido en este móvil: Almacenamiento interno/Documentos');
      await button(page, 'Elegir fichero…').click();
      await expect(form(page)).toContainText('Almacenamiento interno/Documents/informe.pdf');
      await button(page, 'Cámara y galería').click();
      await expect(form(page)).toContainText('papelera de la galería');
      await expect(form(page)).toContainText('«Cámara y galería» no se copia');
      await expect(form(page)).not.toContainText(/content:\/\/(com|media)/);
      await expectNoA11yViolations(page, 'formulario de Jobs con orígenes elegidos');
      await button(page, 'Cambiar a «Conservar»').click();
      await button(page, 'Guardar el Job').click();

      await expect(page.getByRole('status').filter({ hasText: 'Job «Móvil» guardado.' })).toBeVisible();
      expect(app.server.savedJobs.map((j) => [j.deleteMode, j.sources.map((s) => (s as { clientPath: string }).clientPath)])).toEqual([
        ['keep', ['/storage/emulated/0/Music', TREE, DOC, GALLERY]],
      ]);
      await expect.poll(() => app.calls.filter((c) => c.method === 'refreshJobs').length).toBe(1);
      await expectNoA11yViolations(page, 'lista de Jobs del móvil');
    });

    test('un fichero de «Descargas» se rechaza y la «Ruta» se explica', async ({ page }) => {
      const app = await open(page, [{ name: 'Música', clientPath: '/storage/emulated/0/Music', filters: null }]);
      app.phone.pickers.document = { code: 'unsupported_provider' };
      await edit(page);
      await button(page, 'Elegir fichero…').click();
      await expect(form(page).getByRole('alert')).toContainText('almacenamiento interno');
      await button(page, 'Ruta (acceso a todos los archivos)').click();
      await expect(form(page)).toContainText('Con el acceso a todos los archivos');
      await expectNoA11yViolations(page, 'formulario de Jobs con el error y la explicación');
      await expect.poll(() => app.calls.filter((c) => c.method === 'openAllFilesAccessSettings').length).toBe(1);
    });

    test('«Este móvil» vuelve a conceder el permiso perdido de la misma carpeta', async ({ page }) => {
      const status = (access: string, missingPermissions: string[]) => [
        { jobId: 'j1', name: 'Móvil', enabled: true, sources: [{ name: 'Documentos', access, missingPermissions }] },
      ];
      const app = await open(page, [{ name: 'Documentos', clientPath: TREE, filters: null }], status('lost', ['folder_access']));
      app.phone.pickers.folder = { code: 'regrant_mismatch' };
      await button(page, 'Volver a conceder: «Documentos»').click();
      await expect(page.getByRole('alert')).toContainText('no es la de este origen');
      await expectNoA11yViolations(page, 'este móvil con un permiso perdido');

      app.phone.pickers.folder = { clientPath: TREE, displayName: 'Documentos', local: true };
      app.phone.status.jobs = status('ok', []);
      await button(page, 'Volver a conceder: «Documentos»').click();
      await expect(page.getByText('sin acceso')).toHaveCount(0);
      expect(app.calls.filter((c) => c.method === 'pickFolder').map((c) => c.options)).toEqual([{ regrantFor: TREE }, { regrantFor: TREE }]);
    });
  });
}
