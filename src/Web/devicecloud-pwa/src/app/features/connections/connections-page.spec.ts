import { Dialog } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { API_BASE_URL } from '../../shared/api/api-base-url';
import { settle } from '../form-testing';
import { ConnectionsPage } from './connections-page';

const URL = '/api/me/connections';

function connection(extra: object = {}) {
  return {
    grantId: 'g-1',
    client: { clientId: 'c-1', displayName: 'cli-ia', redirectHost: '127.0.0.1' },
    scopeNodeIds: ['n-photos'],
    scopeActions: ['read', 'write'],
    requireOutOfBandApproval: false,
    nodes: [{ id: 'n-photos', name: 'Fotos', path: 'Casa/Fotos' }],
    createdAt: '2026-11-01T10:00:00Z',
    updatedAt: '2026-11-01T10:00:00Z',
    lastUsedAt: '2026-11-02T10:00:00Z',
    activeSessions: 1,
    version: 3,
    ...extra,
  };
}

describe('ConnectionsPage (/account/connections, issue 0294)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'account/connections', component: ConnectionsPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'https://nube.casa' },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/account/connections');
  });

  afterEach(() => TestBed.inject(Dialog).closeAll());

  const text = (element: Element) => (element.textContent ?? '').replace(/\s+/g, ' ');
  const page = () => harness.routeNativeElement!;
  const byId = (id: string) => [...document.querySelectorAll<HTMLElement>(`[data-testid="${id}"]`)];
  const rows = () => byId('connection');
  const click = async (id: string) => {
    const element = byId(id)[0];
    expect(element, id).toBeDefined();
    element.click();
    await settle(harness.fixture);
  };
  const flushList = async (...items: object[]) => {
    backend.expectOne({ method: 'GET', url: URL }).flush(items);
    await settle(harness.fixture);
  };
  const flushPermissions = async (id = 'n-photos') => {
    backend.expectOne(`/api/nodes/${id}/permissions/mine`).flush({ actions: ['read', 'write', 'token.issue'] });
    await settle(harness.fixture);
  };
  const action = async (name: string) => {
    const box = document.querySelector<HTMLInputElement>(`input[data-action="${name}"]`);
    expect(box, name).not.toBeNull();
    box!.click();
    await settle(harness.fixture);
  };
  const openEditor = async () => {
    await flushList(connection());
    await click('connection-edit');
    await flushPermissions();
  };
  const fail = (status: number, code: string) => [{ code }, { status, statusText: 'x' }] as const;

  it('shows the clientId only when two clients share name and domain', async () => {
    const twin = (grantId: string, clientId: string) => connection({ grantId, client: { clientId, displayName: 'gemelo', redirectHost: '127.0.0.1' } });
    await flushList(twin('g-1', 'c-uno'), twin('g-2', 'c-dos'), connection({ grantId: 'g-3', client: { clientId: 'c-solo', displayName: 'otro', redirectHost: '127.0.0.1' } }));
    expect(text(rows()[0])).toContain('c-uno');
    expect(text(rows()[1])).toContain('c-dos');
    expect(text(rows()[2])).not.toContain('c-solo');
  });

  it('offers «Reintentar» when the list cannot be loaded', async () => {
    backend.expectOne(URL).flush(...fail(500, 'internal_error'));
    await settle(harness.fixture);
    await click('connections-retry');
    await flushList(connection());
    expect(rows()).toHaveLength(1);
    expect(byId('connections-retry')).toHaveLength(0);
  });

  it('lists each connection with its folders, actions, last use and active Sessions', async () => {
    await flushList(connection({ client: { clientId: 'c-1', displayName: 'cli\u202e-ia', redirectHost: '127.0.0.1' } }));

    expect(rows().length).toBe(1);
    const row = text(rows()[0]);
    for (const part of ['cli-ia', 'Casa/Fotos', 'Ver y descargar', 'Crear y modificar', 'Sesiones activas: 1', 'Último uso', '2026'])
      expect(row).toContain(part);
    backend.verify();
  });

  it('shows a Node that no longer exists as «Ya no existe»', async () => {
    await flushList(connection({ nodes: [{ id: 'n-photos', missing: true }] }));

    expect(text(rows()[0] ?? page())).toContain('Ya no existe');
    expect(text(page())).not.toContain('n-photos');
  });

  it('shows the /mcp address of this server with «Copiar» and a link to the Tokens', async () => {
    const written: string[] = [];
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: async (value: string) => void written.push(value) } });
    await flushList();

    expect(byId('mcp-url')[0]?.textContent?.trim()).toBe('https://nube.casa/mcp');
    await click('mcp-copy');
    expect(written).toEqual(['https://nube.casa/mcp']);
    expect(page().querySelector('a[href="/tokens"]')).not.toBeNull();
  });

  it('saves a narrower scope with If-Match, without asking, and shows the updated connection', async () => {
    await openEditor();
    await action('write');
    expect(byId('scope-widened').length).toBe(0);
    await click('connection-save');

    const put = backend.expectOne({ method: 'PUT', url: `${URL}/g-1` });
    expect(put.request.headers.get('If-Match')).toBe('"3"');
    expect(put.request.body).toEqual({ scopeNodeIds: ['n-photos'], scopeActions: ['read'], requireOutOfBandApproval: false });
    put.flush({ version: 4 });
    await settle(harness.fixture);
    await flushList(connection({ scopeActions: ['read'], version: 4 }));

    expect(byId('connection-save').length).toBe(0);
    expect(text(rows()[0])).not.toContain('Crear y modificar');
    backend.verify();
  });

  it('shows that the access gets wider before saving', async () => {
    await openEditor();
    await action('delete');

    expect(byId('scope-widened').length).toBe(1);
  });

  it('sends requireOutOfBandApproval', async () => {
    await openEditor();
    await click('scope-require-approval');
    await click('connection-save');

    const put = backend.expectOne({ method: 'PUT', url: `${URL}/g-1` });
    expect(put.request.body.requireOutOfBandApproval).toBe(true);
    expect(put.request.headers.get('If-Match')).toBe('"3"');
  });

  it('reloads on 412, keeps what was chosen and warns', async () => {
    await openEditor();
    await action('write');
    await click('connection-save');
    backend.expectOne(`${URL}/g-1`).flush(...fail(412, 'grant_version_mismatch'));
    await settle(harness.fixture);
    await flushList(connection({ scopeActions: ['read'], version: 7 }));

    expect(text(byId('connection-error')[0] ?? page())).toContain('Otra persona cambió esta conexión; revisa los datos');
    await click('connection-save');
    const put = backend.expectOne(`${URL}/g-1`);
    expect(put.request.headers.get('If-Match')).toBe('"7"');
    expect(put.request.body.scopeActions).toEqual(['read']);
  });

  it('shows the errors of a folder next to it', async () => {
    await openEditor();
    await click('connection-save');
    backend.expectOne(`${URL}/g-1`).flush({ code: 'node_action_denied', nodeId: 'n-photos' }, { status: 403, statusText: 'x' });
    await settle(harness.fixture);

    expect(text(byId('scope-folder')[0])).toContain('no tienes permiso para concederla');
    expect((byId('connection-save')[0] as HTMLButtonElement).disabled).toBe(true);
  });

  it('removes the connection that no longer exists when saving', async () => {
    await openEditor();
    await click('connection-save');
    backend.expectOne(`${URL}/g-1`).flush(...fail(404, 'grant_not_found'));
    await settle(harness.fixture);

    expect(byId('connection-save').length).toBe(0);
    expect(rows().length).toBe(0);
    expect(text(page())).toContain('Esta conexión ya no existe');
    await flushList(connection({ grantId: 'g-2' }));
    expect(rows().length).toBe(1);
    expect(text(page())).toContain('Esta conexión ya no existe');
    backend.verify();
  });

  const closings: [string, () => void][] = [
    ['Cancelar', () => [...document.querySelectorAll<HTMLButtonElement>('.dc-dialog button')].find((b) => b.textContent?.trim() === 'Cancelar')!.click()],
    ['Escape', () => void document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }))],
    ['a click outside', () => document.querySelector<HTMLElement>('.cdk-overlay-backdrop')!.click()],
  ];
  const conflict = async () => {
    await click('connection-save');
    backend.expectOne(`${URL}/g-1`).flush(...fail(412, 'grant_version_mismatch'));
    await settle(harness.fixture);
  };

  it.each(closings)('reads the list again when the editor is closed after a 412 with %s', async (_, close) => {
    await openEditor();
    await conflict();
    await flushList(connection({ version: 7 }));

    close();
    await settle(harness.fixture);
    expect(byId('connection-save').length).toBe(0);
    await flushList(connection({ scopeActions: ['read'], version: 7 }));

    expect(text(rows()[0])).not.toContain('Crear y modificar');
    backend.verify();
  });

  it.each(closings)('asks for nothing when the editor is closed with %s without a conflict', async (_, close) => {
    await openEditor();

    close();
    await settle(harness.fixture);

    expect(byId('connection-save').length).toBe(0);
    backend.verify();
  });

  it('shows after a 412 what is granted today and would be removed, and the approval in force', async () => {
    await openEditor();
    await action('write');
    expect(byId('connection-current-grant').length).toBe(0);
    await conflict();
    await flushList(
      connection({
        scopeNodeIds: ['n-photos', 'n-docs'],
        nodes: [
          { id: 'n-photos', name: 'Fotos', path: 'Casa/Fotos' },
          { id: 'n-docs', name: 'Docs', path: 'Casa/Docs' },
        ],
        scopeActions: ['read', 'move'],
        requireOutOfBandApproval: true,
        version: 7,
      }),
    );

    const items = (id: string) => byId(id).map((item) => text(item).trim());
    expect(byId('connection-current-grant').length).toBe(1);
    expect(items('current-grant-folder')).toEqual(['Casa/Fotos', 'Casa/Docs Se quitará']);
    expect(items('current-grant-action')).toEqual(['Ver y descargar', 'Mover y renombrar Se quitará']);
    expect(items('current-grant-approval')).toEqual(['Las acciones destructivas exigen tu aprobación en Device Cloud.']);

    await action('move');
    expect(items('current-grant-action')).toEqual(['Ver y descargar', 'Mover y renombrar']);
  });

  it('says after a 412 that today no approval is required when the person asks for it', async () => {
    await openEditor();
    await click('scope-require-approval');
    await conflict();
    await flushList(connection({ version: 7 }));

    expect(text(byId('current-grant-approval')[0] ?? page())).toContain('Hoy las acciones destructivas no exigen tu aprobación.');
  });

  it('revokes after a confirmation that says what will happen', async () => {
    await flushList(connection());
    await click('connection-revoke');
    const dialog = document.querySelector('app-confirm-dialog');
    expect(dialog?.textContent).toContain('tendrá que pedir acceso de nuevo');
    expect(dialog?.textContent).toContain('solicitudes pendientes se cancelarán');
    backend.expectNone({ method: 'DELETE', url: `${URL}/g-1` });

    dialog!.querySelectorAll('button')[1].click();
    await settle(harness.fixture);
    backend.expectOne({ method: 'DELETE', url: `${URL}/g-1` }).flush(null, { status: 204, statusText: 'x' });
    await settle(harness.fixture);

    expect(rows().length).toBe(0);
  });

  it('removes the connection that no longer exists when revoking', async () => {
    await flushList(connection());
    await click('connection-revoke');
    document.querySelector('app-confirm-dialog')!.querySelectorAll('button')[1].click();
    await settle(harness.fixture);
    backend.expectOne(`${URL}/g-1`).flush(...fail(404, 'grant_not_found'));
    await settle(harness.fixture);

    expect(rows().length).toBe(0);
    expect(text(page())).toContain('Esta conexión ya no existe');
  });

  it('is linked from the account page and has its own route', () => {
    const paths = routes.flatMap((route) => (route.children ?? [route]).map((child) => child.path));
    expect(paths).toContain('account/connections');
  });

  it('paints a connection with the fields the server omits', async () => {
    await flushList(connection({ lastUsedAt: undefined, nodes: [{ id: 'n-photos', missing: true }] }));
    expect(text(rows()[0])).toContain('Sin usar todavía');
    expect(text(rows()[0])).toContain('Ya no existe');
  });

  it('paints no host line for a client without a redirect address', async () => {
    await flushList(connection({ client: { clientId: 'c-1', displayName: 'cli-ia', redirectHost: '' } }));

    expect([...rows()[0].querySelectorAll('p')].filter((paragraph) => !text(paragraph).trim())).toEqual([]);
  });
});
