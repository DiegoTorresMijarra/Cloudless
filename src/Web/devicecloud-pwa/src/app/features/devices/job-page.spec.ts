import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { RunSummary } from '../../shared/api/backup-api';
import { settle, text } from '../form-testing';
import { JobPage } from './job-page';
import { device, job, summary } from './run-fixtures';

describe('JobPage (/jobs/:jobId, issue 0170)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'jobs/:jobId', component: JobPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal({ id: 'u1', role: 'user' }) } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const pendingRequests = () => backend.match((r) => r.url === '/api/backup/jobs/j1/pending-deletions');

  const root = () => harness.fixture.nativeElement as HTMLElement;
  const rows = () => [...root().querySelectorAll('[data-testid="run-row"]')];
  const moreButton = () => [...root().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === 'Cargar más');
  const expect1 = (url: string) => backend.expectOne((r) => r.method === 'GET' && r.url === url);

  async function flush(url: string, body: Parameters<ReturnType<typeof expect1>['flush']>[0]): Promise<void> {
    expect1(url).flush(body);
    await settle(harness.fixture);
  }

  async function open(items: RunSummary[], { nextCursor = null as string | null, url = '/jobs/j1', ownDevices = [device], overdueSince = null as string | null } = {}): Promise<void> {
    harness = await RouterTestingHarness.create(url);
    await flush('/api/backup/jobs/j1', job);
    await flush('/api/devices', ownDevices);
    await flush('/api/backup/devices/d1/status', { lastContactAt: '2026-11-25T08:00:00Z', jobs: [{ id: 'j1', overdueSince }] });
    await flush('/api/backup/jobs/j1/runs', { items, nextCursor });
    // Only the owner asks; the specs of the other view check that there is no request.
    if (ownDevices.length) pendingRequests().forEach((r) => r.flush([]));
    await settle(harness.fixture);
  }

  it('lists the Runs with state, counters and reason, and the state of the Device', async () => {
    await open([summary('r2', { state: 'failed', endReason: 'quota_exceeded' }), summary('r1')], { overdueSince: '2026-11-22T10:00:00Z' });
    expect(root().querySelector('h1')!.textContent).toContain('Documentos');
    expect(text(harness.fixture, '[data-testid="job-device"]')).toContain('Último contacto del Dispositivo');
    expect(text(harness.fixture, '[data-testid="job-overdue"]')).toContain('Atrasado desde el');
    expect(rows()).toHaveLength(2);
    const first = text(harness.fixture, '[data-testid="run-row"]')!;
    expect(first).toContain('Fallida');
    expect(first).toContain('10 vistos');
    expect(first).toContain('5 pendientes de borrar');
    expect(first).toContain('cuota');
    expect(rows()[0].querySelector('a')!.getAttribute('href')).toBe('/runs/r2');
    expect(moreButton()).toBeUndefined();
  });

  it('says that a Job that is gone or of another account does not exist', async () => {
    harness = await RouterTestingHarness.create('/jobs/j1');
    expect1('/api/backup/jobs/j1').flush({ code: 'job_not_found' }, { status: 404, statusText: 'Not Found' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('No existe o no tienes acceso');
  });

  it('appends the next page without repeating a Run and keeps the focus on the first new one', async () => {
    await open([summary('r3'), summary('r2')], { nextCursor: 'abc' });
    moreButton()!.click();
    await settle(harness.fixture);
    const next = expect1('/api/backup/jobs/j1/runs');
    expect(next.request.params.get('cursor')).toBe('abc');
    next.flush({ items: [summary('r2'), summary('r1')], nextCursor: null });
    await settle(harness.fixture);
    expect(rows().map((r) => r.querySelector('a')!.getAttribute('href'))).toEqual(['/runs/r3', '/runs/r2', '/runs/r1']);
    expect(moreButton()).toBeUndefined();
    expect(document.activeElement).toBe(rows()[2].querySelector('a'));
  });

  it('keeps the list and the button when the next page fails', async () => {
    await open([summary('r2')], { nextCursor: 'abc' });
    moreButton()!.click();
    await settle(harness.fixture);
    expect1('/api/backup/jobs/j1/runs').flush({ code: 'invalid_cursor' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    expect(rows()).toHaveLength(1);
    expect(moreButton()).toBeDefined();
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
  });

  it('keeps ?userId in the links of the read only view', async () => {
    await open([summary('r1')], { url: '/jobs/j1?userId=u2', ownDevices: [] });
    expect(rows()[0].querySelector('a')!.getAttribute('href')).toBe('/runs/r1?userId=u2');
    expect(root().querySelector<HTMLAnchorElement>('[data-testid="job-back"]')!.getAttribute('href')).toBe('/devices/d1/jobs?userId=u2');
  });

  it('says when the Job has no Runs', async () => {
    await open([]);
    expect(text(harness.fixture, '[data-testid="runs-empty"]')).toBe('Este Job todavía no tiene Ejecuciones.');
  });

  it('shows the pending deletion to the owner of the Job', async () => {
    harness = await RouterTestingHarness.create('/jobs/j1');
    await flush('/api/backup/jobs/j1', job);
    await flush('/api/devices', [device]);
    await flush('/api/backup/devices/d1/status', { lastContactAt: null, jobs: [] });
    await flush('/api/backup/jobs/j1/runs', { items: [], nextCursor: null });
    await flush('/api/backup/jobs/j1/pending-deletions', [
      { id: 'p1', state: 'pending', fileCount: 150, createdAt: '2026-11-25T08:00:00Z', expiresAt: '2026-12-02T08:00:00Z' },
    ]);
    expect(text(harness.fixture, '[data-testid="pending-notice"]')).toContain('150 ficheros');
  });

  it('does not ask for the pending deletions of a Job of another user, only the Runs counter (Q83)', async () => {
    await open([summary('r1')], { url: '/jobs/j1?userId=u2', ownDevices: [] });
    expect(pendingRequests()).toHaveLength(0);
    expect(root().querySelector('app-pending-deletion-section')).toBeNull();
    expect(text(harness.fixture, '[data-testid="run-row"]')).toContain('5 pendientes de borrar');
  });

  describe('read again with more new Runs than one page', () => {
    const hrefs = () => rows().map((r) => r.querySelector('a')!.getAttribute('href'));

    async function revisit(items: RunSummary[], nextCursor: string | null): Promise<void> {
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
      await settle(harness.fixture);
      await flush('/api/backup/jobs/j1', job);
      await flush('/api/backup/devices/d1/status', { lastContactAt: null, jobs: [] });
      await flush('/api/backup/jobs/j1/runs', { items, nextCursor });
      pendingRequests().forEach((r) => r.flush([]));
      await settle(harness.fixture);
    }

    it('replaces the list and the cursor, so that «Cargar más» leaves no gap', async () => {
      await open([summary('r2'), summary('r1')], { nextCursor: 'old' });
      await revisit([summary('r6'), summary('r5')], 'new');
      expect(hrefs()).toEqual(['/runs/r6', '/runs/r5']);
      moreButton()!.click();
      await settle(harness.fixture);
      const next = expect1('/api/backup/jobs/j1/runs');
      expect(next.request.params.get('cursor')).toBe('new');
      next.flush({ items: [summary('r4')], nextCursor: null });
      await settle(harness.fixture);
    });

    it('drops the page of «Cargar más» that was asked for before replacing the list', async () => {
      await open([summary('r2')], { nextCursor: 'old' });
      moreButton()!.click();
      await settle(harness.fixture);
      const stale = expect1('/api/backup/jobs/j1/runs');
      await revisit([summary('r6'), summary('r5')], 'new');
      stale.flush({ items: [summary('r1')], nextCursor: null });
      await settle(harness.fixture);
      expect(hrefs()).toEqual(['/runs/r6', '/runs/r5']);
      expect(moreButton()).toBeDefined();
    });
  });

  describe('read again', () => {
    async function expectFreshRuns(): Promise<void> {
      // What was on screen stays while it is read.
      expect(rows()).toHaveLength(1);
      await flush('/api/backup/jobs/j1', job);
      await flush('/api/backup/devices/d1/status', { lastContactAt: null, jobs: [] });
      await flush('/api/backup/jobs/j1/runs', { items: [summary('r2'), summary('r1')], nextCursor: null });
      // The deletions waiting are what a notification may be about.
      const deletions = pendingRequests();
      expect(deletions).toHaveLength(1);
      deletions[0].flush([]);
      await settle(harness.fixture);
      expect(rows()).toHaveLength(2);
      expect(text(harness.fixture, '[data-testid="job-device"]')).toContain('todavía no ha contactado');
    }

    it('when the app navigates to it again, as a tapped notification does', async () => {
      await open([summary('r1')]);
      await TestBed.inject(Router).navigateByUrl('/jobs/j1', { onSameUrlNavigation: 'reload' });
      await settle(harness.fixture);
      await expectFreshRuns();
    });

    it('when it comes back to the front', async () => {
      await open([summary('r1')]);
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
      await settle(harness.fixture);
      await expectFreshRuns();
    });
  });
});
