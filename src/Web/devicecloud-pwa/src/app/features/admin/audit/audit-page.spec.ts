import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { AuditEntry } from '../../../shared/api/audit-api';
import { Me } from '../../../shared/api/identity-api';
import { settle, submit, type } from '../../form-testing';
import { AuditPage } from './audit-page';

const superadmin: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
const admin: Me = { id: 'a1', userName: 'marta', displayName: 'Marta', role: 'admin', principalType: 'user' };
const users = [
  { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', status: 'active' },
  { id: 'a1', userName: 'marta', displayName: 'Marta', role: 'admin', status: 'active' },
  { id: 'u1', userName: 'pablo', displayName: 'Pablo', role: 'user', status: 'active' },
];
const spaces = [{ id: 'sp1', name: 'Familia' }];

const entry = (id: string, over: Partial<AuditEntry> = {}): AuditEntry => ({
  id,
  at: '2026-03-05T09:07:00Z',
  lastAt: null,
  repeatCount: 1,
  principal: { type: 'User', id: 'u1', userId: 'u1' },
  action: 'storage.node.moved',
  outcome: 'Succeeded',
  nodeId: null,
  spaceId: null,
  targetId: null,
  sourceAddress: null,
  details: {},
  ...over,
});

describe('AuditPage (/admin/audit)', () => {
  let backend: HttpTestingController;
  let user: ReturnType<typeof signal<Me | null>>;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    user = signal<Me | null>(superadmin);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/audit', component: AuditPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => harness.routeNativeElement as HTMLElement;
  const shown = () => root().textContent!.replace(/\s+/g, ' ');
  const rows = () => [...root().querySelectorAll<HTMLElement>('[data-testid="audit-row"]')];
  const rowText = (i: number) => rows()[i]!.textContent!.replace(/\s+/g, ' ');
  const status = () => root().querySelector('[data-testid="audit-status"]')!.textContent!.trim();
  const control = (id: string) => root().querySelector<HTMLInputElement | HTMLSelectElement>(`#audit-${id}`);
  const queries = () => backend.match((r) => r.url === '/api/admin/audit');
  const query = () => backend.expectOne((r) => r.url === '/api/admin/audit');
  const params = (request: TestRequest) =>
    Object.fromEntries(request.request.params.keys().map((key) => [key, request.request.params.get(key)]));
  const url = () => TestBed.inject(Router).url;

  async function open(address = '/admin/audit'): Promise<void> {
    harness = await RouterTestingHarness.create(address);
    await settle(harness.fixture);
    backend.match('/api/admin/users').forEach((r) => r.flush(users));
    backend.match('/api/spaces').forEach((r) => r.flush(spaces));
    await settle(harness.fixture);
  }

  async function answer(request: TestRequest, items: AuditEntry[], nextCursor: string | null = null): Promise<void> {
    request.flush({ items, nextCursor });
    await settle(harness.fixture);
    await settle(harness.fixture);
  }

  it('lists date, principal, action, outcome and repeats', async () => {
    await open();
    const first = query();
    expect(params(first)).toEqual({});
    await answer(first, [
      entry('e1', { action: 'identity.login.failed', outcome: 'Failed', repeatCount: 3 }),
      entry('e2', { principal: { type: 'Robot', id: 'r-9', userId: null }, action: 'future.action', outcome: 'Odd' }),
    ]);

    expect(rowText(0)).toContain('Pablo (pablo)');
    expect(rowText(0)).toContain('identity.login.failed');
    expect(rowText(0)).toContain('Fallido');
    expect(rowText(0)).toContain('×3');
    expect(rowText(0)).toContain('2026');
    expect(rowText(1)).toContain('Robot r-9');
    expect(rowText(1)).toContain('future.action');
    expect(rowText(1)).toContain('Odd');
    expect(status()).toBe('2 entradas');
  });

  it('says which account an anonymous entry is about, like a login', async () => {
    await open();
    const anonymous = { type: 'Anonymous', id: null, userId: null };
    await answer(query(), [
      entry('e1', { principal: anonymous, action: 'identity.login.succeeded', targetId: 'u1' }),
      entry('e2', { principal: anonymous, action: 'identity.login.failed', targetId: null }),
    ]);

    expect(rowText(0)).toContain('Anónimo · sobre Pablo (pablo)');
    expect(rowText(1)).not.toContain('sobre');
  });

  it('sends the filters of the URL with the names of the server and shows them in the form', async () => {
    await open(
      '/admin/audit?from=2026-03-01&to=2026-03-02&action=storage.*&principalType=Device&principalId=d1&nodeId=n1' +
        '&spaceId=sp1&targetId=t1&targetCreatedBy=a1&outcome=Denied&cursor=zz',
    );
    const request = query();
    expect(params(request)).toEqual({
      from: new Date(2026, 2, 1).toISOString(),
      to: new Date(new Date(2026, 2, 3).getTime() - 1).toISOString().replace('.999Z', '.999999Z'),
      action: 'storage.*',
      principalType: 'Device',
      principalId: 'd1',
      nodeId: 'n1',
      spaceId: 'sp1',
      targetId: 't1',
      targetCreatedBy: 'a1',
      outcome: 'Denied',
    });
    await answer(request, []);

    expect(control('from')?.value).toBe('2026-03-01');
    expect(control('action')?.value).toBe('storage.*');
    expect(control('space')?.value).toBe('sp1');
    expect(control('created-by')?.value).toBe('a1');
    expect(control('outcome')?.value).toBe('Denied');
    expect(status()).toBe('No hay entradas que coincidan con los filtros.');
  });

  it('writes only the filters to the URL on submit and queries with them', async () => {
    await open();
    await answer(query(), [entry('e1')]);

    type(harness.fixture, '#audit-action', ' storage.* ');
    submit(harness.fixture);
    await settle(harness.fixture);

    expect(url()).toBe('/admin/audit?action=storage.*');
    const request = query();
    expect(params(request)).toEqual({ action: 'storage.*' });
    await answer(request, []);
  });

  it('discards the answer of the previous filter and never mixes its cursor', async () => {
    await open('/admin/audit?action=a.one');
    const first = query();
    await harness.navigateByUrl('/admin/audit?action=a.two');
    await settle(harness.fixture);

    expect(first.cancelled).toBe(true);
    const second = query();
    expect(params(second)).toEqual({ action: 'a.two' });
    await answer(second, [entry('e2', { action: 'a.two' })], 'c2');
    const page = query();
    expect(params(page)).toEqual({ action: 'a.two', cursor: 'c2' });

    await harness.navigateByUrl('/admin/audit?action=a.three');
    await settle(harness.fixture);
    expect(page.cancelled).toBe(true);
    const third = query();
    expect(params(third)).toEqual({ action: 'a.three' });
    await answer(third, []);
    expect(rows()).toEqual([]);
  });

  it('loads the next pages by cursor without repeating entries, also past an empty page', async () => {
    await open();
    await answer(query(), [entry('e1'), entry('e2')], 'c1');
    const next = query();
    expect(params(next)).toEqual({ cursor: 'c1' });
    expect(status()).toBe('Al menos 2 entradas');
    await answer(next, [], 'c2');
    const last = query();
    expect(params(last)).toEqual({ cursor: 'c2' });
    await answer(last, [entry('e2'), entry('e3')]);

    expect(status()).toBe('3 entradas');
    expect(queries()).toEqual([]);
  });

  it('starts again when the server rejects the cursor', async () => {
    await open();
    await answer(query(), [entry('e1')], 'old');
    query().flush({ code: 'invalid_cursor' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);

    const again = query();
    expect(params(again)).toEqual({});
    await answer(again, [entry('e1')]);
    expect(status()).toBe('1 entrada');
  });

  it('explains invalid_audit_query next to the filters', async () => {
    await open('/admin/audit?from=2020-01-01&to=2025-01-01');
    query().flush({ code: 'invalid_audit_query' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);

    const alert = root().querySelector('form [role="alert"]');
    expect(alert?.textContent).toContain('366 días');
    expect(shown()).not.toContain('Reintentar');
    expect(shown()).not.toContain('Cargando');
  });

  it('offers to retry other failures and does not lose the focus', async () => {
    await open();
    query().flush(null, { status: 500, statusText: 'Error' });
    await settle(harness.fixture);
    document.body.appendChild(harness.fixture.nativeElement);
    const retry = [...root().querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Reintentar')!;
    expect(retry, 'retry button').toBeDefined();

    retry.focus();
    retry.click();
    await settle(harness.fixture);
    await answer(query(), [entry('e1')]);

    expect(rows().length).toBe(1);
    expect(document.activeElement).not.toBe(document.body);
    expect((document.activeElement as HTMLElement).dataset['testid']).toBe('audit-status');
    harness.fixture.nativeElement.remove();
  });

  it('gives the superadmin the filter of the admin who created the account', async () => {
    await open();
    await answer(query(), []);
    const options = [...control('created-by')!.querySelectorAll('option')].map((o) => o.textContent!.trim());
    expect(options).toEqual(['Cualquiera', 'Marta (marta)', 'Root (root)']);
  });

  it('gives an admin neither that filter nor any hint about other entries', async () => {
    user.set(admin);
    await open('/admin/audit?targetCreatedBy=a1');
    const request = query();
    expect(params(request)).toEqual({});
    await answer(request, [entry('e1')]);

    expect(control('created-by')).toBeNull();
    expect(shown()).not.toMatch(/alcance|superadmin|oculta/i);
  });

  it('shows the details of an entry as literal text in a dialog', async () => {
    await open();
    const html = '<img src=x onerror=alert(1)>';
    await answer(query(), [entry('e1', { details: { name: html }, spaceId: 'sp1', nodeId: 'n-gone' })]);

    rows()[0]!.click();
    await settle(harness.fixture);

    const dialog = document.querySelector('[role="dialog"]')!;
    expect(dialog, 'dialog').not.toBeNull();
    expect(dialog.textContent).toContain(html);
    expect(dialog.querySelector('img')).toBeNull();
    expect(dialog.textContent).toContain('Familia (sp1)');
    expect(dialog.textContent).toContain('n-gone');
    dialog.querySelector<HTMLButtonElement>('button')!.click();
    await settle(harness.fixture);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });
});
