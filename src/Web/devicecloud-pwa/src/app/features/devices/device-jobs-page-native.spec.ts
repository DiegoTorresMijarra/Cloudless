import { signal } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { Job } from '../../shared/api/backup-api';
import { BROWSER_SHELL, DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text, type } from '../form-testing';
import { bridgeFailure } from '../this-device/this-device-testing';
import { DeviceJobsPage } from './device-jobs-page';

const SAF = 'content://com.android.externalstorage.documents';
const TREE = `${SAF}/tree/primary%3ADocumentos`;
const DOC = `${SAF}/document/primary%3ADocuments%2Finforme%20%C3%B1.pdf`;
const GALLERY = 'content://media/external/file';
const PICK_FOLDER = 'Elegir carpeta…';
const PICK_FILE = 'Elegir fichero…';
const GALLERY_BUTTON = 'Cámara y galería';
const ROUTE = 'Ruta (acceso a todos los archivos)';

const phone = (id: string, name: string) => ({ id, userId: 'u1', name, platform: 'android', status: 'active', linkedAt: '2026-11-01T10:00:00Z', relinkedAt: null, lastSeenAt: null, revokedAt: null });

const job = (sources: Job['sources'], extra: Partial<Job> = {}): Job => ({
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
  deleteMode: 'keep',
  enabled: true,
  runRequestedAt: null,
  revision: 3,
  lastRun: null,
  ...extra,
});

function fakeBridge(deviceId = 'd1') {
  return {
    getDeviceStatus: vi.fn(async () => ({ credentialState: 'active', deviceId, jobs: [], notices: [] })),
    pickFolder: vi.fn(async (_options?: object) => ({ clientPath: TREE, displayName: 'Documentos', local: true })),
    pickDocument: vi.fn(async (_options?: object) => ({ clientPath: DOC, displayName: 'informe ñ.pdf' })),
    requestMediaAccess: vi.fn(async () => ({ missingPermissions: [] as string[], blocked: false })),
    getAllFilesAccess: vi.fn(async () => ({ granted: false, available: true })),
    openAllFilesAccessSettings: vi.fn(async () => undefined),
    refreshJobs: vi.fn(async () => undefined),
  };
}

describe('Formulario de Jobs en este móvil (issue 0248)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let bridge: ReturnType<typeof fakeBridge>;
  let gone: Set<() => void>;

  function configure(native = true, deviceId = 'd1'): void {
    bridge = fakeBridge(deviceId);
    gone = new Set();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'devices/:deviceId/jobs', component: DeviceJobsPage }], withComponentInputBinding()),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: { confirm: vi.fn(async () => true), open: vi.fn(async () => ({ nodeId: 'f1', name: 'Copias', spaceId: 's1' })) } },
        {
          provide: AuthService,
          useValue: { user: signal({ id: 'u1', role: 'user' }), onPersonGone: (listener: () => void) => (gone.add(listener), () => gone.delete(listener)) },
        },
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native } },
        { provide: DEVICE_CLOUD_BACKUP, useValue: bridge },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  }

  const root = () => harness.fixture.nativeElement as HTMLElement;
  const form = () => root().querySelector<HTMLElement>('[data-testid=job-form]')!;
  const formText = () => text(harness.fixture, '[data-testid=job-form]') ?? '';
  const buttons = (name: string) => [...root().querySelectorAll<HTMLButtonElement>('button')].filter((b) => b.textContent!.trim() === name);
  const paths = () => [...root().querySelectorAll<HTMLInputElement>('input[data-focus^=source-path-]')].map((i) => i.value);
  const names = () => [...root().querySelectorAll<HTMLInputElement>('input[data-focus^=source-name-]')].map((i) => i.value);
  const radio = (label: string) =>
    [...root().querySelectorAll('label')].find((l) => l.textContent!.trim().startsWith(label))!.querySelector('input')!;

  async function click(name: string): Promise<void> {
    const [found] = buttons(name);
    expect(found, `button ${name}`).toBeDefined();
    found.click();
    await settle(harness.fixture);
  }

  async function open(jobs: Job[] = [], devices = [phone('d1', 'Pixel')]): Promise<void> {
    harness = await RouterTestingHarness.create('/devices/d1/jobs');
    backend.expectOne((r) => r.url === '/api/devices').flush(devices);
    await settle(harness.fixture);
    backend.expectOne((r) => r.method === 'GET' && r.url === '/api/backup/jobs').flush(jobs);
    await settle(harness.fixture);
  }

  async function newJob(): Promise<void> {
    await open();
    await click('Nuevo Job');
    type(harness.fixture, '[data-focus=name]', 'Móvil');
    await click('Elegir carpeta de destino');
  }

  /** Sends the form and returns the body of the request. */
  async function save(method = 'POST'): Promise<any> {
    form().dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    const request = backend.expectOne((r) => r.method === method && r.url.startsWith('/api/backup/jobs'));
    request.flush(job(request.request.body.sources, { deleteMode: request.request.body.deleteMode }));
    await settle(harness.fixture);
    return request.request.body;
  }

  it('saves the folder chosen with the system selector as its tree URI, shown in words', async () => {
    configure();
    await newJob();
    await click(PICK_FOLDER);
    expect(formText()).toContain('Almacenamiento interno/Documentos');
    expect(formText()).not.toContain('content://');
    expect(names()).toEqual(['Documentos']);
    expect((await save()).sources).toEqual([{ name: 'Documentos', clientPath: TREE, filters: null }]);
    expect(bridge.refreshJobs).toHaveBeenCalledTimes(1);
  });

  it('saves a chosen file as its document URI, byte for byte', async () => {
    configure();
    await newJob();
    await click(PICK_FILE);
    expect((await save()).sources).toEqual([{ name: 'informe ñ.pdf', clientPath: DOC, filters: null }]);
  });

  it('saves a direct path as it comes when all-files access is granted, adding a second source after the first', async () => {
    configure();
    bridge.pickFolder.mockResolvedValue({ clientPath: '/storage/emulated/0/DCIM', displayName: 'DCIM', local: true });
    bridge.getAllFilesAccess.mockResolvedValue({ granted: true, available: true });
    await newJob();
    type(harness.fixture, '[data-focus=source-name-0]', 'Escrito');
    type(harness.fixture, '[data-focus=source-path-0]', '/storage/emulated/0/Music');
    await click(ROUTE);
    await click('Carpeta por su ruta…');
    expect(paths()).toEqual(['/storage/emulated/0/Music', '/storage/emulated/0/DCIM']);
    expect(bridge.openAllFilesAccessSettings).not.toHaveBeenCalled();
    expect((await save()).sources.map((s: any) => s.clientPath)).toEqual(['/storage/emulated/0/Music', '/storage/emulated/0/DCIM']);
  });

  it('explains «Ruta» and opens the settings without the access, and asks again on return', async () => {
    configure();
    await newJob();
    await click(ROUTE);
    expect(formText()).toContain('Con el acceso a todos los archivos');
    expect(bridge.openAllFilesAccessSettings).toHaveBeenCalledTimes(1);
    expect(buttons('Carpeta por su ruta…')).toHaveLength(0);
    bridge.getAllFilesAccess.mockResolvedValue({ granted: true, available: true });
    document.dispatchEvent(new Event('visibilitychange'));
    await settle(harness.fixture);
    await click(ROUTE);
    expect(buttons('Carpeta por su ruta…')).toHaveLength(1);
  });

  it('does not offer «Ruta» on Android 10 without the legacy storage', async () => {
    configure();
    bridge.getAllFilesAccess.mockResolvedValue({ granted: false, available: false });
    await newJob();
    expect(buttons(PICK_FOLDER)).toHaveLength(1);
    expect(buttons(ROUTE)).toHaveLength(0);
  });

  it('adds camera and gallery proposing keep, and saves propagate if the person keeps it', async () => {
    configure();
    await newJob();
    radio('Propagar').click();
    await click(GALLERY_BUTTON);
    expect(names()).toEqual(['Cámara y galería']);
    expect(formText()).toContain('Liberar espacio');
    expect(formText()).toContain('papelera de la galería');
    await click('Mantener «Propagar»');
    expect(formText()).not.toContain('Liberar espacio');
    const body = await save();
    expect(body.sources).toEqual([{ name: 'Cámara y galería', clientPath: GALLERY, filters: null }]);
    expect(body.deleteMode).toBe('propagate');
  });

  it('switches to keep on the proposal, and does not propose again when editing', async () => {
    configure();
    await newJob();
    radio('Propagar').click();
    await click(GALLERY_BUTTON);
    await click('Cambiar a «Conservar»');
    expect(radio('Conservar').checked).toBe(true);
    expect((await save()).deleteMode).toBe('keep');
  });

  it('shows no proposal when editing a Job that already copies the gallery with propagate', async () => {
    configure();
    await open([job([{ name: 'Galería', clientPath: GALLERY, filters: null }], { deleteMode: 'propagate' })]);
    await click('Editar');
    expect(formText()).toContain('Origen elegido en este móvil: Cámara y galería');
    expect(formText()).not.toContain('Liberar espacio');
  });

  it('does not add the gallery without the media permission, and says where to grant it when blocked', async () => {
    configure();
    bridge.requestMediaAccess.mockResolvedValue({ missingPermissions: ['media'], blocked: true });
    await newJob();
    await click(GALLERY_BUTTON);
    expect(formText()).toContain('Hace falta el permiso para ver las fotos y los vídeos');
    expect(formText()).toContain('Ajustes > Aplicaciones > Device Cloud > Permisos');
    expect(paths()).toEqual(['']);
    expect(names()).toEqual(['']);
  });

  it.each([
    ['media_location', 'sin él, «Cámara y galería» no se copia'],
    ['media_partial', 'solo se copiarían las elegidas'],
  ])('adds the gallery and warns about %s', async (missing, warning) => {
    configure();
    bridge.requestMediaAccess.mockResolvedValue({ missingPermissions: [missing], blocked: false });
    await newJob();
    await click(GALLERY_BUTTON);
    expect(formText()).toContain(warning);
    expect(formText()).toContain('Origen elegido en este móvil: Cámara y galería');
  });

  it.each([
    [PICK_FILE, 'pickDocument' as const, 'unsupported_provider', 'almacenamiento interno'],
    [PICK_FOLDER, 'pickFolder' as const, 'unsupported_provider', 'almacenamiento'],
    [PICK_FOLDER, 'pickFolder' as const, 'UNIMPLEMENTED', 'actualiza la app'],
  ])('%s: %s rejected with %s says what to do and changes nothing', async (name, method, code, message) => {
    configure();
    bridge[method].mockRejectedValue(bridgeFailure(code));
    await newJob();
    await click(name);
    expect(form().querySelector('[role=alert]')?.textContent).toContain(message);
    expect(paths()).toEqual(['']);
  });

  it('changes nothing when the selector is cancelled', async () => {
    configure();
    bridge.pickFolder.mockRejectedValue(bridgeFailure('cancelled_by_user'));
    await newJob();
    await click(PICK_FOLDER);
    expect(bridge.pickFolder).toHaveBeenCalledTimes(1);
    expect(form().querySelector('[role=alert]')).toBeNull();
    expect(paths()).toEqual(['']);
  });

  it('opens one selector at a time and ignores the answer once the form is closed', async () => {
    configure();
    let answer!: (value: any) => void;
    bridge.pickFolder.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    await newJob();
    await click(PICK_FOLDER);
    await click(PICK_FOLDER);
    expect(bridge.pickFolder).toHaveBeenCalledTimes(1);
    await click('Cancelar');
    await click('Nuevo Job');
    const errors = vi.spyOn(console, 'error');
    answer({ clientPath: TREE, displayName: 'Documentos', local: true });
    await settle(harness.fixture);
    expect(paths()).toEqual(['']);
    expect(errors).not.toHaveBeenCalled();
  });

  it('ignores the answer of the selector after the person leaves the session', async () => {
    configure();
    let answer!: (value: any) => void;
    bridge.pickFolder.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    await newJob();
    await click(PICK_FOLDER);
    gone.forEach((listener) => listener());
    answer({ clientPath: TREE, displayName: 'Documentos', local: true });
    await settle(harness.fixture);
    expect(paths()).toEqual(['']);
  });

  it('grants a SAF source again with its own URI, and keeps it when another one is chosen', async () => {
    configure();
    bridge.pickFolder.mockRejectedValueOnce(bridgeFailure('regrant_mismatch'));
    await open([job([{ name: 'Docs', clientPath: TREE, filters: null }])]);
    await click('Editar');
    await click('Volver a conceder');
    expect(bridge.pickFolder).toHaveBeenLastCalledWith({ regrantFor: TREE });
    expect(form().querySelector('[role=alert]')?.textContent).toContain('no es la de este origen');
    expect(formText()).toContain('Almacenamiento interno/Documentos');
    await click('Volver a conceder');
    expect(formText()).toContain('Permiso concedido de nuevo');
    expect((await save('PUT')).sources).toEqual([{ name: 'Docs', clientPath: TREE, filters: null }]);
  });

  it('lets the person drop the chosen source and type a path', async () => {
    configure();
    await newJob();
    await click(PICK_FOLDER);
    await click('Quitar este origen');
    expect(paths()).toEqual(['']);
    expect(names()).toEqual(['']);
  });

  it('only offers typing the path for another Device, even in the app', async () => {
    configure(true, 'other-device');
    await newJob();
    expect(bridge.getDeviceStatus).toHaveBeenCalled();
    expect(paths()).toEqual(['']);
    for (const name of [PICK_FOLDER, PICK_FILE, GALLERY_BUTTON, ROUTE]) expect(buttons(name), name).toHaveLength(0);
  });

  it('only offers typing the path in the browser and never calls the bridge', async () => {
    configure(false);
    await newJob();
    expect(buttons(PICK_FOLDER)).toHaveLength(0);
    type(harness.fixture, '[data-focus=source-name-0]', 'DCIM');
    type(harness.fixture, '[data-focus=source-path-0]', '/storage/emulated/0/DCIM');
    await save();
    expect(bridge.getDeviceStatus).not.toHaveBeenCalled();
    expect(bridge.refreshJobs).not.toHaveBeenCalled();
  });

  it('keeps the Job saved when refreshJobs fails, and refreshes on «Ejecutar ahora»', async () => {
    configure();
    bridge.refreshJobs.mockRejectedValue(bridgeFailure('network'));
    await open([job([{ name: 'Docs', clientPath: TREE, filters: null }])]);
    expect(text(harness.fixture, '[data-testid=job-row]')).toContain('Almacenamiento interno/Documentos');
    await click('Ejecutar ahora');
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/backup/jobs/j1/run-now').flush({ runRequestedAt: '2026-11-30T10:00:00Z' });
    await settle(harness.fixture);
    expect(bridge.refreshJobs).toHaveBeenCalledTimes(1);
    await click('Editar');
    await save('PUT');
    expect(bridge.refreshJobs).toHaveBeenCalledTimes(2);
    expect(root().textContent).toContain('Job «Móvil» guardado.');
    expect(root().querySelector('[role=alert]')).toBeNull();
  });

  it.each([
    ['Desactivar', (url: string) => url === '/api/backup/jobs/j1/disable' || url.startsWith('/api/backup/jobs/j1')],
    ['Eliminar', (url: string) => url === '/api/backup/jobs/j1'],
  ])('«%s» makes this phone read its Jobs again, and not for another Device', async (action, matches) => {
    for (const [deviceId, calls] of [['d1', 1], ['other', 0]] as const) {
      TestBed.resetTestingModule();
      configure(true, deviceId);
      await open([job([{ name: 'Docs', clientPath: TREE, filters: null }])]);
      await click(action);
      backend.expectOne((r) => r.method !== 'GET' && matches(r.url)).flush(null);
      await settle(harness.fixture);
      expect(bridge.refreshJobs, deviceId).toHaveBeenCalledTimes(calls);
    }
  });
});
