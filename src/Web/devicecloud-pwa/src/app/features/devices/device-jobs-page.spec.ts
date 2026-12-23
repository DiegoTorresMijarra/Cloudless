import { signal } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { Job } from '../../shared/api/backup-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text, type } from '../form-testing';
import { DeviceJobsPage } from './device-jobs-page';

const device = { id: 'd1', userId: 'u1', name: 'Portátil', platform: 'windows', status: 'active', linkedAt: '2026-11-01T10:00:00Z', relinkedAt: null, lastSeenAt: null, revokedAt: null };

const job = (extra: Partial<Job> = {}): Job => ({
  id: 'j1',
  deviceId: 'd1',
  name: 'Documentos',
  targetFolderId: 'f1',
  deviceRootNodeId: 'r1',
  deviceRootPath: 'Lucía/Copias/Portátil',
  deviceRootReused: false,
  sources: [{ name: 'Docs', clientPath: 'C:\\Users\\lucia\\Documentos', filters: null }],
  schedule: { kind: 'cron', intervalMinutes: null, cron: '0 8 1 * *', timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
  filters: { include: null, exclude: null, maxFileSizeBytes: null, excludeHidden: false },
  deleteMode: 'keep',
  enabled: true,
  runRequestedAt: null,
  revision: 3,
  lastRun: { runId: 'run1', state: 'completed_with_errors', startedAt: '2026-11-20T10:00:00Z', finishedAt: '2026-11-20T10:05:00Z' },
  overdueSince: '2026-11-22T10:00:00Z',
  ...extra,
});

const NETWORK_TEXT = 'Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo';

describe('DeviceJobsPage (/devices/:deviceId/jobs, issue 0169)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let dialogs: { confirm: ReturnType<typeof vi.fn>; open: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    dialogs = {
      confirm: vi.fn(async () => true),
      open: vi.fn(() => Promise.resolve({ nodeId: 'f1', name: 'Copias', spaceId: 's1' })),
    };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'devices/:deviceId/jobs', component: DeviceJobsPage }], withComponentInputBinding()),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
        { provide: AuthService, useValue: { user: signal({ id: 'u1', role: 'superadmin' }) } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => harness.fixture.nativeElement as HTMLElement;
  const button = (name: string) => [...root().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === name);
  const expect1 = (method: string, url: string) => backend.expectOne((r) => r.method === method && r.url === url);

  async function click(name: string): Promise<void> {
    const found = button(name);
    expect(found, `button ${name}`).toBeDefined();
    found!.click();
    await settle(harness.fixture);
  }

  async function open(jobs: Job[], userId?: string): Promise<void> {
    harness = await RouterTestingHarness.create(`/devices/d1/jobs${userId ? `?userId=${userId}` : ''}`);
    const devices = expect1('GET', '/api/devices');
    expect(devices.request.params.get('userId')).toBe(userId ?? null);
    devices.flush([{ ...device, userId: userId ?? 'u1' }]);
    await settle(harness.fixture);
    const list = expect1('GET', '/api/backup/jobs');
    expect([list.request.params.get('deviceId'), list.request.params.get('userId')]).toEqual(['d1', userId ?? null]);
    list.flush(jobs);
    await settle(harness.fixture);
  }

  async function fill(path: string): Promise<void> {
    await click('Nuevo Job');
    type(harness.fixture, '[data-focus=name]', 'Documentos');
    await click('Elegir carpeta de destino');
    type(harness.fixture, '[data-focus=source-name-0]', 'NAS');
    type(harness.fixture, '[data-focus=source-path-0]', path);
    await settle(harness.fixture);
  }

  async function save(): Promise<void> {
    root().querySelector('[data-testid=job-form]')!.dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
  }

  it('shows the owner each Job with its last Run, overdue mark, device paths and actions, even being superadmin', async () => {
    await open([job()]);
    const row = text(harness.fixture, '[data-testid=job-row]')!;
    expect(row).toContain('Documentos');
    expect(row).toContain('Completada con errores');
    expect(row).toContain('Atrasado');
    expect(row).toContain('C:\\Users\\lucia\\Documentos');
    for (const name of ['Nuevo Job', 'Editar', 'Ejecutar ahora', 'Desactivar', 'Eliminar']) expect(button(name), name).toBeDefined();
  });

  it('is read only and hides device paths when looking at another user', async () => {
    await open([job({ sources: [{ name: 'Docs', filters: null }] })], 'u2');
    const row = text(harness.fixture, '[data-testid=job-row]')!;
    expect(row).toContain('Docs');
    expect(row).not.toContain('C:\\');
    for (const name of ['Nuevo Job', 'Editar', 'Ejecutar ahora', 'Desactivar', 'Eliminar']) expect(button(name), name).toBeUndefined();
  });

  it('rejects a UNC path next to its field and sends nothing', async () => {
    await open([]);
    await fill('\\\\nas\\fotos');
    await save();
    const path = root().querySelector<HTMLInputElement>('[data-focus=source-path-0]')!;
    expect(path.getAttribute('aria-invalid')).toBe('true');
    expect(text(harness.fixture, '[data-testid=job-form] [role=alert]')).toContain(NETWORK_TEXT);
    expect(document.activeElement?.id).toBe(path.id);
    backend.expectNone('/api/backup/jobs');
  });

  it('shows the server network_path_not_supported next to that source and keeps what was written', async () => {
    await open([]);
    await fill('C:\\fotos');
    await save();
    expect1('POST', '/api/backup/jobs').flush(
      { code: 'invalid_client_path', reason: 'network_path_not_supported', source: 'NAS', platform: 'Windows' },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid=job-form] [role=alert]')).toContain(NETWORK_TEXT);
    expect(root().querySelector<HTMLInputElement>('[data-focus=source-path-0]')!.value).toBe('C:\\fotos');
    expect(root().querySelector('[data-focus=source-path-0]')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('warns with the path when the Device folder is reused', async () => {
    await open([]);
    await fill('C:\\fotos');
    await save();
    const post = expect1('POST', '/api/backup/jobs');
    expect(post.request.body.targetFolderId).toBe('f1');
    post.flush(job({ deviceRootReused: true }), { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect1('GET', '/api/backup/jobs').flush([job()]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid=job-root-warning]')).toContain('Lucía/Copias/Portátil');
    expect(root().querySelector('[data-testid=job-form]')).toBeNull();
    expect(document.activeElement).not.toBe(document.body);
  });

  it('keeps what was written after a 412 and saves again with the new revision', async () => {
    await open([job()]);
    await click('Editar');
    type(harness.fixture, '[data-focus=name]', 'Mis documentos');
    await save();
    const put = expect1('PUT', '/api/backup/jobs/j1');
    expect(put.request.headers.get('If-Match')).toBe('"3"');
    expect(put.request.body.schedule.cron).toBe('0 8 1 * *');
    put.flush({ code: 'revision_mismatch' }, { status: 412, statusText: 'Precondition Failed' });
    await settle(harness.fixture);
    expect1('GET', '/api/backup/jobs/j1').flush(job({ revision: 4, name: 'Otro' }));
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid=job-form]')).toContain('Otra persona lo cambió; revisa los datos');
    expect(root().querySelector<HTMLInputElement>('[data-focus=name]')!.value).toBe('Mis documentos');
    await save();
    const again = expect1('PUT', '/api/backup/jobs/j1');
    expect(again.request.headers.get('If-Match')).toBe('"4"');
    again.flush(job({ revision: 5 }));
    await settle(harness.fixture);
    expect1('GET', '/api/backup/jobs').flush([job()]);
  });

  it.each([
    ['invalid_schedule', 400, 'La pauta no es válida'],
    ['node_action_denied', 403, 'No tienes permiso para hacer esto'],
    ['job_name_taken', 409, 'Ya hay un Job con ese nombre'],
  ])('shows %s in the form', async (code, status, expected) => {
    await open([]);
    await fill('C:\\fotos');
    await save();
    expect1('POST', '/api/backup/jobs').flush({ code }, { status, statusText: 'x' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid=job-form]')).toContain(expected);
    expect(document.activeElement).not.toBe(document.body);
  });

  it('explains what propagate does before saving', async () => {
    await open([]);
    await click('Nuevo Job');
    const form = text(harness.fixture, '[data-testid=job-form]')!;
    expect(form).toContain('se mandan a la papelera');
    expect(form).toContain('pendientes de tu aprobación');
  });

  it('tells when the Device will pick up a «run now»', async () => {
    await open([job()]);
    await click('Ejecutar ahora');
    expect1('POST', '/api/backup/jobs/j1/run-now').flush({ runRequestedAt: '2026-11-23T10:00:00Z' }, { status: 202, statusText: 'Accepted' });
    await settle(harness.fixture);
    expect1('GET', '/api/backup/jobs').flush([job()]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid=job-status]')).toContain('El equipo lo recogerá en su próxima consulta');
  });

  it('deletes only after confirming and keeps the focus on the page', async () => {
    await open([job()]);
    await click('Eliminar');
    expect(dialogs.confirm).toHaveBeenCalled();
    expect1('DELETE', '/api/backup/jobs/j1').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    expect1('GET', '/api/backup/jobs').flush([]);
    await settle(harness.fixture);
    expect(root().querySelector('[data-testid=job-row]')).toBeNull();
    expect(document.activeElement).not.toBe(document.body);
  });

  it('links each Job to its Runs, keeping ?userId in the read only view (issue 0170)', async () => {
    await open([job()], 'u2');
    const link = [...root().querySelectorAll<HTMLAnchorElement>('a')].find((a) => a.textContent!.trim() === 'Ver Ejecuciones');
    expect(link?.getAttribute('href')).toBe('/jobs/j1?userId=u2');
  });
});
