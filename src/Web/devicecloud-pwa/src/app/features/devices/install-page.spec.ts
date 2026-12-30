import { signal } from '@angular/core';
import { HttpEventType, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AgentPackage, AgentReleaseCatalog } from '../../shared/api/agent-release-api';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { settle, text } from '../form-testing';
import { InstallPage } from './install-page';
import { AuthService } from '../../core/auth/auth.service';
import { Me } from '../../shared/api/identity-api';

/** Made up for the specs: the format of a minisign public key, and nobody's. */
const KEY = `RWQ${'testOnly'.repeat(6)}NotAK`;

const pkg = (os: string, kind: string, fileName: string): AgentPackage => ({
  product: 'devicecloud-agent-pc',
  os,
  arch: 'x64',
  kind,
  fileName,
  size: 2 * 1024 * 1024,
  sha256: `sha256:${'ab'.repeat(32)}`,
  downloadUrl: `/api/agent-releases/packages/${fileName}`,
  signatureUrl: `/api/agent-releases/packages/${fileName}.minisig`,
});

const MSI = 'devicecloud-agent-pc-1.5.0-win-x64.msi';
const DEB = 'devicecloud-agent-pc-1.5.0-linux-x64.deb';
const TAR = 'devicecloud-agent-pc-1.5.0-linux-x64.tar.gz';

const catalog = (extra: Partial<AgentReleaseCatalog> = {}): AgentReleaseCatalog => ({
  version: '1.5.0',
  publishedAt: '2026-12-01T10:00:00Z',
  packages: [pkg('windows', 'msi', MSI), pkg('linux', 'deb', DEB), pkg('linux', 'tar.gz', TAR)],
  signingPublicKey: KEY,
  ...extra,
});

const APK = 'devicecloud-android-1.1.0.apk';
const FINGERPRINT = Array.from({ length: 32 }, () => 'AB').join(':');
const apk = (extra: Partial<AgentPackage> = {}): AgentPackage => ({
  ...pkg('android', 'apk', APK),
  product: 'devicecloud-android',
  arch: 'universal',
  size: 8 * 1024 * 1024,
  androidVersionCode: 1001000,
  androidMinSdk: 29,
  signingCertificateSha256: FINGERPRINT,
  ...extra,
});
const withApk = (extra: Partial<AgentPackage> = {}): Partial<AgentReleaseCatalog> => ({
  version: '1.1.0',
  packages: [pkg('windows', 'msi', MSI), apk(extra)],
});

const asker: Me = { id: 'u1', userName: 'lucia', displayName: 'Lucía', role: 'user', principalType: 'user' };
const GONE: [string, Me | null][] = [
  ['signs out', null],
  ['is replaced by another person', { id: 'x9', userName: 'eva', displayName: 'Eva', role: 'superadmin', principalType: 'user' }],
];

describe('InstallPage (/devices/install, issue 0210)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<InstallPage>;
  let saved: { name: string; href: string }[];
  let person: ReturnType<typeof signal<Me | null>>;

  beforeEach(() => {
    saved = [];
    person = signal<Me | null>(asker);
    URL.createObjectURL = vi.fn(() => 'blob:fake');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      saved.push({ name: this.download, href: this.href });
    });
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: AuthService, useValue: { user: person } }] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
    backend.verify();
  });

  const root = () => fixture.nativeElement as HTMLElement;
  const cards = () => [...root().querySelectorAll<HTMLElement>('[data-testid=package-card]')];
  const button = (scope: ParentNode, name: string) => [...scope.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.replace(/\s+/g, ' ').trim().startsWith(name));

  async function open(body: AgentReleaseCatalog = catalog()): Promise<void> {
    fixture = TestBed.createComponent(InstallPage);
    await settle(fixture);
    backend.expectOne('/api/agent-releases').flush(body);
    await settle(fixture);
  }

  it('shows one card per package with version, size and SHA-256', async () => {
    await open();
    expect(cards().length).toBe(3);
    const card = cards()[0].textContent!.replace(/\s+/g, ' ');
    expect(card).toContain('Windows (MSI)');
    expect(card).toContain('1.5.0');
    expect(card).toContain('2 MB');
    expect(card).toContain('ab'.repeat(32));
    expect(card).not.toContain('sha256:');
  });

  it('verifies the signature before running or extracting, in every platform', async () => {
    await open();
    const [msi, deb, tar] = cards().map((c) => c.textContent!);
    for (const [card, name, first] of [[msi, MSI, 'msiexec'], [deb, DEB, 'apt install'], [tar, TAR, 'tar -xzf']]) {
      expect(card).toContain(`minisign -Vm ${name} -P ${KEY}`);
      expect(card.indexOf('minisign -Vm')).toBeLessThan(card.indexOf(first));
      expect(card).toContain('devicecloud-agent startup enable');
      expect(card).toContain(`devicecloud-agent link ${location.origin}`);
    }
  });

  it('shows the public key with a copy button, and warns that it comes from this server', async () => {
    const writeText = vi.fn(async () => undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    await open();
    expect(text(fixture, '[data-testid=signing-key]')).toContain(KEY);
    button(root(), 'Copiar la clave')!.click();
    await settle(fixture);
    expect(writeText).toHaveBeenCalledWith(KEY);
    expect(root().textContent).toContain('compárala con la de la documentación');
    expect(root().textContent).toContain('solo detecta una descarga dañada');
  });

  it.each([null, `${KEY}; rm -rf ~`])('gives no command when there is no usable key (%s)', async (signingPublicKey) => {
    await open(catalog({ signingPublicKey }));
    expect(text(fixture, '[data-testid=no-signing-key]')).toContain('no publica una clave de firma');
    expect(root().textContent).not.toContain('minisign -Vm');
    expect(cards()[0].textContent).toContain('clave pública de la documentación');
  });

  it('gives no command with a file name that a shell would not take literally', async () => {
    await open(catalog({ packages: [pkg('windows', 'msi', 'a$(id).msi')] }));
    expect(root().textContent).not.toContain('minisign -Vm');
  });

  it('says so when the server has no packages, and still offers a code', async () => {
    await open(catalog({ version: null, packages: [], signingPublicKey: null }));
    expect(root().textContent).toContain('Este servidor no tiene paquetes del agente');
    expect(button(root(), 'Generar código')).toBeDefined();
  });

  it('downloads with the API and saves the Blob under the file name, then revokes the URL', async () => {
    await open();
    button(cards()[0], 'Descargar el paquete')!.click();
    await settle(fixture);
    const request = backend.expectOne(`/api/agent-releases/packages/${MSI}`);
    expect(request.request.responseType).toBe('blob');
    request.event({ type: HttpEventType.DownloadProgress, loaded: 1024 * 1024, total: 2 * 1024 * 1024 });
    await settle(fixture);
    expect(cards()[0].querySelector('progress')!.value).toBe(1024 * 1024);
    request.flush(new Blob(['msi']));
    await settle(fixture);
    expect(saved).toEqual([{ name: MSI, href: 'blob:fake' }]);
    await vi.waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:fake'));
    expect(localStorage.length).toBe(0);
    expect(document.querySelector('a[download]')).toBeNull();
  });

  it('downloads the signature the same way', async () => {
    await open();
    button(cards()[0], 'Descargar la firma')!.click();
    await settle(fixture);
    backend.expectOne(`/api/agent-releases/packages/${MSI}.minisig`).flush(new Blob(['sig']));
    await settle(fixture);
    expect(saved.map((s) => s.name)).toEqual([`${MSI}.minisig`]);
  });

  it('revokes the URL when saving fails, and says so', async () => {
    vi.mocked(HTMLAnchorElement.prototype.click).mockImplementation(() => {
      throw new Error('no');
    });
    await open();
    button(cards()[0], 'Descargar el paquete')!.click();
    await settle(fixture);
    backend.expectOne(`/api/agent-releases/packages/${MSI}`).flush(new Blob(['msi']));
    await settle(fixture);
    await vi.waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:fake'));
    expect(cards()[0].querySelector('[role=alert]')!.textContent).toContain('no pudo guardar');
  });

  it('translates the Problem Details of a failed download', async () => {
    await open();
    button(cards()[0], 'Descargar el paquete')!.click();
    await settle(fixture);
    backend.expectOne(`/api/agent-releases/packages/${MSI}`).flush(new Blob([JSON.stringify({ code: 'package_not_found' })]), { status: 404, statusText: 'Not Found' });
    await vi.waitFor(async () => {
      await settle(fixture);
      expect(cards()[0].querySelector('[role=alert]')?.textContent).toContain('El paquete ya no está en el servidor');
    });
    expect(saved).toEqual([]);
  });

  it.each(GONE)('does not show a link code that arrives once the person who asked %s', async (_how, next) => {
    await open();
    button(root(), 'Generar código')!.click();
    const request = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/link-codes');
    person.set(next);
    request.flush({ code: 'ABCD-1234', expiresAt: new Date(Date.now() + 600_000).toISOString(), expiresInSeconds: 600 });
    await settle(fixture);
    expect(root().textContent).not.toContain('ABCD-1234');
  });

  it('issues a link code on demand and shows the server URL', async () => {
    await open();
    button(root(), 'Generar código')!.click();
    await settle(fixture);
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/link-codes').flush({ code: 'ABCD-1234', expiresAt: new Date(Date.now() + 600_000).toISOString(), expiresInSeconds: 600 });
    await settle(fixture);
    expect(text(fixture, '[data-testid=link-code]')).toBe('ABCD-1234');
    expect(text(fixture, '[data-testid=link-server-url]')).toBe(location.origin);
  });

  describe('Android app (issue 0253)', () => {
    const card = () => root().querySelector<HTMLElement>('[data-testid=apk-card]')!;
    const content = () => card()?.textContent?.replace(/\s+/g, ' ') ?? '';

    it('shows the APK with version, size, SHA-256, signature and certificate fingerprint', async () => {
      await open(catalog(withApk()));
      expect(content()).toContain('1.1.0');
      expect(content()).toContain('8 MB');
      expect(content()).toContain('ab'.repeat(32));
      expect(text(fixture, '[data-testid=apk-fingerprint]')).toBe(FINGERPRINT);
      expect(button(card(), 'Descargar la firma (.minisig)')).toBeDefined();
      expect(cards().length).toBe(1);
    });

    it('explains the first installation and how to check the file on a computer', async () => {
      await open(catalog(withApk()));
      expect(content()).toContain('instalar apps desconocidas');
      expect(content()).toContain(`apksigner verify --print-certs ${APK}`);
      expect(content()).toContain(`minisign -Vm ${APK} -P ${KEY}`);
      expect(content()).toContain('compáralas con las de la documentación');
      expect(card().querySelector('details')).toBeNull();
    });

    it('copies the fingerprint', async () => {
      const writeText = vi.fn(async () => undefined);
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      await open(catalog(withApk()));
      expect(card()).not.toBeNull();
      button(card(), 'Copiar la huella')!.click();
      await settle(fixture);
      expect(writeText).toHaveBeenCalledWith(FINGERPRINT);
      expect(content()).toContain('Huella copiada');
    });

    it('downloads the APK', async () => {
      await open(catalog(withApk()));
      expect(card()).not.toBeNull();
      button(card(), 'Descargar el APK')!.click();
      await settle(fixture);
      backend.expectOne(`/api/agent-releases/packages/${APK}`).flush(new Blob(['apk']));
      await settle(fixture);
      expect(saved.map((s) => s.name)).toEqual([APK]);
    });

    it('says the server has no app when the catalog has no APK', async () => {
      await open();
      expect(content()).toContain('Este servidor no tiene la app Android');
      expect(cards().length).toBe(3);
    });

    it('shows the app when the catalog has no PC packages', async () => {
      await open(catalog({ version: '1.1.0', packages: [apk()] }));
      expect(content()).toContain(APK);
      expect(root().textContent).toContain('Este servidor no tiene paquetes del agente');
    });

    it.each([undefined, null, 'AB:CD', `${FINGERPRINT}; rm`])('does not show a missing or malformed fingerprint (%s)', async (signingCertificateSha256) => {
      await open(catalog(withApk({ signingCertificateSha256 })));
      expect(content()).toContain(APK);
      expect(root().querySelector('[data-testid=apk-fingerprint]')).toBeNull();
      expect(content()).toContain('no publica la huella');
    });
  });

  describe('inside the Android app (issue 0253)', () => {
    beforeEach(() => {
      // The outer setup already created the module: build it again as the app has it.
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        providers: [
          provideRouter([]),
          provideHttpClient(),
          provideHttpClientTesting(),
          { provide: AuthService, useValue: { user: person } },
          { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
        ],
      });
      backend = TestBed.inject(HttpTestingController);
    });

    it('offers no download, which would do nothing there, and says where to get the files', async () => {
      await open(catalog(withApk()));
      expect(root().textContent).toContain('APK');
      expect([...root().querySelectorAll('button')].filter((b) => b.textContent!.includes('Descargar'))).toEqual([]);
      expect(root().textContent).toContain('abre esta página en el navegador');
    });
  });
});
