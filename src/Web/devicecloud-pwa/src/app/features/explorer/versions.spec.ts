import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { LiveAnnouncer } from '@angular/cdk/a11y';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AuthService } from '../../core/auth/auth.service';
import { Version } from '../../shared/api/content-api';
import { NodeAction } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle } from '../form-testing';
import { AuthorNames, Authors, authorLabel } from './authors';
import { Downloads } from './downloads';
import { itemMenu } from './item-menu';
import { restoredName } from './restored-name';
import { file, folder } from './testing';
import { VersionsPanel } from './versions-panel';

const names: AuthorNames = {
  users: new Map([['u1', 'Ana'], ['u2', 'Pablo']]),
  devices: new Map([['d1', 'Móvil de Ana']]),
  tokens: new Map([['t1', 'dc_ab12']]),
};

describe('author of a Version or of a trashed Node (issue 0160)', () => {
  it.each([
    ['a user', { type: 'user', id: 'u1', userId: 'u1' }, 'Ana'],
    ['a Device', { type: 'device', id: 'd1', userId: 'u1' }, 'Ana · Móvil de Ana'],
    ['a Device the API does not name', { type: 'device', id: 'dx', userId: 'u2' }, 'Pablo · un Dispositivo'],
    ['a Token', { type: 'token', id: 't1', userId: 'u1' }, 'Ana · Token dc_ab12'],
    ['a Token the API does not name', { type: 'token', id: 'tx', userId: 'u2' }, 'Pablo · un Token'],
    ['a user the directory does not have', { type: 'user', id: 'ux', userId: 'ux' }, 'Usuario desconocido'],
  ] as const)('%s', (_case, author, label) => expect(authorLabel(author, names)).toBe(label));

  it('is unknown when the API gives none', () => expect(authorLabel(null, names)).toBe('Autor desconocido'));
});

describe('restored name (issue 0161)', () => {
  it.each([
    ['a.txt', 'file', 'a (restaurado).txt'],
    ['a.tar.gz', 'file', 'a.tar (restaurado).gz'],
    ['LEEME', 'file', 'LEEME (restaurado)'],
    ['.env', 'file', '.env (restaurado)'],
    ['fotos.2026', 'folder', 'fotos.2026 (restaurado)'],
  ] as const)('%s', (name, kind, proposal) => expect(restoredName(name, kind)).toBe(proposal));
});

describe('«Versiones» in the menu (issue 0160)', () => {
  const ids = (actions: NodeAction[], item = file('a')) => itemMenu(item, new Set(actions), true).map((i) => i.id);

  it('is offered for a file, with history only', () => {
    expect(ids(['read', 'history'])).toContain('versions');
    expect(ids(['read'])).not.toContain('versions');
    expect(ids(['read', 'history'], folder('f'))).not.toContain('versions');
  });
});

const version = (id: string, over: Partial<Version> = {}): Version => ({
  id,
  size: 1536,
  sourceMTime: '2026-03-01T10:00:00Z',
  uploadedAt: '2026-03-05T09:07:00Z',
  uploadedBy: { type: 'user', id: 'u1', userId: 'u1' },
  deviceId: null,
  isCurrent: false,
  restoredFromVersionId: null,
  ...over,
});

const list = (): Version[] => [
  version('v3', { isCurrent: true, uploadedAt: '2026-03-07T09:00:00Z', restoredFromVersionId: 'v1' }),
  version('v2', { uploadedAt: '2026-03-06T09:00:00Z', uploadedBy: { type: 'device', id: 'd1', userId: 'u1' } }),
  version('v1', { sourceMTime: null, uploadedBy: null }),
];

describe('versions panel (issue 0160)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<VersionsPanel>;
  const changed = vi.fn();
  const confirm = vi.fn();
  const openDialog = vi.fn(async (..._args: unknown[]) => undefined);
  const downloaded = vi.fn();
  const url = '/api/nodes/n1/versions';
  const all: NodeAction[] = ['read', 'history', 'restore', 'delete'];

  beforeEach(() => {
    [changed, confirm, openDialog, downloaded].forEach((mock) => mock.mockClear());
    confirm.mockResolvedValue(true);
  });

  let ref: { close: ReturnType<typeof vi.fn>; disableClose?: boolean };

  async function open(actions: NodeAction[] = all, versions = list()): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'u1' }) } },
        { provide: DIALOG_DATA, useValue: { nodeId: 'n1', name: 'a.txt', actions, changed } },
        { provide: DialogRef, useValue: (ref = { close: vi.fn() }) },
        { provide: Authors, useValue: { names: async () => names } },
        { provide: AppDialogs, useValue: { confirm, open: openDialog } },
        { provide: Downloads, useValue: { file: downloaded } },
        { provide: LiveAnnouncer, useValue: { announce: () => Promise.resolve() } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(VersionsPanel);
    document.body.appendChild(fixture.nativeElement);
    fixture.autoDetectChanges();
    await settle(fixture);
    backend.match(url).forEach((request) => request.flush(versions));
    await settle(fixture);
  }

  afterEach(() => (fixture.nativeElement as HTMLElement).remove());

  const rows = () => [...(fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('[data-testid="version"]')];
  const textOf = (row: HTMLElement) => row.textContent!.replace(/\s+/g, ' ');
  const button = (row: number, id: string) => rows()[row]?.querySelector<HTMLButtonElement>(`[data-testid="version-${id}"]`) ?? null;
  const offered = () => rows().map((row) => ['preview', 'download', 'restore', 'delete'].filter((id) => row.querySelector(`[data-testid="version-${id}"]`)));
  const alert = () => (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]')?.textContent?.trim() ?? '';
  const press = async (row: number, id: string) => {
    expect(button(row, id), `${id} of row ${row}`).not.toBeNull();
    button(row, id)!.click();
    await settle(fixture);
  };

  it('shows each Version with its dates, size, author and marks', async () => {
    await open();

    const [current, device, old] = rows().map(textOf);
    expect(rows()).toHaveLength(3);
    expect(current).toContain('Actual');
    expect(current).toContain('Restaurada de la Versión');
    expect(current).toContain('1,5 KB');
    expect(current).toContain('Ana');
    expect(device).toContain('Ana · Móvil de Ana');
    expect(device).not.toContain('Actual');
    expect(device).toContain('Modificado');
    expect(old).not.toContain('Modificado');
    expect(old).toContain('Autor desconocido');
  });

  it('offers restore and delete on the older ones only', async () => {
    await open();
    expect(offered()).toEqual([
      ['preview', 'download'],
      ['preview', 'download', 'restore', 'delete'],
      ['preview', 'download', 'restore', 'delete'],
    ]);
  });

  it.each([
    [['history', 'read'], []],
    [['history', 'restore'], ['restore']],
    [['history', 'delete'], ['delete']],
    [['delete'], []],
  ] as const)('with %j offers %j', async (actions, expected) => {
    await open([...actions]);
    expect(rows()).toHaveLength(3);
    expect(offered()[1].filter((id) => id === 'restore' || id === 'delete')).toEqual(expected);
  });

  it('restores a Version, reloads the list and tells what is behind', async () => {
    await open();
    await press(2, 'restore');
    const request = backend.expectOne(`${url}/v1/restore`);
    expect(request.request.method).toBe('POST');
    request.flush({ versionId: 'v4' });
    await settle(fixture);
    backend.expectOne(url).flush([version('v4', { isCurrent: true, restoredFromVersionId: 'v1' }), ...list().map((v) => ({ ...v, isCurrent: false }))]);
    await settle(fixture);

    expect(rows()).toHaveLength(4);
    expect(changed).toHaveBeenCalledOnce();
    expect(document.activeElement).toBe(rows()[0]);
  });

  it('deletes after confirming, never the current one, and keeps the focus in the list', async () => {
    await open();
    await press(1, 'delete');
    expect(confirm).toHaveBeenCalledOnce();
    const request = backend.expectOne(`${url}/v2`);
    expect([request.request.method, request.request.body]).toEqual(['DELETE', { confirm: true }]);
    request.flush(null);
    await settle(fixture);
    backend.expectOne(url).flush(list().filter((v) => v.id !== 'v2'));
    await settle(fixture);

    expect(rows()).toHaveLength(2);
    expect(changed).toHaveBeenCalledOnce();
    expect(document.activeElement).toBe(rows()[1]);
  });

  it('deletes nothing when the confirmation is cancelled', async () => {
    confirm.mockResolvedValue(false);
    await open();
    await press(1, 'delete');
    expect(confirm).toHaveBeenCalledOnce();
    backend.expectNone(`${url}/v2`);
  });

  it('says how much is missing when the Space is full, and changes nothing', async () => {
    await open();
    await press(2, 'restore');
    backend
      .expectOne(`${url}/v1/restore`)
      .flush({ code: 'quota_exceeded', scope: 'space', missingBytes: 2048 }, { status: 507, statusText: 'Insufficient Storage' });
    await settle(fixture);

    expect(alert()).toContain('No hay espacio en el Espacio: faltan 2 KB');
    expect(changed).not.toHaveBeenCalled();
    backend.expectNone(url);
  });

  it.each([
    ['version_already_current', 409, 'Esa versión ya es la actual'],
    ['node_in_trash', 409, 'papelera'],
    ['version_not_found', 404, 'Esa versión ya no existe'],
  ])('explains %s and reads the list again', async (code, status, message) => {
    await open();
    await press(2, 'restore');
    backend.expectOne(`${url}/v1/restore`).flush({ code }, { status, statusText: 'x' });
    await settle(fixture);
    backend.expectOne(url).flush(list());
    await settle(fixture);

    expect(alert()).toContain(message);
    expect(changed).toHaveBeenCalled();
  });

  it('downloads and previews the chosen Version', async () => {
    await open();
    await press(1, 'download');
    expect(downloaded).toHaveBeenCalledWith('n1', 'v2');

    await press(1, 'preview');
    await vi.waitFor(() => expect(openDialog).toHaveBeenCalled());
    expect(openDialog.mock.calls[0][1]).toEqual({
      labelledBy: 'preview-title',
      data: { id: 'n1', versioned: true, items: [{ id: 'n1', name: 'a.txt', versionId: 'v2' }] },
    });
  });

  it('cannot be closed while it is restoring', async () => {
    await open();
    await press(2, 'restore');
    const request = backend.expectOne(`${url}/v1/restore`);
    const close = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Cerrar')!;
    close.click();
    await settle(fixture);
    expect([ref.disableClose, ref.close.mock.calls.length]).toEqual([true, 0]);
    request.flush({ code: 'x' }, { status: 500, statusText: 'x' });
    await settle(fixture);
    expect(ref.disableClose).toBe(false);
  });
});
