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
    requester: { kind: 'token', label: 'agente' },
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
  let rejections: ReturnType<typeof signal<number>>;

  const me = (id: string, role: Me['role'] = 'user'): Me => ({ id, userName: id, displayName: id, role, principalType: 'user' });

  async function open(url: string, role: Me['role'] = 'user') {
    user = signal<Me | null>(me('ana', role));
    gone = [];
    refresh = vi.fn();
    rejections = signal(0);
    TestBed.configureTestingModule({
      providers: [
        provideRouter(approvalRoutes),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user, onPersonGone: (l: () => void) => (gone.push(l), () => undefined) } },
        { provide: ApprovalCounter, useValue: { pending: signal(0), rejectedBySuperadmin: rejections, watch: () => undefined, refresh } },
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

    it.each([
      ['token', 'Token de IA'],
      ['clientGrant', 'Cliente OAuth'],
      ['otraCosa', 'Credencial de IA'],
    ])('names the requester kind %s in words', async (kind, label) => {
      await open('/approvals');
      await flush(request(), { items: [item('a', 'pending', { requester: { kind, label: 'agente' } })] });
      expect(rows()[0]).toContain(`Lo pide agente (${label})`);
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

    const button = (label: string) => [...harness.routeNativeElement!.querySelectorAll('button')].find((b) => b.textContent!.trim() === label);
    const press = async (label: string) => {
      expect(button(label), label).toBeDefined();
      button(label)!.click();
      await tick();
    };
    async function twoPages() {
      await open('/approvals');
      await flush(request(), { items: [item('a', 'pending')], nextCursor: 'c1' });
      await press('Cargar más');
    }

    it('keeps the list when «Cargar más» fails, and retries the same page', async () => {
      await twoPages();
      await flush(request(), ...problem(500, 'internal'));
      expect(rows().length).toBe(1);
      expect(button('Cargar más')).toBeUndefined();

      await press('Reintentar');
      const again = request();
      expect(again.request.params.get('cursor')).toBe('c1');
      await flush(again, { items: [item('b', 'succeeded')], nextCursor: null });
      expect(rows().length).toBe(2);
      expect(button('Reintentar')).toBeUndefined();
    });

    it('starts over on invalid_cursor', async () => {
      await twoPages();
      await flush(request(), ...problem(400, 'invalid_cursor'));
      const fresh = request();
      expect(fresh.request.params.get('cursor')).toBeNull();
      await flush(fresh, { items: [item('z', 'pending')], nextCursor: null });
      expect(rows().length).toBe(1);
      expect(rows()[0]).toContain('resumen z');
    });

    it('does not cut what was loaded when the tab comes back', async () => {
      await twoPages();
      await flush(request(), { items: [item('b', 'succeeded')], nextCursor: 'c2' });

      document.dispatchEvent(new Event('visibilitychange'));
      await tick();
      await flush(request(), { items: [item('n', 'pending'), item('a', 'rejected')], nextCursor: 'c0' });

      expect(rows().map((r) => /resumen (\w)/.exec(r)![1])).toEqual(['n', 'a', 'b']);
      await press('Cargar más');
      expect(request().request.params.get('cursor')).toBe('c2');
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
      expect(text()).toContain('El servidor no ha confirmado la operación.');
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

    it('shows someone else’s to the superadmin with its owner and no buttons', async () => {
      await open('/approvals/a1', 'superadmin');
      await show({ canDecide: false, canReject: true, owner: { userName: 'luis', displayName: 'Luis' } });
      expect(text()).toContain('luis');
      expect(byId('approve')).toBeNull();
      expect(byId('reject')).not.toBeNull();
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
        requester: { kind: 'token', label: '<b>x</b>' },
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
      for (const part of ['pepe', 'no existe', '2 KB', 'ab12', 'hola', 'eva', 'no se sabe si llegó a completarse']) expect(text()).toContain(part);
      expect(harness.routeNativeElement!.querySelector('[data-highlight]')!.textContent).toContain('Compartir');
    });

    it.each([
      ['token', 'Token de IA'],
      ['clientGrant', 'Cliente OAuth'],
      ['otraCosa', 'Credencial de IA'],
    ])('names the requester kind %s in words', async (kind, label) => {
      await open('/approvals/a1');
      await show({ requester: { kind, label: 'agente' } });
      expect(text()).toContain(`Lo pide agente (${label})`);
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

  describe('AI text of any shape (issue 0292)', () => {
    it.each([
      [{ motivo: 'Libera espacio' }, 'Libera espacio'],
      ['Libera\u202E espacio', 'Libera espacio'],
      [['Libera espacio'], 'Libera espacio'],
      [[{ label: 'Motivo', text: 'Libera espacio' }], 'Libera espacio'],
    ])('shows %j raw and sanitised in the same box', async (aiText, expected) => {
      await open('/approvals/a1');
      await show({ aiText });
      expect(byId('ai-text')?.textContent).toContain(expected);
      expect(byId('ai-text')?.textContent).toContain('Texto proporcionado por la IA');
    });

    it.each([undefined, null, []])('has no box for %j', async (aiText) => {
      await open('/approvals/a1');
      await show({ aiText });
      expect(byId('ai-text')).toBeNull();
    });
  });


  describe('a view that changes underneath (issue 0292)', () => {
    const CHANGED = 'Ha cambiado desde que la abriste; revísala otra vez';
    const comeBack = async () => {
      document.dispatchEvent(new Event('visibilitychange'));
      await tick();
    };

    it('warns, aloud, when the reread brings another view', async () => {
      await open('/approvals/a1');
      await show();
      await comeBack();
      await show({ viewHash: 'view-2' });
      expect(harness.routeNativeElement!.querySelector('[role="status"]')!.textContent).toContain(CHANGED);
    });

    it('closes the open dialog, and approving starts over', async () => {
      await open('/approvals/a1');
      await show();
      await click('approve');
      await comeBack();
      await show({ viewHash: 'view-2' });
      expect(byId('confirm-approve')).toBeNull();
      expect(text()).toContain(CHANGED);
      await click('approve');
      expect(byId<HTMLButtonElement>('confirm-approve')!.disabled).toBe(true);
    });

    it('does not bother when nothing changed: the dialog stays', async () => {
      const same = { requiresReauthentication: true, expiresAt: new Date(Date.now() + 3_600_000).toISOString() };
      await open('/approvals/a1');
      await show(same);
      await click('approve');
      await comeBack();
      await show(same);
      expect(byId('confirm-approve')).not.toBeNull();
      expect(text()).not.toContain(CHANGED);
    });

    it('warns after a failed read and a retry', async () => {
      await open('/approvals/a1');
      await show();
      await comeBack();
      await flush(getDetail(), {}, { status: 500, statusText: 'x' });
      [...harness.routeNativeElement!.querySelectorAll('button')].find((b) => b.textContent!.includes('Reintentar'))!.click();
      await tick();
      await show({ viewHash: 'view-2' });
      expect(text()).toContain(CHANGED);
    });
  });


  describe('the secret that is shown once (issue 0294)', () => {
    const GONE = 'ya no se puede ver';
    const unloadStopped = () => {
      const unload = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(unload);
      return unload.defaultPrevented;
    };
    const send = async (operation: string) => {
      await open('/approvals/a1');
      await show({ operation });
      return approve();
    };
    const done = { status: 'succeeded', canDecide: false, canReject: false };
    const link = (path: string) => harness.routeNativeElement!.querySelector(`a[href="${path}"]`);

    it('warns before leaving while the approval that may return it is in flight', async () => {
      const post = await send('identity.issue_token');
      expect(unloadStopped()).toBe(true);
      const leaving = TestBed.inject(Router).navigateByUrl('/approvals');
      await vi.waitFor(() => expect(byId('stay')).not.toBeNull());
      byId('stay')!.click();
      expect(await leaving).toBe(false);
      await flush(post, { status: 'succeeded', shownOnce: { secret: 'dct_secreto' } });
      await show({ operation: 'identity.issue_token', ...done });
      expect(byId<HTMLInputElement>('shown-once-secret')!.value).toBe('dct_secreto');
    });

    it('does not warn for an operation that returns none', async () => {
      await send('storage.trash_node');
      expect(unloadStopped()).toBe(false);
    });

    it.each([
      ['identity.issue_token', { tokenId: 't1' }, '/tokens', 'revoca ese Token y pide otro'],
      ['identity.manage_user', { operation: 'create', userId: 'u9' }, '/admin/users/u9', 'genera otro enlace'],
    ])('says what to do when the answer of %s was lost', async (operation, result, path, advice) => {
      const post = await send(operation);
      post.error(new ProgressEvent('error'), { status: 0 });
      await tick();
      await show({ operation, result, ...done });
      expect(text()).toContain(GONE);
      expect(text()).toContain(advice);
      expect(link(path)).not.toBeNull();
    });

    it.each([
      ['identity.manage_user', { operation: 'deactivate', userId: 'u9' }],
      ['storage.trash_node', {}],
    ])('says nothing of a secret after %s', async (operation, result) => {
      await open('/approvals/a1');
      await show({ operation, result, ...done });
      expect(text()).not.toContain(GONE);
    });

    it('explains «En curso» and reads again with a growing wait, until it ends', async () => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      await open('/approvals/a1');
      const running = { operation: 'identity.issue_token', ...done, status: 'executing' };
      await show(running);
      expect(text()).toContain('Esta pantalla se actualiza sola');
      expect(text()).toContain('no se podrá ver');
      await vi.advanceTimersByTimeAsync(2000);
      await show(running);
      await vi.advanceTimersByTimeAsync(2000);
      backend.expectNone(`${LIST}/a1`);
      await vi.advanceTimersByTimeAsync(2000);
      await show({ operation: 'identity.issue_token', ...done });
      await vi.advanceTimersByTimeAsync(120_000);
      backend.expectNone(`${LIST}/a1`);
    });

    it.each([
      ['the tab is hidden', () => vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden')],
      ['the screen is left', () => TestBed.inject(Router).navigateByUrl('/approvals')],
    ])('stops reading when %s', async (_, leave) => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      await open('/approvals/a1');
      await show({ ...done, status: 'executing' });
      await leave();
      document.dispatchEvent(new Event('visibilitychange'));
      await vi.advanceTimersByTimeAsync(120_000);
      backend.expectNone(`${LIST}/a1`);
      vi.restoreAllMocks();
    });
  });


  describe('what is approved is never cut (mid-epic review)', () => {
    const long = (mark: string) => `${mark} ${'x'.repeat(30_000)} fin-${mark}`;
    const view = {
      targets: [{ role: 'target', kind: 'folder', name: long('nombre'), path: long('ruta') }],
      details: [{ label: 'Motivo', value: long('detalle') }],
      warnings: [long('aviso')],
      content: { preview: long('fragmento'), previewTruncated: false },
      extra: long('resto'),
    };
    const shown = async () => {
      await open('/approvals/a1');
      await show({ view, summary: long('resumen'), aiText: [{ label: 'nota', value: long('ia') }] });
    };

    it('shows every text whole', async () => {
      await shown();
      for (const mark of ['nombre', 'ruta', 'detalle', 'aviso', 'fragmento', 'resto', 'resumen', 'ia']) {
        expect(text(), mark).toContain(`fin-${mark}`);
      }
    });

    it('puts long texts in scrollable blocks that the keyboard reaches, each with a name', async () => {
      await shown();
      const blocks = [...document.querySelectorAll<HTMLElement>('[data-testid="long-text"]')];
      expect(blocks.length).toBeGreaterThanOrEqual(7);
      for (const block of blocks) {
        expect(block.getAttribute('tabindex')).toBe('0');
        expect(block.getAttribute('role')).toBe('group');
        expect((block.getAttribute('aria-label') ?? '').trim()).not.toBe('');
        expect(block.className).toContain('overflow-y-auto');
      }
    });

    it('leaves short texts out of the tab order', async () => {
      await open('/approvals/a1');
      await show({ view: { details: [{ label: 'Motivo', value: 'corto' }] } });
      expect(text()).toContain('corto');
      expect(document.querySelector('[data-testid="long-text"]')).toBeNull();
    });
  });

  it('quotes foreign names so that they cannot close the quotes (mid-epic review)', async () => {
    await open('/approvals/a1');
    await show({
      status: 'rejected',
      rejectedBySuperadmin: true,
      decidedBy: { userName: 'x', displayName: 'Eva» y «Ana', isSuperadmin: true },
      decidedAt: '2026-11-01T10:00:00Z',
      view: { targets: [{ name: 'a» «b' }], principal: { type: 'user', name: 'c» «d', exists: true } },
    });
    expect(text()).toContain('«a› ‹b»');
    expect(text()).toContain('«c› ‹d»');
    expect(text()).toContain('«Eva› y ‹Ana»');
  });


  describe('focus and description of a decision (mid-epic review)', () => {
    const focused = () => document.activeElement?.getAttribute('data-testid');

    it.each(['approve', 'reject'])('gives the focus back to «%s» when the question is cancelled', async (button) => {
      await open('/approvals/a1');
      await show();
      byId(button)!.focus();
      await click(button);
      await click('cancel-decision');
      expect(focused()).toBe(button);
    });

    it('moves the focus to the result once decided', async () => {
      await open('/approvals/a1');
      await show();
      await flush(await approve(), { status: 'executed' });
      await show({ status: 'executed', canDecide: false, canReject: false });
      expect(focused()).toBe('result');
    });

    it('moves the focus to the panel of the secret', async () => {
      await open('/approvals/a1');
      await show({ operation: 'identity.issue_token' });
      await flush(await approve(), { status: 'executed', shownOnce: { secret: 's3cr3t' } });
      await show({ operation: 'identity.issue_token', status: 'executed', canDecide: false, canReject: false });
      expect(focused()).toBe('shown-once');
    });

    it('moves the focus to the notice when the decision was not taken', async () => {
      await open('/approvals/a1');
      await show();
      await flush(await approve(), ...problem(409, 'approval_version_mismatch'));
      await show();
      expect(focused()).toBe('notice');
    });

    it('describes the question with what is approved', async () => {
      await open('/approvals/a1');
      await show();
      await click('approve');
      const dialog = document.querySelector('[role="alertdialog"]')!;
      const described = document.getElementById(dialog.getAttribute('aria-describedby') ?? '-');
      expect(described?.textContent).toContain('Enviar a la papelera la carpeta «Fotos»');
    });
  });


describe('failed executions (issue 0292)', () => {
  it('sends to check the Tokens when issuing one failed without knowing what was done', async () => {
    await open('/approvals/a1', 'user');
    flush(getDetail(), detail({ operation: 'identity.issue_token', status: 'failed', failureCode: 'timeout' }));
    await tick();

    expect(text()).toContain('No se sabe si llegó a hacerse algo');
    expect(byId('check-tokens')?.getAttribute('href')).toBe('/tokens');
  });

  it('says that the request is still pending after a 503, not that the connection was lost', async () => {
    await open('/approvals/a1', 'user');
    flush(getDetail(), detail());
    await tick();

    await click('approve');
    flush(await approve(), {}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    flush(getDetail(), detail());
    await tick();

    expect(text()).toContain('La solicitud sigue pendiente. Inténtalo de nuevo en un momento.');
    expect(text()).not.toContain('El servidor no ha confirmado la operación.');
  });
});


  describe('unexpected reauthentication_required (issue 0306)', () => {
    it('rereads the request and explains, without asking again', async () => {
      await open('/approvals/a1');
      await show();
      await flush(await approve(), ...problem(403, 'reauthentication_required'));
      expect(byId('confirm-approve')).toBeNull();
      await flush(getDetail(), detail({ requiresReauthentication: true }));
      expect(byId('notice')!.textContent).toContain('pide tu contraseña');
    });
  });


  describe('what came of it (issue 0292)', () => {
    it('links to the interrupted request that was the same and shows the final name', async () => {
      await open('/approvals/a1');
      await show({ similarInterrupted: { id: 'a0', at: '2026-11-01T09:00:00Z' }, status: 'succeeded', result: { nodeId: 'n-1', finalName: 'informe (2).txt\u202e' } });
      expect(byId<HTMLAnchorElement>('similar-link')!.getAttribute('href')).toBe('/approvals/a0');
      expect(byId('final-name')!.textContent!.trim()).toBe('Nombre final: informe (2).txt');
    });
  });


  describe('password (issue 0306)', () => {
    const REAUTH = '/api/auth/reauthenticate';
    const sensitive = { operation: 'identity.issue_token', requiresReauthentication: true };
    const field = () => byId<HTMLInputElement>('password');
    const type = async (value: string) => {
      field()!.value = value;
      field()!.dispatchEvent(new Event('input'));
      await tick();
    };
    const submit = async (password = 'clave-secreta') => {
      await type(password);
      await click('confirm-approve');
      return backend.expectOne({ method: 'POST', url: REAUTH });
    };
    const ask = async (extra: object = {}) => {
      await open('/approvals/a1');
      await show({ ...sensitive, ...extra });
      await click('approve');
      await click('understood');
    };
    const proof = { reauthProof: 'dc_rp_prueba', expiresAt: '2026-11-01T10:05:00Z' };
    const post = () => backend.expectOne({ method: 'POST', url: `${LIST}/a1/approve` });
    const leaked = () =>
      JSON.stringify([{ ...localStorage }, { ...sessionStorage }, location.href, TestBed.inject(Router).url]) + document.body.innerHTML;

    it('asks for it, gets a proof for this request and approves with it', async () => {
      const logs = (['log', 'info', 'warn', 'error', 'debug'] as const).map((level) => vi.spyOn(console, level));
      await ask();
      expect(field()!.type).toBe('password');
      expect(field()!.autocomplete).toBe('current-password');
      expect(text() + document.body.textContent).toContain('volver a escribir tu contraseña');
      expect(byId<HTMLButtonElement>('confirm-approve')!.disabled).toBe(true);
      everyControlIsNamed();
      const reauth = await submit();
      expect(reauth.request.body).toEqual({ password: 'clave-secreta', purpose: 'approval', targetId: 'a1' });
      expect(field()!.value).toBe('');
      await flush(reauth, proof);
      const approval = post();
      expect(approval.request.body).toEqual({ paramsHash: 'params-1', viewHash: 'view-1', reauthProof: 'dc_rp_prueba' });
      await flush(approval, { status: 'succeeded' });
      await show({ ...sensitive, status: 'succeeded', canDecide: false, canReject: false });
      expect(field()).toBeNull();
      expect(leaked()).not.toContain('clave-secreta');
      expect(leaked()).not.toContain('dc_rp_prueba');
      for (const log of logs) expect(log).not.toHaveBeenCalled();
    });

    it('does not ask for it where it is not needed', async () => {
      await open('/approvals/a1');
      await show();
      await click('approve');
      expect(field()).toBeNull();
    });

    it('says «Contraseña incorrecta», empties the field and approves nothing', async () => {
      await ask();
      await flush(await submit('mala'), ...problem(400, 'invalid_current_password'));
      expect(byId('password-error')!.textContent).toContain('Contraseña incorrecta');
      expect(field()!.value).toBe('');
      backend.expectNone(`${LIST}/a1/approve`);
    });

    it('closes the dialog when the account is locked, with the wait of the server', async () => {
      await ask();
      (await submit()).flush({ code: 'account_locked', retryAfterSeconds: 601 }, { status: 403, statusText: 'x' });
      await tick();
      expect(field()).toBeNull();
      expect(text()).toContain('Tu cuenta está bloqueada temporalmente; vuelve a intentarlo en 11 minutos');
      backend.expectNone(`${LIST}/a1/approve`);
    });

    it('on reauthentication_invalid asks again with an empty field, and does not reuse the proof', async () => {
      await ask();
      await flush(await submit(), proof);
      await flush(post(), ...problem(403, 'reauthentication_invalid'));
      expect(byId('password-error')!.textContent).toContain('Vuelve a escribir tu contraseña para aprobar');
      expect(field()!.value).toBe('');
      expect(byId<HTMLInputElement>('understood')!.checked).toBe(false);
      backend.expectNone(`${LIST}/a1/approve`);
      backend.expectNone(REAUTH);
    });

    it.each([
      ['approval_not_pending', 409],
      ['approval_stale', 409],
      ['approval_version_mismatch', 412],
    ])('on %s drops the proof, reloads and asks for the password again', async (code, status) => {
      await ask();
      await flush(await submit(), proof);
      await flush(post(), ...problem(status, code));
      await show(sensitive);
      backend.expectNone(`${LIST}/a1/approve`);
      await click('approve');
      expect(field()!.value).toBe('');
    });

    it('does not send the proof again after a lost connection', async () => {
      await ask();
      await flush(await submit(), proof);
      post().error(new ProgressEvent('error'));
      await tick();
      await show(sensitive);
      backend.expectNone(`${LIST}/a1/approve`);
      expect(text()).toContain('El servidor no ha confirmado la operación.');
    });

    it('empties and closes on cancel, and drops the answer still coming', async () => {
      await ask();
      const reauth = await submit();
      await click('cancel-decision');
      expect(field()).toBeNull();
      if (!reauth.cancelled) await flush(reauth, proof);
      backend.expectNone(`${LIST}/a1/approve`);
    });

    it.each([
      ['the account changes', () => user.set(me('luis'))],
      ['the Session is lost', () => user.set(null)],
    ])('closes and approves nothing when %s', async (_, change) => {
      await ask();
      const reauth = await submit();
      const input = field()!;
      input.value = 'resto';
      change();
      await tick();
      expect(field()).toBeNull();
      expect(input.value).toBe('');
      if (!reauth.cancelled) await flush(reauth, proof);
      backend.expectNone(`${LIST}/a1/approve`);
    });

    it('closes when the screen changes to another request', async () => {
      await ask();
      const reauth = await submit();
      await TestBed.inject(Router).navigateByUrl('/approvals/a2');
      await tick();
      expect(field()).toBeNull();
      if (!reauth.cancelled) await flush(reauth, proof);
      backend.expectNone(`${LIST}/a1/approve`);
      backend.expectOne(`${LIST}/a2`);
    });
  });

  describe('superadmin rejections (issue 0306)', () => {
    const by = { userName: 'root', displayName: 'Raíz', isSuperadmin: true };
    const rejected = { status: 'rejected', canDecide: false, rejectedBySuperadmin: true, decidedBy: by, decidedAt: '2026-11-02T10:00:00Z' };
    const ACK = `${LIST}/a1/acknowledge`;

    it('lets the superadmin reject another’s, warning, without password', async () => {
      await open('/approvals/a1', 'superadmin');
      await show({ canDecide: false, requiresReauthentication: true, owner: { userName: 'luis', displayName: 'Luis' } });
      await click('reject');
      expect(document.body.textContent).toContain('no ejecuta nada');
      expect(document.body.textContent).toContain('el superadmin rechazó su solicitud');
      expect(byId('password')).toBeNull();
      await click('confirm-reject');
      await flush(backend.expectOne(`${LIST}/a1/reject`), null, { status: 204, statusText: 'No Content' });
      await show({ ...rejected, canReject: false, owner: { userName: 'luis', displayName: 'Luis' } });
      expect(text()).toContain('Rechazada');
      expect(byId('approve')).toBeNull();
      backend.expectNone(ACK);
    });

    it('tells the owner who rejected it and acknowledges once per visit', async () => {
      await open('/approvals/a1');
      await show({ ...rejected, canReject: false });
      expect(text()).toContain('Rechazada por el superadmin «Raíz» el ');
      await flush(backend.expectOne({ method: 'POST', url: ACK }), null, { status: 204, statusText: 'No Content' });
      expect(refresh).toHaveBeenCalled();
      document.dispatchEvent(new Event('visibilitychange'));
      await tick();
      for (const read of backend.match(`${LIST}/a1`)) await flush(read, detail({ ...rejected, canReject: false }));
      backend.expectNone(ACK);
    });

    it('stays quiet when acknowledge fails and tries on the next visit', async () => {
      await open('/approvals/a1');
      await show({ ...rejected, canReject: false });
      await flush(backend.expectOne(ACK), ...problem(500, 'internal_error'));
      expect(text()).not.toContain('Algo ha fallado');
      await TestBed.inject(Router).navigateByUrl('/approvals');
      await tick();
      backend.expectOne((r) => r.url === LIST);
      await TestBed.inject(Router).navigateByUrl('/approvals/a1');
      await tick();
      await show({ ...rejected, canReject: false });
      backend.expectOne(ACK);
    });

    it('announces them on the list and marks them', async () => {
      await open('/approvals');
      rejections.set(2);
      await flush(backend.expectOne((r) => r.url === LIST), { items: [{ ...detail(), ...rejected }], nextCursor: null });
      expect(byId('superadmin-rejections')!.textContent).toContain('El superadmin rechazó 2 solicitudes de tus IA');
      expect(byId('approval-row')!.textContent).toContain('Rechazada por el superadmin');
      rejections.set(0);
      await tick();
      expect(byId('superadmin-rejections')).toBeNull();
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
