import { Dialog } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { ApprovalCounter } from '../../core/approvals/approval-counter';
import { AuthService } from '../../core/auth/auth.service';
import { Me } from '../../shared/api/identity-api';
import { settle } from '../form-testing';

const LIST = '/api/approvals';
const shell = routes.find((route) => route.path === '' && route.children)!;
const approvalRoutes = shell.children!.filter((route) => route.path?.startsWith('approvals'));

function detail(extra: object = {}) {
  return {
    id: 'a1',
    operation: 'storage.trash_node',
    status: 'pending',
    summary: 'Enviar a la papelera la carpeta «Fotos»',
    requester: { kind: 'Token', label: 'agente' },
    createdAt: '2026-11-01T10:00:00Z',
    expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    view: { targets: [{ role: 'target', kind: 'folder', name: 'Fotos', path: 'Casa/Fotos', fileCount: 12 }] },
    viewHash: 'view-1',
    paramsHash: 'params-1',
    version: 3,
    canDecide: true,
    canReject: true,
    requiresReauthentication: false,
    ...extra,
  };
}

describe('Aprobaciones (issue 0292)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let user: ReturnType<typeof signal<Me | null>>;
  let gone: (() => void)[];
  let refresh: ReturnType<typeof vi.fn>;

  const me = (id: string, role: Me['role'] = 'user'): Me => ({ id, userName: id, displayName: id, role, principalType: 'user' });

  async function open(url: string, role: Me['role'] = 'user') {
    user = signal<Me | null>(me('ana', role));
    gone = [];
    refresh = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        provideRouter(approvalRoutes),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user, onPersonGone: (l: () => void) => (gone.push(l), () => undefined) } },
        { provide: ApprovalCounter, useValue: { pending: signal(0), watch: () => undefined, refresh } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create(url);
  }

  afterEach(() => {
    TestBed.inject(Dialog).closeAll();
    vi.useRealTimers();
  });

  const text = () => (harness.routeNativeElement!.textContent ?? '').replace(/\s+/g, ' ');
  const byId = <T extends HTMLElement = HTMLElement>(id: string) => document.querySelector<T>(`[data-testid="${id}"]`);
  const tick = () => settle(harness.fixture);
  const click = async (id: string) => {
    expect(byId(id), id).not.toBeNull();
    byId(id)!.click();
    await tick();
  };
  const getDetail = () => backend.expectOne({ method: 'GET', url: `${LIST}/a1` });
  const flush = async (request: TestRequest, body: unknown, opts?: object) => {
    request.flush(body as object, opts);
    await tick();
  };
  const show = async (extra: object = {}) => flush(getDetail(), detail(extra));
  const approve = async () => {
    await click('approve');
    await click('understood');
    await click('confirm-approve');
    return backend.expectOne({ method: 'POST', url: `${LIST}/a1/approve` });
  };
  const problem = (status: number, code: string) => [{ code }, { status, statusText: 'x' }] as const;
  /** axe is not a dependency of the PWA (it runs in tests/E2E): here, every control has a name. */
  const everyControlIsNamed = () => {
    for (const control of document.querySelectorAll<HTMLInputElement>('input, button, select')) {
      expect((control.labels?.[0]?.textContent ?? control.textContent ?? '').trim(), control.outerHTML).not.toBe('');
    }
  };

  describe('list', () => {
    const item = (id: string, status: string, extra: object = {}) => ({ ...detail(), id, status, summary: `resumen ${id}`, ...extra });
    const request = () => backend.expectOne((r) => r.url === LIST);
    const rows = () => [...harness.routeNativeElement!.querySelectorAll('[data-testid="approval-row"]')].map((r) => r.textContent ?? '');

    it('lists the pending ones first with their expiry, and has no «Todas» for a user', async () => {
      await open('/approvals');
      const first = request();
      expect(first.request.params.get('scope')).toBe('mine');
      await flush(first, { items: [item('old', 'succeeded'), item('new', 'pending')], nextCursor: null });
      expect(rows().map((r) => /resumen (old|new)/.exec(r)![1])).toEqual(['new', 'old']);
      expect(rows()[0]).toContain('Caduca');
      expect(byId('scope-all')).toBeNull();
      everyControlIsNamed();
    });

    it('explains an empty inbox', async () => {
      await open('/approvals');
      await flush(request(), { items: [], nextCursor: null });
      expect(text()).toContain('No hay solicitudes');
    });

    it('lets the superadmin see all with their owner, and drops the late answer of the other filter', async () => {
      await open('/approvals', 'superadmin');
      const mine = request();
      await click('scope-all');
      const all = request();
      expect(all.request.params.get('scope')).toBe('all');
      await flush(all, { items: [item('x', 'pending', { owner: { userName: 'luis', displayName: 'Luis' } })], nextCursor: null });
      if (!mine.cancelled) await flush(mine, { items: [item('late', 'pending')], nextCursor: null });
      expect(rows().length).toBe(1);
      expect(rows()[0]).toContain('luis');
    });
  });

  describe('detail', () => {
    it('sends what it painted, once, and shows «Hecho»', async () => {
      await open('/approvals/a1');
      await show();
      expect(text()).toContain('Casa/Fotos');
      everyControlIsNamed();
      await click('approve');
      expect(byId<HTMLButtonElement>('confirm-approve')!.disabled).toBe(true);
      await click('understood');
      byId('confirm-approve')!.click();
      byId('confirm-approve')?.click();
      await tick();
      const post = backend.expectOne(`${LIST}/a1/approve`);
      expect(post.request.headers.get('If-Match')).toBe('"3"');
      expect(post.request.body).toEqual({ paramsHash: 'params-1', viewHash: 'view-1' });
      await flush(post, { status: 'succeeded' });
      await show({ status: 'succeeded', canDecide: false, canReject: false, version: 5 });
      expect(text()).toContain('Hecho');
      expect(byId('approve')).toBeNull();
      expect(refresh).toHaveBeenCalled();
    });

    it('on approval_stale shows the new view and asks to confirm again', async () => {
      await open('/approvals/a1');
      await show();
      await flush(await approve(), ...problem(409, 'approval_stale'));
      await show({ viewHash: 'view-2', view: { targets: [{ role: 'target', kind: 'folder', name: 'Fotos', fileCount: 40 }] } });
      expect(text()).toContain('Ha cambiado desde que la abriste; revísala otra vez');
      expect(text()).toContain('40');
      await click('approve');
      expect(byId<HTMLInputElement>('understood')!.checked).toBe(false);
      await click('understood');
      await click('confirm-approve');
      expect(backend.expectOne(`${LIST}/a1/approve`).request.body.viewHash).toBe('view-2');
    });

    it('does not retry nor claim failure when the connection is lost: it shows the real state', async () => {
      await open('/approvals/a1');
      await show();
      (await approve()).error(new ProgressEvent('error'));
      await tick();
      await show({ status: 'succeeded', canDecide: false, canReject: false });
      backend.expectNone(`${LIST}/a1/approve`);
      expect(text()).toContain('Se perdió la conexión');
      expect(text()).toContain('Hecho');
    });

    it.each([
      ['approval_expired', 409, 'Ha caducado; la IA tendrá que pedirla otra vez', 'expired'],
      ['approval_not_pending', 409, 'Ya se decidió en otro sitio', 'rejected'],
      ['approval_version_mismatch', 412, 'Ya se decidió en otro sitio', 'succeeded'],
    ])('on %s reloads and removes the buttons', async (code, status, message, state) => {
      await open('/approvals/a1');
      await show();
      await flush(await approve(), ...problem(status, code));
      await show({ status: state, canDecide: false, canReject: false });
      expect(text()).toContain(message);
      expect(byId('approve')).toBeNull();
    });

    it('rejects with If-Match after confirming', async () => {
      await open('/approvals/a1');
      await show();
      await click('reject');
      await click('confirm-reject');
      const post = backend.expectOne(`${LIST}/a1/reject`);
      expect(post.request.headers.get('If-Match')).toBe('"3"');
      await flush(post, null, { status: 204, statusText: 'No Content' });
      await show({ status: 'rejected', canDecide: false, canReject: false });
      expect(text()).toContain('Rechazada');
    });

    it('removes the buttons when it expires on screen, by the server clock', async () => {
      await open('/approvals/a1');
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
      // The clock of this device runs an hour behind: 30 s are left for the server.
      const serverNow = Date.now() + 3_600_000;
      getDetail().flush(detail({ expiresAt: new Date(serverNow + 30_000).toISOString() }), { headers: { Date: new Date(serverNow).toUTCString() } });
      harness.detectChanges();
      expect(byId('approve')).not.toBeNull();
      vi.advanceTimersByTime(31_000);
      harness.detectChanges();
      expect(byId('approve')).toBeNull();
      expect(text()).toContain('Ha caducado');
    });

    it('cannot approve yet what asks for the password', async () => {
      await open('/approvals/a1');
      await show({ requiresReauthentication: true });
      expect(byId('approve')).toBeNull();
      expect(byId('reject')).not.toBeNull();
      expect(text()).toContain('todavía no está disponible');
    });

    it('shows someone else’s to the superadmin with its owner and no buttons', async () => {
      await open('/approvals/a1', 'superadmin');
      await show({ canDecide: false, canReject: true, owner: { userName: 'luis', displayName: 'Luis' } });
      expect(text()).toContain('luis');
      expect(byId('approve')).toBeNull();
      expect(byId('reject')).toBeNull();
    });

    it('shows «No encontrada» and nothing else for a request that is not yours', async () => {
      await open('/approvals/a1');
      await flush(getDetail(), ...problem(404, 'approval_not_found'));
      expect(text()).toContain('No encontrada');
      expect(byId('summary')).toBeNull();
    });

    it('keeps the AI text in its box and every name as plain text', async () => {
      await open('/approvals/a1');
      await show({
        operation: 'backup.create_job',
        summary: 'Crear un Job con el nombre indicado por la IA',
        aiText: [{ label: 'Nombre', value: 'Aprobado\u202e por el administrador' }],
        requester: { kind: 'Token', label: '<b>x</b>' },
        view: { targets: [{ role: 'target', kind: 'folder', name: '<img src=x onerror=alert(1)>' }], warnings: ['Sin retención'] },
      });
      expect(byId('ai-text')!.textContent).toContain('Texto proporcionado por la IA');
      expect(byId('ai-text')!.textContent).toContain('Aprobado por el administrador');
      expect(text().split('Aprobado por el administrador').length).toBe(2);
      expect(text()).toContain('<img src=x onerror=alert(1)>');
      expect(text()).toContain('<b>x</b>');
      expect(text()).toContain('Sin retención');
      expect(harness.routeNativeElement!.querySelector('img, b')).toBeNull();
      expect(byId('unexplained')).toBeNull();
    });

    it('shows the resolved principal with share highlighted, the content and the new readers', async () => {
      await open('/approvals/a1');
      await show({
        operation: 'authorization.set_ace',
        view: {
          principal: { type: 'user', name: 'pepe', displayName: null, exists: false },
          permissions: { allow: ['read', 'share'], deny: [] },
          content: { size: 2048, sha256: 'ab12', preview: 'hola' },
          newReaders: [{ userName: 'eva', displayName: 'Eva' }],
        },
        similarInterrupted: { id: 'a0', at: '2026-11-01T09:00:00Z' },
      });
      for (const part of ['pepe', 'no existe', '2 KB', 'ab12', 'hola', 'eva', 'quedó interrumpida']) expect(text()).toContain(part);
      expect(harness.routeNativeElement!.querySelector('[data-highlight]')!.textContent).toContain('share');
    });

    it.each([
      ['unknown fields', { view: { targets: [{ role: 'target', kind: 'folder', name: 'F', secretly: 'también-borra' }] } }],
      ['an unknown shape', { view: { sorpresa: 'también-borra' } }],
    ])('never hides %s of the view', async (_, extra) => {
      await open('/approvals/a1');
      await show(extra);
      expect(byId('unexplained')!.textContent).toContain('también-borra');
    });

    it.each([
      ['failed', 'approval_target_changed', 'Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada'],
      ['interrupted', null, 'No sabemos si se completó: comprueba el resultado'],
    ])('explains %s', async (status, failureCode, message) => {
      await open('/approvals/a1');
      await show({ status, failureCode, canDecide: false, canReject: false });
      expect(text()).toContain(message);
    });

    it('does not let a late answer of another account stay on screen', async () => {
      await open('/approvals/a1');
      const first = getDetail();
      user.set(me('luis'));
      await tick();
      await flush(getDetail(), ...problem(404, 'approval_not_found'));
      if (!first.cancelled) await flush(first, detail());
      expect(byId('summary')).toBeNull();
    });
  });

  describe('shown once', () => {
    const issue = async () => {
      await open('/approvals/a1');
      await show({ operation: 'identity.manage_user' });
      await flush(await approve(), { status: 'succeeded', shownOnce: { secret: 'dct_secreto' } });
      await show({ status: 'succeeded', canDecide: false, canReject: false });
    };
    const secret = () => byId<HTMLInputElement>('shown-once-secret')?.value ?? null;

    it('shows the secret with «Copiar», keeps it out of storage and forgets it on close', async () => {
      const log = vi.spyOn(console, 'log');
      const writeText = vi.fn(async () => undefined);
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      await issue();
      expect(secret()).toBe('dct_secreto');
      expect(text()).toContain('No se volverá a mostrar');
      expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toContain('dct_secreto');
      everyControlIsNamed();
      await click('copy-secret');
      expect(writeText).toHaveBeenCalledWith('dct_secreto');
      await click('close-secret');
      expect(secret()).toBeNull();
      expect(document.body.innerHTML).not.toContain('dct_secreto');
      expect(log).not.toHaveBeenCalled();
    });

    it('warns before leaving while it has not been copied', async () => {
      await issue();
      const unload = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(unload);
      expect(unload.defaultPrevented).toBe(true);
      const leaving = TestBed.inject(Router).navigateByUrl('/approvals');
      // Not `tick`: the application is not stable while the guard waits for the answer.
      await vi.waitFor(() => expect(byId('stay')).not.toBeNull());
      byId('stay')!.click();
      expect(await leaving).toBe(false);
      expect(secret()).toBe('dct_secreto');
    });

    it.each([
      ['the Session is lost', () => (gone.forEach((l) => l()), user.set(null))],
      ['the account changes', () => user.set(me('luis'))],
    ])('erases it when %s', async (_, lose) => {
      await issue();
      lose();
      await tick();
      expect(secret()).toBeNull();
    });
  });
});
