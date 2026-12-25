import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { RunDetail, RunIssue } from '../../shared/api/backup-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text } from '../form-testing';
import { detail, device, job, stats } from './run-fixtures';
import { RunPage } from './run-page';

const DENIED = 'Solo el propietario o el superadmin';

describe('RunPage (/runs/:runId, issue 0170)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let confirm: ReturnType<typeof vi.fn>;
  const user = signal({ id: 'u1', role: 'user' });

  beforeEach(() => {
    user.set({ id: 'u1', role: 'user' });
    confirm = vi.fn(async () => true);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'runs/:runId', component: RunPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: { confirm } },
        { provide: AuthService, useValue: { user } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => harness.fixture.nativeElement as HTMLElement;
  const cancelButton = () => [...root().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === 'Cancelar Ejecución');
  const expect1 = (method: string, url: string) => backend.expectOne((r) => r.method === method && r.url === url);
  const alertText = () => text(harness.fixture, '[role="alert"]');

  async function flush(method: string, url: string, body: Parameters<ReturnType<typeof expect1>['flush']>[0], options?: { status: number; statusText: string }): Promise<void> {
    expect1(method, url).flush(body, options);
    await settle(harness.fixture);
  }

  async function open(run: RunDetail, { ownDevices = [device], items = [] as RunIssue[], truncated = false, url = '/runs/run1' } = {}): Promise<void> {
    harness = await RouterTestingHarness.create(url);
    await flush('GET', '/api/backup/runs/run1', run);
    await flush('GET', '/api/backup/jobs/j1', job);
    await flush('GET', '/api/devices', ownDevices);
    await flush('GET', '/api/backup/runs/run1/issues', { items, truncated });
  }

  async function cancel(): Promise<void> {
    cancelButton()!.click();
    await settle(harness.fixture);
  }

  it('shows the state, the counters and the incidences with the server path', async () => {
    await open(detail({ state: 'completed_with_errors', finishedAt: '2026-11-20T10:05:00Z', stats: stats({ errorsByCode: { invalid_name: 2 }, warningsByCode: { future_mtime: 1 } }) }), {
      items: [
        { source: 'Docs', path: 'a/CON', code: 'invalid_name', severity: 'error' },
        { source: 'Docs', path: '', code: 'client_source_not_found', severity: 'error' },
        { source: 'Docs', path: 'b.txt', code: 'client_symlink_skipped', severity: 'warning' },
      ],
    });
    expect(root().querySelector('h1')!.textContent).toContain('Documentos');
    const counters = text(harness.fixture, '[data-testid="run-stats"]')!;
    expect(counters).toContain('Vistos 10');
    expect(counters).toContain('Pendientes de borrar 5');
    const issues = [...root().querySelectorAll('[data-testid="run-issue"]')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
    expect(issues).toHaveLength(3);
    expect(issues[0]).toContain('a/CON');
    expect(issues[1]).toContain('No se encontró el origen «Docs» en el equipo');
    expect(issues[2]).toContain('Aviso');
    expect(root().querySelector('[data-testid="run-truncated"]')).toBeNull();
    expect(cancelButton()).toBeUndefined();
  });

  it('says under an incidence of the agent what to do about it (issue 0210)', async () => {
    await open(detail({ state: 'completed_with_errors' }), {
      items: [
        { source: 'Docs', path: '', code: 'client_source_suspicious_empty', severity: 'error' },
        { source: 'Docs', path: 'a', code: 'denied', severity: 'error' },
      ],
    });
    const [empty, denied] = root().querySelectorAll('[data-testid="run-issue"]');
    expect(empty.querySelector('[data-testid="run-issue-help"]')?.textContent).toContain('envía los ficheros a la papelera desde el explorador');
    expect(denied.querySelector('[data-testid="run-issue-help"]')).toBeNull();
  });

  it('says when the list of incidences is truncated', async () => {
    await open(detail({ state: 'completed_with_errors' }), { items: [{ source: 'Docs', path: 'a', code: 'denied', severity: 'error' }], truncated: true });
    expect(text(harness.fixture, '[data-testid="run-truncated"]')).toContain('Solo se muestran las primeras incidencias');
  });

  it('lets the owner cancel an active Run after confirming, and shows the new state', async () => {
    await open(detail());
    expect(cancelButton()!.getAttribute('aria-disabled')).toBeNull();
    await cancel();
    expect(confirm).toHaveBeenCalled();
    await flush('POST', '/api/backup/runs/run1/cancel', null);
    await flush('GET', '/api/backup/runs/run1', detail({ state: 'cancelled', endReason: 'user_stopped', finishedAt: '2026-11-20T10:05:00Z' }));
    await flush('GET', '/api/backup/runs/run1/issues', { items: [], truncated: false });
    expect(text(harness.fixture, '[data-testid="run-state"]')).toContain('Cancelada');
    expect(text(harness.fixture, '[data-testid="run-reason"]')).toContain('cancelada por el usuario');
    expect(cancelButton()).toBeUndefined();
    expect(document.activeElement).toBe(root().querySelector('h1'));
  });

  it('does nothing when the confirmation is rejected', async () => {
    confirm.mockResolvedValue(false);
    await open(detail());
    await cancel();
    expect(cancelButton()).toBeDefined();
  });

  it('reloads and says so when the Run ended meanwhile (run_not_active)', async () => {
    await open(detail());
    await cancel();
    await flush('POST', '/api/backup/runs/run1/cancel', { code: 'run_not_active' }, { status: 409, statusText: 'Conflict' });
    await flush('GET', '/api/backup/runs/run1', detail({ state: 'completed', finishedAt: '2026-11-20T10:05:00Z' }));
    await flush('GET', '/api/backup/runs/run1/issues', { items: [], truncated: false });
    expect(alertText()).toBe('La Ejecución ya había terminado');
    expect(text(harness.fixture, '[data-testid="run-state"]')).toContain('Completada');
    expect(cancelButton()).toBeUndefined();
    expect(document.activeElement).toBe(root().querySelector('h1'));
  });

  it('shows the reason of a 403 run_not_manageable', async () => {
    await open(detail());
    await cancel();
    await flush('POST', '/api/backup/runs/run1/cancel', { code: 'run_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    expect(alertText()).toBe(DENIED);
  });

  it('disables the button of a managing admin, with its reason linked to it', async () => {
    user.set({ id: 'm1', role: 'admin' });
    await open(detail(), { ownDevices: [], url: '/runs/run1?userId=u1' });
    const button = cancelButton()!;
    expect(button.getAttribute('aria-disabled')).toBe('true');
    expect(button.disabled).toBe(false);
    expect(root().querySelector(`#${button.getAttribute('aria-describedby')}`)!.textContent!.trim()).toBe(DENIED);
    await cancel();
    expect(confirm).not.toHaveBeenCalled();
    expect(root().querySelector<HTMLAnchorElement>('[data-testid="run-back"]')!.getAttribute('href')).toBe('/jobs/j1?userId=u1');
  });

  it('does not take for the owner an admin who opens the Run without ?userId', async () => {
    user.set({ id: 'm1', role: 'admin' });
    await open(detail(), { ownDevices: [] });
    expect(cancelButton()!.getAttribute('aria-disabled')).toBe('true');
  });

  it('enables the button of the superadmin on a Run of another user', async () => {
    user.set({ id: 's1', role: 'superadmin' });
    await open(detail(), { ownDevices: [] });
    expect(cancelButton()!.getAttribute('aria-disabled')).toBeNull();
  });

  it('answers a Run that does not exist or is not visible', async () => {
    harness = await RouterTestingHarness.create('/runs/run1');
    await flush('GET', '/api/backup/runs/run1', { code: 'run_not_found' }, { status: 404, statusText: 'Not Found' });
    expect(alertText()).toBe('No existe o no tienes acceso');
  });

  it('does not repaint a cancelled Run with a read that was in flight when it was cancelled', async () => {
    await open(detail());
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    await settle(harness.fixture);
    const stale = expect1('GET', '/api/backup/runs/run1');
    await cancel();
    await flush('POST', '/api/backup/runs/run1/cancel', null);
    await flush('GET', '/api/backup/runs/run1', detail({ state: 'cancelled', endReason: 'user_stopped', finishedAt: '2026-11-20T10:05:00Z' }));
    await flush('GET', '/api/backup/runs/run1/issues', { items: [], truncated: false });
    stale.flush(detail());
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid="run-state"]')).toContain('Cancelada');
    expect(cancelButton()).toBeUndefined();
  });

  describe('read again', () => {
    const finished = detail({ state: 'completed', finishedAt: '2026-11-20T10:05:00Z' });

    async function expectFreshRun(): Promise<void> {
      expect(root().querySelector('h1')!.textContent).toContain('Documentos');
      await flush('GET', '/api/backup/runs/run1', finished);
      await flush('GET', '/api/backup/runs/run1/issues', { items: [], truncated: false });
      expect(text(harness.fixture, '[data-testid="run-state"]')).toContain('Completada');
    }

    it('when the app navigates to it again, as a tapped notification does', async () => {
      await open(detail());
      await TestBed.inject(Router).navigateByUrl('/runs/run1', { onSameUrlNavigation: 'reload' });
      await settle(harness.fixture);
      await expectFreshRun();
    });

    it('when it comes back to the front', async () => {
      await open(detail());
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
      await settle(harness.fixture);
      await expectFreshRun();
    });
  });
});
