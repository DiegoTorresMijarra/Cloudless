import { expect, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { APP, SERVER, config, fakeDevice, launch, skipWithoutBundle, test } from './fake-shell';

skipWithoutBundle();

const NAS = { config: config([SERVER]) };
const button = (page: Page, name: string) => page.getByRole('button', { name, exact: true });
const anchor = (page: Page, name: string) => page.getByRole('link', { name, exact: true });
const heading = (page: Page, name: string) => page.getByRole('heading', { name, exact: true });

/** Signs `lucia` in and opens «Este móvil» from the navigation: the tokens do not survive a `goto`. */
async function open(page: Page, app: Awaited<ReturnType<typeof launch>>): Promise<void> {
  app.server.user = 'lucia';
  await page.goto(`${APP}/login`);
  await button(page, 'Iniciar sesión').click();
  await anchor(page, 'Este móvil').click();
  await expect(heading(page, 'Este móvil')).toBeVisible();
}

const lucias = { credentialState: 'active', deviceId: 'd1', deviceName: 'Pixel de Lucía', ownerUserName: 'lucia', ownerDisplayName: 'Lucía Sanz' };

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`vincular este móvil, tema ${colorScheme} (issue 0247)`, () => {
    test.use({ colorScheme });

    test('vinculación automática: queda activo y se ofrece la primera copia', async ({ page }) => {
      const app = await launch(page, NAS);
      await open(page, app);
      await expectNoA11yViolations(page, 'este móvil sin vincular');
      await anchor(page, 'Hacer copia de este móvil').click();
      await page.getByLabel('Nombre del Dispositivo').fill('Pixel de Lucía');
      await expectNoA11yViolations(page, 'vincular');
      await button(page, 'Vincular este móvil').click();

      await expect(page.getByRole('status').filter({ hasText: 'El móvil está vinculado' })).toBeVisible();
      await expect(anchor(page, 'Crear la primera copia')).toHaveAttribute('href', '/devices/dev-new-1/jobs');
      expect(app.server.devices).toMatchObject([{ name: 'Pixel de Lucía', platform: 'android', status: 'active' }]);
      expect(app.calls.filter((c) => c.method === 'link')).toHaveLength(1);
      expect(page.url()).toBe(`${APP}/this-device/link`);
      expect(await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }))).not.toContain('LINK-');
      await expectNoA11yViolations(page, 'vinculado');
    });

    test('respuesta perdida: se marca el probable, lo elige la persona y queda el mismo Dispositivo', async ({ page }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('old', 'Tablet'));
      app.phone.link = 'lost';
      await open(page, app);
      await anchor(page, 'Hacer copia de este móvil').click();
      await page.getByLabel('Nombre del Dispositivo').fill('Pixel de Lucía');
      await button(page, 'Vincular este móvil').click();

      const probable = page.getByRole('radio', { name: /Pixel de Lucía.*Probable/ });
      await expect(probable).not.toBeChecked();
      await expect(button(page, 'Terminar la vinculación')).toBeDisabled();
      await expectNoA11yViolations(page, 'elegir el Dispositivo');
      await probable.check();
      await button(page, 'Terminar la vinculación').click();

      await expect(page.getByRole('status').filter({ hasText: 'El móvil está vinculado' })).toBeVisible();
      expect(app.server.devices.map((d) => [d.id, d.status])).toEqual([
        ['old', 'active'],
        ['dev-new-1', 'active'],
      ]);
    });

    test('revincular conserva el Dispositivo', async ({ page }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía', { status: 'relink_required' }));
      app.phone.status = { ...lucias, credentialState: 'relink_required' };
      await open(page, app);
      await anchor(page, 'Revincular').click();
      await expect(page.getByText('Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo')).toBeVisible();
      await expectNoA11yViolations(page, 'revincular');
      app.phone.link = 'reject';
      await button(page, 'Revincular').click();
      await expect(page.getByText('Cancelado: el móvil sigue pendiente de volver a vincularse')).toBeVisible();
      app.phone.link = 'accept';
      await button(page, 'Revincular').click();

      await expect(page.getByRole('status').filter({ hasText: 'El móvil está revinculado' })).toBeVisible();
      expect(app.server.devices.map((d) => [d.id, d.status])).toEqual([['d1', 'active']]);
    });

    test('permiso denegado: el móvil de otra cuenta no se puede revincular ni desvincular', async ({ page }) => {
      const app = await launch(page, NAS);
      app.phone.status = { ...lucias, deviceId: 'theirs', ownerUserName: 'pablo', ownerDisplayName: 'Pablo' };
      await open(page, app);
      await expect(page.getByText('Este móvil hace copias para otra cuenta')).toBeVisible();
      await expect(page.getByRole('main').getByRole('button')).toHaveCount(0);
      await expectNoA11yViolations(page, 'móvil de otra cuenta');
      await anchor(page, 'Desvincular solo en este móvil').click();
      await expect(page.getByText('cierra la Sesión e inicia sesión con la cuenta del móvil')).toBeVisible();
      await expectNoA11yViolations(page, 'desvincular con la Sesión de otra cuenta');
      await button(page, 'Desvincular solo en este móvil').click();
      await expect(page).toHaveURL(/\/setup\/server$/);
    });

    test('sin red al desvincular: se ofrece «Solo en este móvil»', async ({ page, context }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía'));
      app.phone.status = { ...lucias };
      await open(page, app);
      await anchor(page, 'Desvincular este móvil').click();
      await expect(page.getByRole('radio', { name: /Revincular más tarde/ })).toBeChecked();
      await expectNoA11yViolations(page, 'desvincular');
      app.server.offline = true;
      await context.setOffline(true);
      await button(page, 'Desvincular').click();

      await expect(page.getByRole('alert')).toContainText('El servidor no se entera: si sigue en «Dispositivos», revócalo allí');
      await expectNoA11yViolations(page, 'desvincular sin red');
      await button(page, 'Desvincular solo en este móvil').click();
      await expect(page.getByRole('status').filter({ hasText: 'Este móvil ya no está vinculado' })).toBeVisible();
      expect(app.server.devices[0].status).toBe('active');
      expect(app.phone.status.credentialState).toBe('none');
    });

    test('revocado desde la web: se vincula como Dispositivo nuevo', async ({ page }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía', { status: 'revoked' }));
      app.phone.status = { ...lucias, credentialState: 'relink_required' };
      await open(page, app);
      await expect(page.getByText('Este móvil se revocó')).toBeVisible();
      await expectNoA11yViolations(page, 'revocado');
      await anchor(page, 'Vincular como Dispositivo nuevo').click();
      await button(page, 'Vincular como Dispositivo nuevo').click();

      await expect(page.getByRole('status').filter({ hasText: 'El móvil está vinculado' })).toBeVisible();
      expect(app.server.devices.map((d) => [d.id, d.status])).toEqual([
        ['d1', 'revoked'],
        ['dev-new-1', 'active'],
      ]);
    });
  });

  test.describe(`actualizar la app, tema ${colorScheme} (issue 0251)`, () => {
    test.use({ colorScheme });

    const offer = { version: '1.1.0', sizeBytes: 12 * 1024 * 1024 };

    async function openLinked(page: Page, over: Partial<Awaited<ReturnType<typeof launch>>['phone']['update']> = {}, bridge: Parameters<typeof launch>[1] = NAS) {
      const app = await launch(page, bridge);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía'));
      app.phone.status = { ...lucias };
      Object.assign(app.phone.update, { offer }, over);
      await open(page, app);
      await expect(heading(page, 'Versión de la app')).toBeVisible();
      return app;
    }

    test('actualización correcta: se descarga y se instala', async ({ page }) => {
      const app = await openLinked(page);
      await expect(page.getByText('Hay una versión nueva: 1.1.0 (12 MB)')).toBeVisible();
      await expectNoA11yViolations(page, 'hay una versión nueva');
      await button(page, 'Descargar').click();
      await expect(page.getByText('La actualización está descargada y comprobada')).toBeVisible();
      await expectNoA11yViolations(page, 'actualización descargada');
      await button(page, 'Instalar').click();
      await expect.poll(() => app.phone.update.installs).toBe(1);
    });

    test('mientras descarga, el indicador es indeterminado', async ({ page }) => {
      await openLinked(page, { download: 'hang' });
      await button(page, 'Descargar').click();
      await expect(page.getByRole('progressbar', { name: 'Descarga de la actualización' })).not.toHaveAttribute('value');
      await expect(button(page, 'Descargar')).toBeDisabled();
      await expectNoA11yViolations(page, 'descargando');
    });

    for (const [download, text] of [
      ['update_signature_mismatch', 'El APK descargado no está firmado con la misma clave que esta app: no se instala'],
      ['update_hash_mismatch', 'El APK descargado está dañado'],
    ] as const) {
      test(`APK rechazado (${download}): no se ofrece instalar`, async ({ page }) => {
        const app = await openLinked(page, { download });
        await button(page, 'Descargar').click();
        await expect(page.getByRole('alert')).toContainText(text);
        await expect(button(page, 'Instalar')).toHaveCount(0);
        await expectNoA11yViolations(page, download);
        expect(app.phone.update.installs).toBe(0);
      });
    }

    test('permiso denegado: no es un error y la descarga se conserva', async ({ page }) => {
      const app = await openLinked(page, { downloaded: true, install: 'unknown_sources_not_allowed' });
      await button(page, 'Instalar').click();
      await expect(page.getByRole('status').filter({ hasText: 'No se ha instalado nada' })).toBeVisible();
      await expect(page.getByRole('alert')).toHaveCount(0);
      await expectNoA11yViolations(page, 'instalación no permitida');
      await button(page, 'Instalar').click();
      await expect.poll(() => app.phone.update.installs).toBe(1);
    });

    test('APK anterior a la PWA: lleva a la página de instalación en el navegador', async ({ page }) => {
      await openLinked(page, {}, { ...NAS, withoutUpdates: true });
      await expect(page.getByText(`${SERVER}/devices/install`)).toBeVisible();
      await expect(button(page, 'Buscar actualizaciones')).toHaveCount(0);
      await expectNoA11yViolations(page, 'actualizar desde el navegador');
    });
  });
}

const fotos = { jobId: 'j1', name: 'Fotos', enabled: true, sources: [{ name: 'Cámara', probe: 'ok', access: 'ok', missingPermissions: ['media_location'] }] };
const restricted = { optimizationExempt: false, powerSaveOrIdle: false };

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`copias y batería, tema ${colorScheme} (issue 0249)`, () => {
    test.use({ colorScheme });

    test('estado, exención aceptada, «Copiar ahora» y «Detener»', async ({ page }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía'));
      const done = new Date(Date.now() - 4 * 3600_000).toISOString();
      app.server.jobs.push({ id: 'j1', overdueSince: new Date(Date.now() - 3600_000).toISOString(), lastSuccessfulRunAt: done });
      app.server.runs.push({ id: 'r1', state: 'completed', startedAt: done, finishedAt: done, endReason: null });
      app.phone.status = { ...lucias, jobs: [fotos], battery: restricted, notificationsAllowed: false };
      await open(page, app);

      await expect(page.getByText('Optimización de batería activa: las copias pueden retrasarse')).toBeVisible();
      await expect(page.getByText(/Última Ejecución correcta: \d/)).toBeVisible();
      await expect(page.getByText('La copia «Fotos» va con retraso')).toBeVisible();
      await expect(page.getByText('«Cámara y galería» no se copia')).toBeVisible();
      await expectNoA11yViolations(page, 'copias con restricciones');

      await button(page, 'Copiar ahora').click();
      await expect(page.getByRole('progressbar', { name: 'Copia de «Fotos»' })).toBeVisible();
      await expectNoA11yViolations(page, 'copiando');
      await button(page, 'Detener').click();
      await expect(page.getByRole('progressbar')).toHaveCount(0);
      expect(app.calls.filter((c) => c.method === 'stopRun')).toHaveLength(1);

      expect(app.calls.filter((c) => c.method === 'requestBatteryExemption')).toHaveLength(0);
      await button(page, 'Quitar las restricciones de batería').click();
      await expect(page.getByText('Sin restricciones de batería')).toBeVisible();
      await expect(page.getByText('va con retraso')).toHaveCount(0);
      await expectNoA11yViolations(page, 'sin restricciones');
    });

    test('exención rechazada: sigue activa y no se vuelve a pedir', async ({ page }) => {
      const app = await launch(page, NAS);
      app.server.devices.push(fakeDevice('d1', 'Pixel de Lucía'));
      app.phone.status = { ...lucias, jobs: [fotos], battery: restricted };
      app.phone.battery = 'reject';
      await open(page, app);
      await button(page, 'Quitar las restricciones de batería').click();
      await expect.poll(() => app.calls.filter((c) => c.method === 'getDeviceStatus').length).toBeGreaterThan(1);
      await expect(page.getByText('Optimización de batería activa: las copias pueden retrasarse')).toBeVisible();
      await expect(button(page, 'Quitar las restricciones de batería')).toBeEnabled();
      expect(app.calls.filter((c) => c.method === 'requestBatteryExemption')).toHaveLength(1);
    });
  });
}
