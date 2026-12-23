import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { BackupHealth, HealthDevice, IngestHealth, StorageHealth } from '../../../shared/api/health-api';
import { settle, text } from '../../form-testing';
import { HealthPage } from './health-page';

const GB = 1024 ** 3;

const storage = (blobStore: Partial<StorageHealth['blobStore']> = {}): StorageHealth => ({
  blobStore: { provider: 'FileSystem', totalBytes: 100 * GB, freeBytes: 60 * GB, warn: false, ...blobStore },
  maintenance: [
    { kind: 'gc', lastRun: { startedAt: '2026-12-22T03:00:00Z', finishedAt: '2026-12-22T03:05:00Z', status: 'Succeeded' }, running: false },
    { kind: 'retention', lastRun: null, running: false },
    { kind: 'trash-purge', lastRun: { startedAt: '2026-12-22T03:00:00Z', status: 'Failed' }, running: false },
    { kind: 'usage', lastRun: { startedAt: '2026-12-23T08:00:00Z', status: 'Running' }, running: true },
  ],
});

const ingest = (staging: Partial<IngestHealth['staging']> = {}): IngestHealth => ({
  staging: { totalBytes: 50 * GB, freeBytes: 40 * GB, committedBytes: 2 * GB, warn: false, ...staging },
  maintenance: [{ kind: 'clean-staging', running: false }],
});

const device = (name: string, extra: Partial<HealthDevice> = {}): HealthDevice => ({
  deviceId: `id-${name}`,
  deviceName: name,
  platform: 'windows',
  status: 'active',
  userId: 'u-lucia',
  userName: 'lucia',
  lastContactAt: '2026-12-23T08:00:00Z',
  jobs: [],
  ...extra,
});

const overdue = (since: string) => [{ jobId: `j-${since}`, name: 'Fotos', enabled: true, overdueSince: since }];

const backup = (devices: HealthDevice[] = []): BackupHealth => ({
  devices,
  overdueJobs: 0,
  maintenance: [{ kind: 'detect-overdue', running: false }],
});

describe('HealthPage (/admin/health, issue 0168)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<HealthPage>;
  let visibility: DocumentVisibilityState = 'visible';

  beforeEach(() => {
    visibility = 'visible';
    vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility);
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    backend.verify();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  const root = () => fixture.nativeElement as HTMLElement;
  const card = (id: string) => root().querySelector<HTMLElement>(`[data-testid="health-${id}"]`)!;
  const cardText = (id: string) => text(fixture, `[data-testid="health-${id}"]`) ?? '';
  const job = (id: string, kind: string) => text(fixture, `[data-testid="health-${id}"] [data-kind="${kind}"]`) ?? '';
  const devices = () => Array.from(root().querySelectorAll('[data-testid="health-device"]'));
  const button = (scope: HTMLElement, label: string) =>
    Array.from(scope.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

  const url = (part: 'storage' | 'ingest' | 'backup') => `/api/admin/health/${part}`;
  const reply = (part: 'storage' | 'ingest' | 'backup', body: object) => backend.expectOne(url(part)).flush(body);
  const fail = (part: 'storage' | 'ingest' | 'backup') =>
    backend.expectOne(url(part)).flush({ code: 'x' }, { status: 503, statusText: 'Unavailable' });

  async function open(answers: { storage?: StorageHealth; ingest?: IngestHealth | null; backup?: BackupHealth } = {}): Promise<void> {
    fixture = TestBed.createComponent(HealthPage);
    fixture.detectChanges();
    reply('storage', answers.storage ?? storage());
    if (answers.ingest === null) fail('ingest');
    else reply('ingest', answers.ingest ?? ingest());
    reply('backup', answers.backup ?? backup());
    await settle(fixture);
  }

  it('composes the three answers in their cards', async () => {
    await open({ backup: backup([device('Portátil')]) });

    expect(cardText('storage')).toContain('60 GB libres de 100 GB');
    expect(cardText('staging')).toContain('40 GB libres de 50 GB');
    expect(cardText('staging')).toContain('2 GB');
    expect(cardText('devices')).toContain('Portátil');
    expect(cardText('devices')).toContain('lucia');
  });

  it('puts the most overdue Devices first, then the longest without contact', async () => {
    await open({
      backup: backup([
        device('Reciente'),
        device('Ayer', { jobs: overdue('2026-12-22T10:00:00Z') }),
        device('Nunca', { lastContactAt: null }),
        device('Semana', { jobs: overdue('2026-12-16T10:00:00Z') }),
        device('Antiguo', { lastContactAt: '2026-12-01T08:00:00Z' }),
      ]),
    });

    expect(devices().map((d) => d.querySelector('h3')!.textContent!.trim())).toEqual(['Semana', 'Ayer', 'Nunca', 'Antiguo', 'Reciente']);
  });

  it('marks an overdue Job with text and links to the Jobs of the Device', async () => {
    await open({
      backup: backup([
        device('Portátil', {
          jobs: [
            {
              jobId: 'j1',
              name: 'Fotos',
              enabled: true,
              lastRun: { runId: 'r1', state: 'failed', startedAt: '2026-12-22T09:00:00Z' },
              overdueSince: '2026-12-22T10:00:00Z',
            },
          ],
        }),
      ]),
    });

    const row = devices()[0] as HTMLElement;
    expect(row.textContent).toContain('Atrasado desde');
    expect(row.textContent).toContain('Fallida');
    expect(decodeURIComponent(row.querySelector('a')!.getAttribute('href')!)).toBe('/devices/id-Portátil/jobs?userId=u-lucia');
  });

  it('highlights a disk with little free space, with text', async () => {
    await open({ storage: storage({ freeBytes: 5 * GB, warn: true }) });

    expect(cardText('storage')).toContain('Queda poco espacio');
    expect(card('storage').dataset['warn']).toBe('true');
    expect(cardText('staging')).not.toContain('Queda poco espacio');
  });

  it('says «no disponible» for a store that cannot tell its size, without zeros nor errors', async () => {
    await open({ storage: storage({ provider: 'S3', totalBytes: undefined, freeBytes: undefined }) });

    expect(cardText('storage')).toContain('No disponible: el almacenamiento S3 no informa del espacio del disco');
    expect(cardText('storage')).not.toMatch(/\b0 B\b|libres|No se pudo/);
    expect(card('storage').querySelector('[role="alert"], .dc-alert')).toBeNull();
  });

  it('tells apart a maintenance job that never ran, failed, runs or succeeded, with words', async () => {
    await open();

    expect(job('storage', 'retention')).toContain('Nunca se ha ejecutado');
    expect(job('storage', 'trash-purge')).toContain('Falló');
    expect(job('storage', 'usage')).toContain('En curso');
    expect(job('storage', 'gc')).toContain('Correcta');
    expect(job('staging', 'clean-staging')).toContain('Nunca se ha ejecutado');
    expect(job('devices', 'detect-overdue')).toContain('Nunca se ha ejecutado');
  });

  it('keeps the other cards when one request fails, and retries only that one', async () => {
    await open({ ingest: null });

    expect(cardText('staging')).toContain('No se pudo cargar');
    expect(cardText('storage')).toContain('60 GB libres');
    expect(card('devices')).not.toBeNull();

    const retry = button(card('staging'), 'Reintentar');
    retry.focus();
    retry.click();
    reply('ingest', ingest());
    await settle(fixture);

    expect(cardText('staging')).not.toContain('No se pudo cargar');
    expect(cardText('staging')).toContain('40 GB libres');
    expect(document.activeElement).toBe(card('staging').querySelector('h2'));
  });

  it('reloads every 60 s only while the page is visible, without overlapping, and stops when it is left', async () => {
    vi.useFakeTimers();
    fixture = TestBed.createComponent(HealthPage);
    fixture.detectChanges();
    const storageRequest = backend.expectOne(url('storage'));
    reply('ingest', ingest());
    reply('backup', backup());

    // The storage request is still in flight: it is not asked again.
    await vi.advanceTimersByTimeAsync(60_000);
    backend.expectNone(url('storage'));
    reply('ingest', ingest());
    reply('backup', backup());
    storageRequest.flush(storage());

    visibility = 'hidden';
    document.dispatchEvent(new Event('visibilitychange'));
    await vi.advanceTimersByTimeAsync(180_000);
    backend.expectNone(() => true);

    visibility = 'visible';
    document.dispatchEvent(new Event('visibilitychange'));
    reply('storage', storage());
    reply('ingest', ingest());
    reply('backup', backup());

    fixture.destroy();
    await vi.advanceTimersByTimeAsync(180_000);
    document.dispatchEvent(new Event('visibilitychange'));
    backend.expectNone(() => true);
  });

  it('keeps the previous data with its time when a reload fails, without announcing nor moving the focus', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-23T09:00:00Z') });
    fixture = TestBed.createComponent(HealthPage);
    fixture.detectChanges();
    reply('storage', storage());
    reply('ingest', ingest());
    reply('backup', backup([device('Portátil')]));
    await vi.advanceTimersByTimeAsync(0);
    const taken = text(fixture, '[data-testid="health-storage"] [data-testid="health-time"]');
    const link = devices()[0].querySelector('a')!;
    link.focus();

    await vi.advanceTimersByTimeAsync(60_000);
    fail('storage');
    reply('ingest', ingest());
    reply('backup', backup([device('Otro', { jobs: overdue('2026-12-22T10:00:00Z') }), device('Portátil')]));
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(cardText('storage')).toContain('60 GB libres');
    expect(cardText('storage')).toContain('No se pudo actualizar');
    expect(text(fixture, '[data-testid="health-storage"] [data-testid="health-time"]')).toBe(taken);
    expect(root().querySelector('[role="alert"]')).toBeNull();
    expect(text(fixture, '[role="status"]')).toBe('');
    expect(document.activeElement).toBe(link);
  });

  it('announces only a reload the person asked for', async () => {
    await open();
    expect(text(fixture, '[role="status"]')).toBe('');

    button(root(), 'Actualizar').click();
    reply('storage', storage());
    reply('ingest', ingest());
    reply('backup', backup());
    await settle(fixture);

    expect(text(fixture, '[role="status"]')).toBe('Panel actualizado');
  });
});
