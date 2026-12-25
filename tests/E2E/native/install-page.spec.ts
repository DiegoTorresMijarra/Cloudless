import { expect } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { APP, SERVER, config, launch, skipWithoutBundle, test } from './fake-shell';

skipWithoutBundle();

const APK = 'devicecloud-android-1.1.0.apk';
const pkg = {
  product: 'devicecloud-android',
  os: 'android',
  arch: 'universal',
  kind: 'apk',
  fileName: APK,
  size: 8 * 1024 * 1024,
  sha256: `sha256:${'ab'.repeat(32)}`,
  downloadUrl: `/api/agent-releases/packages/${APK}`,
  signatureUrl: `/api/agent-releases/packages/${APK}.minisig`,
  androidVersionCode: 1001000,
  androidMinSdk: 29,
  signingCertificateSha256: Array.from({ length: 32 }, () => 'AB').join(':'),
};

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`página de instalación dentro de la app, tema ${colorScheme} (issue 0253)`, () => {
    test.use({ colorScheme });

    test('muestra el APK sin ofrecer descargas, que allí no funcionan', async ({ page }) => {
      await launch(page, { config: config([SERVER]) });
      const headers = { 'Access-Control-Allow-Origin': APP, 'Access-Control-Allow-Headers': 'Authorization, Content-Type' };
      await page.route(/\/api\/devices(\?.*)?$/, (route) => route.fulfill({ headers, json: [] }));
      await page.route(`${SERVER}/api/agent-releases`, (route) =>
        route.fulfill({ headers, json: { version: '1.1.0', publishedAt: null, protocol: null, packages: [pkg], signingPublicKey: null } }),
      );
      await page.goto(`${APP}/login`);
      await page.getByRole('button', { name: 'Iniciar sesión', exact: true }).click();
      await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
      await page.getByRole('link', { name: 'Instalar el agente', exact: true }).click();

      const card = page.getByTestId('apk-card');
      await expect(card).toContainText(APK);
      await expect(card).toContainText('abre esta página en el navegador');
      await expect(page.getByRole('button', { name: /^Descargar/ })).toHaveCount(0);
      await expectNoA11yViolations(page, 'instalar en la app');
    });
  });
}
