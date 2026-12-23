import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { LiveAnnouncer } from '@angular/cdk/a11y';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { TrashEntry } from '../../shared/api/trash-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle } from '../form-testing';
import { Authors } from './authors';
import { detail } from './testing';
import { TrashPage } from './trash-page';

const entry = (id: string, name: string, over: Partial<TrashEntry> = {}): TrashEntry => ({
  nodeId: id,
  name,
  kind: 'file',
  originalPath: `/…/Viajes/${name}`,
  trashedAt: '2026-03-05T09:07:00Z',
  trashedBy: { type: 'user', id: 'u1', userId: 'u1' },
  expiresAt: '2026-04-04T09:07:00Z',
  sizeBytes: 1536,
  ...over,
});

describe('trash page (issue 0161)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<unknown>;
  let harness: RouterTestingHarness;
  const confirm = vi.fn();
  const openDialog = vi.fn();
  const announce = vi.fn(() => Promise.resolve());
  const listUrl = '/api/spaces/s1/trash';

  beforeEach(() => {
    [confirm, openDialog, announce].forEach((mock) => mock.mockClear());
    confirm.mockResolvedValue(true);
    openDialog.mockReset();
  });

  const root = detail('r1', [{ id: 'r1', name: 'Personal' }], { parentId: null });
  const sub = detail('r1', [{ id: 'r0', name: 'Personal' }, { id: 'r1', name: 'Fotos' }], { parentId: 'r0' });
  // Shared folder whose parent cannot be read: `parentId` is null, but it is not the root.
  const shared = detail('r1', [{ hidden: true }, { id: 'r1', name: 'Viajes' }]);
  const listRequests = () => backend.match((r) => r.url === listUrl);

  async function serve(items: TrashEntry[], nextCursor: string | null = null): Promise<void> {
    listRequests().forEach((r) => r.flush({ items, nextCursor }));
    await settle(fixture);
  }

  async function spaces(name = 'Casa'): Promise<void> {
    backend.match('/api/spaces').forEach((r) => r.flush([{ id: 's0', name: 'Otro' }, { id: 's1', name }]));
    await settle(fixture);
  }

  async function open(items: TrashEntry[], options: { admin?: boolean; node?: typeof root; cursor?: string | null } = {}): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'files/:nodeId/trash', component: TrashPage },
          { path: 'other', children: [] },
        ]),
        { provide: AuthService, useValue: { user: () => ({ id: 'u1' }) } },
        { provide: Authors, useValue: { names: async () => ({ users: new Map([['u1', 'Ana']]), devices: new Map(), tokens: new Map() }) } },
        { provide: AppDialogs, useValue: { confirm, open: openDialog } },
        { provide: LiveAnnouncer, useValue: { announce } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/files/r1/trash');
    fixture = harness.fixture;
    document.body.appendChild(fixture.nativeElement);
    await settle(fixture);
    backend.match('/api/nodes/r1').forEach((r) => r.flush(options.node ?? root));
    backend.match('/api/nodes/r1/permissions/mine').forEach((r) => r.flush({ actions: options.admin === false ? ['read', 'delete'] : ['read', 'admin'] }));
    await settle(fixture);
    await serve(items, options.cursor ?? null);
  }

  afterEach(() => (fixture.nativeElement as HTMLElement).remove());

  const host = () => fixture.nativeElement as HTMLElement;
  const rows = () => [...host().querySelectorAll<HTMLElement>('[data-testid="trash-row"]')];
  const textOf = (element: Element) => element.textContent!.replace(/\s+/g, ' ');
  const emptyButton = () => host().querySelector<HTMLButtonElement>('[data-testid="trash-empty"]');
  const alert = () => textOf(host().querySelector('[data-testid="trash-error"]') ?? document.createElement('p')).trim();

  async function menu(row: number, actions: string[]): Promise<HTMLButtonElement[]> {
    const trigger = rows()[row]?.querySelector<HTMLButtonElement>('[data-testid="trash-actions"]');
    expect(trigger, `menu of row ${row}`).toBeTruthy();
    trigger!.click();
    await settle(fixture);
    backend.match((r) => r.url.endsWith('/permissions/mine')).forEach((r) => r.flush({ actions }));
    await settle(fixture);
    return [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')];
  }

  async function choose(row: number, label: string, actions = ['read', 'restore', 'delete']): Promise<void> {
    const item = (await menu(row, actions)).find((b) => textOf(b).trim() === label);
    expect(item, label).toBeDefined();
    item!.click();
    await settle(fixture);
  }

  it('lists each root with its original path, when, who, size and expiry', async () => {
    await open([entry('a', 'a.txt')]);
    expect(rows()).toHaveLength(1);
    const row = textOf(rows()[0]);
    expect(row).toContain('a.txt');
    expect(row).toContain('/…/Viajes/a.txt');
    expect(row).toContain('Ana');
    expect(row).toContain('1,5 KB');
    expect(row).toMatch(/Caduca.*2026/);
  });

  it('says so when it is empty', async () => {
    await open([]);
    expect(textOf(host())).toContain('La papelera está vacía');
    expect(emptyButton()).toBeNull();
  });

  it('does not take an empty page with a cursor for the end', async () => {
    await open([], { cursor: 'c2' });
    expect(textOf(host())).not.toContain('La papelera está vacía');
    const next = listRequests();
    expect(next.map((r) => r.request.params.get('cursor'))).toEqual(['c2']);
    next[0].flush({ items: [entry('a', 'a.txt')], nextCursor: null });
    await settle(fixture);
    expect(rows()).toHaveLength(1);
  });

  it('starts again once when the cursor is no longer valid', async () => {
    await open([], { cursor: 'c2' });
    const [next] = listRequests();
    expect(next).toBeDefined();
    next.flush({ code: 'invalid_cursor' }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
    const again = listRequests();
    expect(again.map((r) => r.request.params.get('cursor'))).toEqual([null]);
  });

  it.each([
    [['read', 'restore'], ['Restaurar']],
    [['read', 'delete'], ['Eliminar definitivamente']],
    [['read'], []],
  ])('with %j on the entry offers %j', async (actions, expected) => {
    await open([entry('a', 'a.txt')]);
    const offered = (await menu(0, actions)).filter((b) => b.getAttribute('aria-disabled') !== 'true').map((b) => textOf(b).trim());
    expect(offered).toEqual(expected);
  });

  it('offers to empty only with admin on the root folder of the Space', async () => {
    await open([entry('a', 'a.txt')]);
    expect(emptyButton()).not.toBeNull();
  });

  it.each([
    ['without admin', { admin: false }],
    ['under a folder that is not the root', { node: sub }],
    ['under a folder whose parent is hidden', { node: shared }],
  ])('does not offer to empty %s', async (_case, options) => {
    await open([entry('a', 'a.txt')], options);
    expect(rows()).toHaveLength(1);
    expect(emptyButton()).toBeNull();
  });

  it('confirms with all the roots the API gives, not the loaded ones', async () => {
    await open([entry('a', 'a.txt')], { cursor: 'c2' });
    backend.match((r) => r.url === listUrl);
    expect(emptyButton()).not.toBeNull();
    emptyButton()!.click();
    await settle(fixture);
    await serve([entry('a', 'a.txt'), entry('b', 'b.txt')], 'c2');
    await serve([entry('c', 'c.txt'), entry('d', 'd.txt'), entry('e', 'e.txt')]);
    await spaces();

    expect(confirm).toHaveBeenCalledOnce();
    expect(confirm.mock.calls[0][0].message).toContain('5 elementos');
    const request = backend.expectOne(`${listUrl}/empty`);
    expect(request.request.body).toEqual({ confirm: true });
    request.flush({ purgedRoots: 5 });
    await settle(fixture);
    await serve([]);
    expect(rows()).toHaveLength(0);
    expect(announce).toHaveBeenCalledWith(expect.stringContaining('5'));
  });

  it('names the Space it is about to empty', async () => {
    await open([entry('a', 'a.txt')]);
    confirm.mockResolvedValue(false);
    emptyButton()!.click();
    await settle(fixture);
    await serve([entry('a', 'a.txt')]);
    await spaces('Familia');
    expect(confirm.mock.calls[0]?.[0].message).toContain('del Espacio «Familia»');
  });

  it.each([
    ['another folder', '/files/r2/trash'],
    ['another page', '/other'],
  ])('asks nothing when the user is on %s by the time the count ends', async (_case, url) => {
    await open([entry('a', 'a.txt')]);
    emptyButton()!.click();
    await settle(fixture);
    const count = listRequests();
    await harness.navigateByUrl(url);
    count.forEach((r) => r.flush({ items: [entry('a', 'a.txt')], nextCursor: null }));
    await settle(fixture);
    await spaces();
    expect(confirm).not.toHaveBeenCalled();
    backend.expectNone(`${listUrl}/empty`);
  });

  it('retries the next page that failed, not the pages already read', async () => {
    await open([entry('a', 'a.txt')], { cursor: 'c2' });
    listRequests().forEach((r) => r.flush(null, { status: 500, statusText: 'x' }));
    await settle(fixture);
    const again = [...host().querySelectorAll('button')].find((b) => textOf(b).trim() === 'Reintentar')!;
    again.click();
    await settle(fixture);
    expect(listRequests().map((r) => r.request.params.get('cursor'))).toEqual(['c2']);
  });

  it('restores, reads the list again and keeps the focus in the page', async () => {
    await open([entry('a', 'a.txt'), entry('b', 'b.txt')]);
    await choose(0, 'Restaurar');
    const request = backend.expectOne('/api/trash/a/restore');
    expect(request.request.body).toEqual({});
    request.flush(null);
    await settle(fixture);
    await serve([entry('b', 'b.txt')]);

    expect(rows()).toHaveLength(1);
    expect(document.activeElement).toBe(rows()[0].querySelector('[data-testid="trash-actions"]'));
    expect(openDialog).not.toHaveBeenCalled();
  });

  it('asks for another name on a conflict and stays open while it keeps clashing', async () => {
    await open([entry('a', 'a.txt')]);
    let save!: (name: string) => Promise<string | null>;
    openDialog.mockImplementation(async (_component: unknown, config: { data: { initial: string; save: typeof save } }) => {
      expect(config.data.initial).toBe('a (restaurado).txt');
      save = config.data.save;
      return new Promise(() => undefined);
    });
    await choose(0, 'Restaurar');
    const conflict = { code: 'name_conflict' };
    backend.expectOne('/api/trash/a/restore').flush(conflict, { status: 409, statusText: 'Conflict' });
    await vi.waitFor(() => expect(openDialog).toHaveBeenCalledOnce());

    const first = save('a (restaurado).txt');
    await settle(fixture);
    const request = backend.expectOne('/api/trash/a/restore');
    expect(request.request.body).toEqual({ newName: 'a (restaurado).txt' });
    request.flush(conflict, { status: 409, statusText: 'Conflict' });
    expect(await first).toMatch(/nombre/i);

    const second = save('c.txt');
    await settle(fixture);
    backend.expectOne('/api/trash/a/restore').flush(null);
    expect(await second).toBeNull();
  });

  it('asks to restore the folder in the trash first', async () => {
    await open([entry('y', '2024', { kind: 'folder', originalPath: '/Viajes/2024' }), entry('v', 'Viajes', { kind: 'folder', originalPath: '/Viajes' })]);
    await choose(0, 'Restaurar');
    backend.expectOne('/api/trash/y/restore').flush({ code: 'parent_in_trash' }, { status: 409, statusText: 'Conflict' });
    await settle(fixture);
    await serve([entry('y', '2024', { originalPath: '/Viajes/2024' }), entry('v', 'Viajes', { originalPath: '/Viajes' })]);
    expect(alert()).toContain('«Viajes» está en la papelera. Restáurala primero');
  });

  it('purges only after confirming', async () => {
    await open([entry('a', 'a.txt')]);
    confirm.mockResolvedValueOnce(false);
    await choose(0, 'Eliminar definitivamente');
    backend.expectNone('/api/trash/a');

    await choose(0, 'Eliminar definitivamente');
    const request = backend.expectOne('/api/trash/a');
    expect([request.request.method, request.request.body]).toEqual(['DELETE', { confirm: true }]);
    request.flush(null);
    await settle(fixture);
    await serve([]);
    expect(textOf(host())).toContain('La papelera está vacía');
  });

  it.each([
    ['not_in_trash', 409, 'ya no está en la papelera'],
    ['node_not_found', 404, 'No existe o no tienes acceso'],
    ['purge_in_progress', 409, 'purgando'],
  ])('explains %s from another session and reads the list again', async (code, status, message) => {
    await open([entry('a', 'a.txt')]);
    await choose(0, 'Restaurar');
    backend.expectOne('/api/trash/a/restore').flush({ code }, { status, statusText: 'x' });
    await settle(fixture);
    await serve([]);
    expect(alert()).toContain(message);
    expect(rows()).toHaveLength(0);
  });

  describe('while the list is read again', () => {
    // With no layout only two rows of this list are drawn.
    const three = () => [entry('a', 'a.txt'), entry('b', 'b.txt'), entry('c', 'c.txt')];
    const trigger = (row: number) => rows()[row].querySelector<HTMLButtonElement>('[data-testid="trash-actions"]')!;
    const back = () => host().querySelector<HTMLAnchorElement>('a')!;

    /** Restores «a.txt» and leaves the reading that follows without an answer. */
    async function restoreFirst(): Promise<void> {
      await open(three());
      await choose(0, 'Restaurar');
      backend.expectOne('/api/trash/a/restore').flush(null);
      await settle(fixture);
    }

    it('keeps the menu opened meanwhile on its entry, with its actions and the focus', async () => {
      await restoreFirst();
      const restore = (await menu(1, ['read', 'restore', 'delete']))[0];
      restore.focus();
      await serve([entry('b', 'b.txt'), entry('c', 'c.txt')]);

      expect(document.activeElement).toBe(restore);
      expect(restore.getAttribute('aria-disabled')).not.toBe('true');
      restore.click();
      await settle(fixture);
      expect(backend.match((r) => r.url.endsWith('/restore')).map((r) => r.request.url)).toEqual(['/api/trash/b/restore']);
    });

    it('leaves the focus where the user has put it meanwhile', async () => {
      await restoreFirst();
      back().focus();
      await serve([entry('b', 'b.txt'), entry('c', 'c.txt')]);
      expect(document.activeElement).toBe(back());
    });

    it('takes the focus to where the entry was when nobody has moved it from its row', async () => {
      await open(three());
      trigger(1).focus();
      await choose(1, 'Restaurar');
      backend.expectOne('/api/trash/b/restore').flush(null);
      await settle(fixture);
      await serve([entry('a', 'a.txt'), entry('c', 'c.txt')]);
      expect(document.activeElement).toBe(trigger(1));
    });

    it('does not move the focus off an entry after a refusal, if the user went to another', async () => {
      await open(three());
      await choose(0, 'Restaurar');
      backend.expectOne('/api/trash/a/restore').flush({ code: 'parent_in_trash' }, { status: 409, statusText: 'Conflict' });
      await settle(fixture);
      const other = trigger(1);
      other.focus();
      await serve(three());
      TestBed.tick();
      expect(document.activeElement).toBe(other);
    });

    it('keeps the rows of the later pages until they have been read again', async () => {
      await open([entry('a', 'a.txt'), entry('b', 'b.txt')], { cursor: 'c2' });
      await serve([entry('c', 'c.txt'), entry('d', 'd.txt')]);
      await choose(0, 'Restaurar');
      backend.expectOne('/api/trash/a/restore').flush(null);
      await settle(fixture);
      const count = () => host().querySelector('[role="listitem"]')!.getAttribute('aria-setsize');
      await serve([entry('b', 'b.txt')], 'c2');
      expect(count()).toBe('4');
      await serve([entry('c', 'c.txt'), entry('d', 'd.txt')]);
      expect(count()).toBe('3');
    });
  });
});
