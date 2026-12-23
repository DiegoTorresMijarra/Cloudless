import { CdkDrag } from '@angular/cdk/drag-drop';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { NoticeService } from '../../core/notice/notice.service';
import { AuthService } from '../../core/auth/auth.service';
import { NodeAction, NodeChild, PathSegment } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text } from '../form-testing';
import { FilesPage } from './files-page';
import { FolderPage } from './folder-page';
import { FolderStore } from './folder-store';
import { itemMenu } from './item-menu';
import { NodeOperations } from './node-operations';
import { SharedPage } from './shared-page';
import { detail, file, folder } from './testing';

describe('explorer pages (issue 0154)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'files', component: FilesPage },
          { path: 'files/:nodeId', component: FolderPage },
          { path: 'shared', component: SharedPage },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  const root = () => harness.routeNativeElement as HTMLElement;
  const all = (selector: string) => [...root().querySelectorAll<HTMLElement>(selector)];
  const names = () => all('[data-testid="node-name"]').map((e) => e.textContent?.trim());

  async function openFolder(path: readonly PathSegment[], items: NodeChild[], actions = ['read'], over = {}) {
    const id = (path.at(-1) as { id: string }).id;
    harness ??= await RouterTestingHarness.create();
    await harness.navigateByUrl(`/files/${id}`);
    backend.expectOne(`/api/nodes/${id}`).flush(detail(id, path, over));
    await settle(harness.fixture);
    backend.expectOne(`/api/nodes/${id}/permissions/mine`).flush({ actions });
    backend.expectOne((r) => r.url === `/api/nodes/${id}/children`).flush({ items, nextCursor: null });
    await settle(harness.fixture);
  }

  afterEach(() => (harness = undefined as never));

  describe('/files', () => {
    const space = (id: string, name: string, kind: 'personal' | 'shared', ownerUserId: string | null, quotaBytes: number | null) => ({
      id,
      name,
      kind,
      ownerUserId,
      rootNodeId: `r-${id}`,
      usage: { usedBytes: 1536, quotaBytes, percent: quotaBytes === null ? null : 50, reservedBytes: 0 },
    });

    it('shows a card per Espacio, the own personal one first, with its use, and «Compartido conmigo»', async () => {
      harness = await RouterTestingHarness.create('/files');
      backend
        .expectOne('/api/spaces')
        .flush([space('s1', 'Familia', 'shared', null, null), space('s2', 'Pablo', 'personal', 'other', 3072), space('s3', 'Lucía', 'personal', 'me', 3072)]);
      await settle(harness.fixture);

      const cards = all('[data-testid="space-card"]');
      expect(cards.map((c) => c.querySelector('a')?.textContent?.trim())).toEqual(['Lucía', 'Pablo', 'Familia']);
      expect(cards[0].querySelector('a')?.getAttribute('href')).toBe('/files/r-s3');
      expect(cards[0].textContent).toContain('1,5 KB de 3 KB');
      expect(cards[2].textContent).toContain('1,5 KB usados');
      expect(root().querySelector('a[href="/shared"]')?.textContent).toContain('Compartido conmigo');
    });
  });

  describe('/files/:nodeId', () => {
    const path = [
      { id: 'r', name: 'Lucía' },
      { id: 'v', name: 'Viajes' },
      { id: 'y', name: '2024' },
    ];

    it('selects the element a search result points at (issue 0156)', async () => {
      harness = await RouterTestingHarness.create();
      await harness.navigateByUrl('/files/y?selected=b');
      backend.expectOne('/api/nodes/y').flush(detail('y', path));
      await settle(harness.fixture);
      backend.expectOne('/api/nodes/y/permissions/mine').flush({ actions: ['read'] });
      backend.expectOne((r) => r.url === '/api/nodes/y/children').flush({ items: [file('a')], nextCursor: 'c1' });
      await settle(harness.fixture);
      backend.match((r) => r.url === '/api/nodes/y/children').forEach((r) => r.flush({ items: [file('b')], nextCursor: null }));
      await settle(harness.fixture);

      const checked = all('[data-testid="node-row"] input:checked').map((e) => e.getAttribute('aria-label'));
      expect(checked).toEqual(['Seleccionar b.jpg']);
    });

    it('shows the crumbs, the rows with size and date, and a way up', async () => {
      await openFolder(path, [folder('d', 'Verano'), file('a', 'playa.jpg')]);

      expect(text(harness.fixture, 'h1')).toBe('2024');
      expect(all('dc-breadcrumbs li').map((li) => li.textContent?.replace('›', '').trim())).toEqual(['Lucía', 'Viajes', '2024']);
      expect(names()).toEqual(['Verano', 'playa.jpg']);
      expect(all('[data-testid="node-row"]')[1].textContent).toContain('1,5 KB');
      expect(all('[data-testid="node-row"]')[0].querySelector('a')?.getAttribute('href')).toBe('/files/d');
      expect(root().querySelector('[data-testid="up"]')?.getAttribute('href')).toBe('/files/v');
    });

    it('goes up to «Compartido conmigo» when the parent cannot be read', async () => {
      await openFolder([{ hidden: true }, { id: 'y', name: '2024' }] as PathSegment[], []);

      expect(all('dc-breadcrumbs li').map((li) => li.textContent?.replace('›', '').trim())).toEqual(['…', '2024']);
      expect(root().querySelector('[data-testid="up"]')?.getAttribute('href')).toBe('/shared');
      expect(root().textContent).toContain('Esta carpeta está vacía');
    });

    it('goes up to the Espacios from the root of one', async () => {
      await openFolder([{ id: 'r', name: 'Lucía' }], []);
      expect(root().querySelector('[data-testid="up"]')?.getAttribute('href')).toBe('/files');
    });

    it('keeps asking while the pages leave the screen unfilled', async () => {
      harness = await RouterTestingHarness.create('/files/r');
      backend.expectOne('/api/nodes/r').flush(detail('r', [{ id: 'r', name: 'Lucía' }]));
      await settle(harness.fixture);
      backend.expectOne('/api/nodes/r/permissions/mine').flush({ actions: ['read'] });
      const page = (cursor: string | null) =>
        backend.expectOne((r) => r.url === '/api/nodes/r/children' && r.params.get('cursor') === cursor);
      page(null).flush({ items: [], nextCursor: 'c1' });
      await settle(harness.fixture);
      page('c1').flush({ items: [file('a')], nextCursor: 'c2' });
      await settle(harness.fixture);
      page('c2').flush({ items: [file('b')], nextCursor: null });
      await settle(harness.fixture);
      backend.match((r) => r.url.endsWith('/thumbnail'));

      expect(names()).toEqual(['a.jpg', 'b.jpg']);
    });

    it('asks for the permissions of an item only when its menu is opened', async () => {
      await openFolder(path, [folder('d', 'Verano')]);
      backend.expectNone('/api/nodes/d/permissions/mine');

      all('[data-testid="node-row"] dc-menu button')[0].click();
      await settle(harness.fixture);
      backend.expectOne('/api/nodes/d/permissions/mine').flush({ actions: ['read'] });
      await settle(harness.fixture);
    });

    it('selects with the checkboxes and counts what is selected', async () => {
      await openFolder(path, [folder('d', 'Verano'), file('a', 'playa.jpg')]);
      backend.match((r) => r.url.endsWith('/thumbnail'));
      const boxes = all('input[type="checkbox"]') as HTMLInputElement[];
      expect(boxes.map((b) => b.getAttribute('aria-label'))).toEqual(['Seleccionar Verano', 'Seleccionar playa.jpg']);

      boxes[0].click();
      await settle(harness.fixture);
      expect(text(harness.fixture, '[data-testid="selection"]')).toContain('1 seleccionado');

      boxes[0].dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', shiftKey: true, bubbles: true }));
      await settle(harness.fixture);
      expect(text(harness.fixture, '[data-testid="selection"]')).toContain('2 seleccionados');
      expect(document.activeElement?.getAttribute('aria-label') ?? '').toBe('Seleccionar playa.jpg');
    });

    it('selects with a long press on touch, without opening the folder', async () => {
      await openFolder(path, [folder('d', 'Verano')]);
      const link = all('[data-testid="node-name"]')[0];
      vi.useFakeTimers();
      link.dispatchEvent(Object.assign(new Event('pointerdown', { bubbles: true }), { pointerType: 'touch', clientX: 0, clientY: 0 }));
      vi.advanceTimersByTime(600);
      vi.useRealTimers();
      link.dispatchEvent(new Event('pointerup', { bubbles: true }));
      link.click();
      await settle(harness.fixture);

      expect(text(harness.fixture, '[data-testid="selection"]')).toContain('1 seleccionado');
      expect(TestBed.inject(Router).url).toBe('/files/y');
    });

    it('reorders the loaded items by size on request', async () => {
      const small = { ...file('a', 'a.txt') };
      const big = { ...file('b', 'b.txt'), current: { ...file('b').current!, size: 5000 } };
      await openFolder(path, [small, big]);
      backend.match((r) => r.url.endsWith('/thumbnail'));

      all('[data-testid="sort-size"]')[0].click();
      await settle(harness.fixture);
      expect(names()).toEqual(['b.txt', 'a.txt']);
      expect(all('[data-testid="sort-size"]')[0].getAttribute('aria-pressed')).toBe('true');
    });

    it('goes back to the previous visible level, saying why, when the folder is gone', async () => {
      await openFolder(path, []);
      TestBed.inject(NoticeService).dismiss();

      await harness.navigateByUrl('/files');
      backend.expectOne('/api/spaces').flush([]);
      await harness.navigateByUrl('/files/y');
      backend.expectOne('/api/nodes/y').flush({ code: 'node_not_found' }, { status: 404, statusText: 'Not Found' });
      await settle(harness.fixture);

      expect(TestBed.inject(Router).url).toBe('/files/v');
      expect(TestBed.inject(NoticeService).message()).toContain('No existe o no tienes acceso');
      backend.expectOne('/api/nodes/v');
    });

    it('goes to the Espacios for an id it never saw', async () => {
      harness = await RouterTestingHarness.create('/files/nope');
      backend.expectOne('/api/nodes/nope').flush({ code: 'node_not_found' }, { status: 404, statusText: 'Not Found' });
      await settle(harness.fixture);

      expect(TestBed.inject(Router).url).toBe('/files');
      expect(TestBed.inject(NoticeService).message()).toContain('No existe o no tienes acceso');
      backend.expectOne('/api/spaces');
    });
  });

  describe('actions on the folder (issue 0155)', () => {
    const path = [{ id: 'r', name: 'Lucía' }, { id: 'docs', name: 'Docs' }];
    const button = (label: string) => all('button').find((b) => b.textContent?.trim() === label) as HTMLButtonElement | undefined;
    const select = async (index: number) => {
      all('[data-testid="node-row"] input')[index].click();
      await settle(harness.fixture);
    };

    it('offers no «Nueva carpeta» without write', async () => {
      await openFolder(path, [file('a')], ['read', 'move']);
      expect(names()).toEqual(['a.jpg']);
      expect(button('Nueva carpeta')).toBeUndefined();
    });

    it('creates a folder and shows it without emptying the page', async () => {
      const operations = TestBed.inject(NodeOperations);
      const create = vi.spyOn(operations, 'createFolder').mockResolvedValue(true);
      await openFolder(path, [file('a', 'a.txt')], ['read', 'write']);
      button('Nueva carpeta')!.click();
      await settle(harness.fixture);
      expect(create).toHaveBeenCalledWith('docs');
      backend.expectOne((r) => r.url === '/api/nodes/docs/children').flush({ items: [folder('n', 'Facturas'), file('a', 'a.txt')], nextCursor: null });
      await settle(harness.fixture);
      expect(names()).toEqual(['Facturas', 'a.txt']);
    });

    it('moves or trashes the selection, according to what the folder allows', async () => {
      const operations = TestBed.inject(NodeOperations);
      const move = vi.spyOn(operations, 'moveWithPicker').mockResolvedValue(false);
      const trash = vi.spyOn(operations, 'trash').mockResolvedValue(false);
      await openFolder(path, [file('a'), file('b')], ['read', 'move', 'delete']);
      await select(1);
      button('Mover a…')!.click();
      button('Enviar a la papelera')!.click();
      expect(move.mock.calls[0]).toEqual([[expect.objectContaining({ id: 'b' })], { folderId: 'docs', spaceId: 's1' }, expect.any(Function)]);
      expect(trash.mock.calls[0][0].map((i) => i.id)).toEqual(['b']);
    });

    it('offers no action on the selection without permissions', async () => {
      await openFolder(path, [file('a')], ['read']);
      await select(0);
      expect(button('Mover a…')).toBeUndefined();
      expect(button('Enviar a la papelera')).toBeUndefined();
    });

    it('moves the dragged element, or the whole selection, to the folder or crumb under the pointer', async () => {
      const operations = TestBed.inject(NodeOperations);
      const move = vi.spyOn(operations, 'move').mockResolvedValue(false);
      await openFolder(path, [folder('arch', 'Archivo'), file('a'), file('b')], ['read', 'move']);
      const page = harness.routeDebugElement!.componentInstance as FolderPage;
      const under = (id: string) => {
        document.elementsFromPoint = () => [root().querySelector(`[data-drop-id="${id}"]`)!];
      };
      const items = [folder('arch', 'Archivo'), file('a'), file('b')];

      under('arch');
      await page.drop(items[1], { x: 1, y: 1 });
      expect(move.mock.calls[0]).toEqual([
        [expect.objectContaining({ id: 'a' })],
        { folderId: 'docs', spaceId: 's1' },
        { nodeId: 'arch', name: 'Archivo', spaceId: 's1' },
      ]);

      await select(1);
      await select(2);
      under('r');
      await page.drop(items[1], { x: 1, y: 1 });
      expect(move.mock.calls[1][0].map((i) => i.id)).toEqual(['a', 'b']);
      expect(move.mock.calls[1][2]).toEqual({ nodeId: 'r', name: 'Lucía', spaceId: 's1' });
    });
  });

  describe('item menu (issue 0155)', () => {
    const ids = (actions: NodeAction[]) => itemMenu(file('a'), new Set(actions), true).map((i) => i.id);

    it('offers each action only with its permission', () => {
      expect(ids([])).toEqual(['open']);
      expect(ids(['write'])).toEqual(['open']);
      expect(ids(['move'])).toEqual(['open', 'rename', 'move']);
      expect(ids(['delete'])).toEqual(['open', 'trash']);
    });

    it('disables the changes without connection', () => {
      const items = itemMenu(file('a'), new Set<NodeAction>(['move', 'delete']), false);
      expect(items.filter((i) => i.disabled).map((i) => i.id)).toEqual(['rename', 'move', 'trash']);
    });
  });

  describe('/shared', () => {
    const item = (nodeId: string, name: string) => ({
      nodeId,
      spaceId: 's',
      name,
      kind: 'folder',
      via: { type: 'group', id: 'g', name: 'Familia' },
      actions: ['read', 'write'],
    });

    it('lists what others share, through whom and with which actions, past empty pages', async () => {
      harness = await RouterTestingHarness.create('/shared');
      backend.expectOne((r) => r.url === '/api/me/shared' && r.params.get('cursor') === null).flush({ items: [], nextCursor: 'c' });
      await settle(harness.fixture);
      backend.expectOne((r) => r.url === '/api/me/shared' && r.params.get('cursor') === 'c').flush({ items: [item('y', '2024')], nextCursor: null });
      await settle(harness.fixture);

      const [row] = all('[data-testid="shared-row"]');
      expect(row.querySelector('a')?.getAttribute('href')).toBe('/files/y');
      expect(row.textContent).toContain('Por el grupo Familia');
      expect(row.textContent).toContain('Ver');
      expect(row.textContent).toContain('Escribir');
    });

    it('says so when nothing is shared', async () => {
      harness = await RouterTestingHarness.create('/shared');
      backend.expectOne('/api/me/shared').flush({ items: [], nextCursor: null });
      await settle(harness.fixture);
      expect(root().textContent).toContain('Nadie ha compartido nada contigo');
    });
  });

  describe('papelera y versiones (issues 0160, 0161)', () => {
    const link = () => root().querySelector('[data-testid="trash-link"]')?.getAttribute('href') ?? null;

    it('links to the trash from the root folder of the Space only', async () => {
      await openFolder([{ id: 'r', name: 'Personal' }], [], ['read'], { parentId: null });
      expect(link()).toBe('/files/r/trash');

      await openFolder([{ id: 'r', name: 'Personal' }, { id: 'y', name: '2024' }], [], ['read'], { parentId: 'r' });
      expect(link()).toBeNull();
    });
  });

  describe('política de versionado (issue 0164)', () => {
    const offered = () => all('button').some((b) => b.textContent?.trim() === 'Política de versionado');

    it('is not offered on the root folder of a Space, which is configured in Administración', async () => {
      await openFolder([{ id: 'r', name: 'Personal' }, { id: 'y', name: '2024' }], [], ['read', 'admin'], { parentId: 'r' });
      expect(offered()).toBe(true);

      await openFolder([{ id: 'r', name: 'Personal' }], [], ['read', 'admin'], { parentId: null });
      expect(offered()).toBe(false);
    });
  });

  describe('carpeta compartida con el padre oculto, que no es la raíz (0164)', () => {
    // The server answers `parentId: null` when the parent cannot be read; the path still has the hidden ancestor.
    const openShared = () => openFolder([{ hidden: true }, { id: 'y', name: 'Viajes' }], [], ['read', 'share', 'admin']);
    const button = (label: string) => all('button').find((b) => b.textContent?.trim() === label);

    async function shareData(open: () => Promise<void>): Promise<{ isRoot: boolean }> {
      const dialog = vi.spyOn(TestBed.inject(AppDialogs), 'open').mockResolvedValue(undefined);
      await open();
      (button('Compartir') as HTMLElement).click();
      await vi.waitFor(() => expect(dialog).toHaveBeenCalled());
      return (dialog.mock.calls[0][1] as { data: { isRoot: boolean } }).data;
    }

    it('is offered «Política de versionado»', async () => {
      await openShared();
      expect(button('Política de versionado')).toBeDefined();
    });

    it('has no link to the trash', async () => {
      await openShared();
      expect(root().querySelector('[data-testid="trash-link"]')).toBeNull();
    });

    it('is not shared as a root, so inheritance can be cut', async () => {
      expect((await shareData(openShared)).isRoot).toBe(false);
    });

    it('still shares the root folder of a Space as a root', async () => {
      const data = await shareData(() => openFolder([{ id: 'r', name: 'Personal' }], [], ['read', 'share'], { parentId: null }));
      expect(data.isRoot).toBe(true);
    });
  });

  describe('a folder read again while the user is on a row (0161)', () => {
    const path = [{ id: 'r', name: 'Lucía' }, { id: 'docs', name: 'Docs' }];
    const rowNames = () => names();
    const count = () => text(harness.fixture, '[data-testid="selection"]');

    async function reload(items: NodeChild[]): Promise<void> {
      void harness.routeDebugElement!.injector.get(FolderStore).refresh();
      backend.expectOne((r) => r.url === '/api/nodes/docs/children').flush({ items, nextCursor: null });
      await settle(harness.fixture);
    }

    const box = (name: string) => all('input[type="checkbox"]').find((b) => b.getAttribute('aria-label') === `Seleccionar ${name}`)!;

    async function click(name: string): Promise<void> {
      box(name).click();
      await settle(harness.fixture);
    }

    beforeEach(async () => {
      await openFolder(path, [folder('a', 'A'), folder('b', 'B'), folder('c', 'C')], ['read', 'move']);
      document.body.appendChild(harness.fixture.nativeElement);
    });

    afterEach(() => (harness.fixture.nativeElement as HTMLElement).remove());

    it('keeps the open menu on its element and does not lose its actions', async () => {
      const rename = vi.spyOn(TestBed.inject(NodeOperations), 'rename').mockResolvedValue(false);
      all('[data-testid="node-row"] dc-menu button')[1].click();
      await settle(harness.fixture);
      backend.expectOne('/api/nodes/b/permissions/mine').flush({ actions: ['read', 'move'] });
      await settle(harness.fixture);

      await reload([folder('z', 'Antes'), folder('a', 'A'), folder('b', 'B'), folder('c', 'C')]);
      // With no layout only the first three rows are drawn.
      expect(rowNames()).toEqual(['Antes', 'A', 'B']);
      const item = [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find((i) => i.textContent?.trim() === 'Renombrar');
      expect(item, 'Renombrar').toBeDefined();
      item!.click();
      expect(rename.mock.calls.map(([node]) => node.id)).toEqual(['b']);
    });

    it('takes out of the selection what is no longer there', async () => {
      await click('A');
      await click('B');
      await reload([folder('b', 'B')]);
      expect(count()).toContain('1 seleccionado');
      await reload([folder('a', 'A'), folder('b', 'B')]);
      expect(all('input:checked').map((e) => e.getAttribute('aria-label'))).toEqual(['Seleccionar B']);
    });

    it('extends the selection from the element where it started, wherever it is now', async () => {
      await click('A');
      await reload([folder('z', 'Antes'), folder('a', 'A'), folder('b', 'B')]);
      box('A').dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', shiftKey: true, bubbles: true }));
      await settle(harness.fixture);
      expect(all('input:checked').map((e) => e.getAttribute('aria-label'))).toEqual(['Seleccionar A', 'Seleccionar B']);
    });

    // The CDK completes its `ended` without emitting when the row being dragged is destroyed.
    it('unfreezes, and moves nothing, when the row being dragged is destroyed', async () => {
      const move = vi.spyOn(TestBed.inject(NodeOperations), 'move').mockResolvedValue(false);
      const drag = harness.fixture.debugElement.queryAll(By.directive(CdkDrag))[1].injector.get(CdkDrag);
      drag.started.emit({ source: drag, event: new MouseEvent('mousemove') });
      await reload([folder('z', 'Antes'), folder('a', 'A'), folder('b', 'B'), folder('c', 'C')]);
      expect(rowNames()).toEqual(['A', 'B', 'C']);

      const store = harness.routeDebugElement!.injector.get(FolderStore);
      const node = store.node();
      store.node.set(null);
      await settle(harness.fixture);
      store.node.set(node);
      await settle(harness.fixture);

      expect(rowNames().slice(0, 3)).toEqual(['Antes', 'A', 'B']);
      // Nor is the next click taken for the one that follows a long press.
      await click('A');
      expect(count()).toContain('1 seleccionado');
      expect(move).not.toHaveBeenCalled();
    });
  });
});
