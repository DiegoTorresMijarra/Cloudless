import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { AuthService } from '../../core/auth/auth.service';
import { AclEntry, NodeAcl, PermissionExplanation } from '../../shared/api/acl-api';
import { NodeAction } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle } from '../form-testing';
import { itemMenu } from './item-menu';
import { SharePanel, SharePanelData } from './share-panel';
import { folder } from './testing';

const ALL: NodeAction[] = ['read', 'write', 'delete', 'restore', 'move', 'history', 'share', 'admin', 'backup.manage', 'token.issue'];
const TEMPLATES = [
  { name: 'reader', actions: ['read', 'history'] },
  { name: 'editor', actions: ['read', 'write', 'delete', 'restore', 'move', 'history'] },
  { name: 'manager', actions: ALL },
];
const FAMILIA = { type: 'group', id: 'g1', name: 'Familia', displayName: null } as const;

const ace = (type: 'user' | 'group', id: string, name: string | null, allow: NodeAction[], deny: NodeAction[] = []): AclEntry => ({
  principal: { type, id, name },
  allow,
  deny,
});

const acl = (over: Partial<NodeAcl> = {}): NodeAcl => ({
  nodeId: 'n1',
  version: 3,
  inheritanceCut: false,
  entries: [],
  inherited: [],
  inheritanceStopsAt: null,
  ...over,
});

describe('item menu: Compartir', () => {
  it('is offered with «share» or «admin» only, and not without connection', () => {
    const item = folder('f1', 'Viajes');
    const has = (...actions: NodeAction[]) => itemMenu(item, new Set(actions)).some((i) => i.id === 'share');
    expect(has('read', 'share')).toBe(true);
    expect(has('read', 'admin')).toBe(true);
    expect(has('read', 'write')).toBe(false);
    expect(itemMenu(item, new Set<NodeAction>(['share']), false).find((i) => i.id === 'share')?.disabled).toBe(true);
  });
});

describe('share panel', () => {
  let fixture: ComponentFixture<SharePanel>;
  let http: HttpTestingController;
  let confirm: ReturnType<typeof vi.fn>;

  const el = () => fixture.nativeElement as HTMLElement;
  const $ = <T extends Element = HTMLElement>(selector: string) => el().querySelector<T & HTMLElement>(selector);
  const $$ = (selector: string) => [...el().querySelectorAll<HTMLElement>(selector)];
  const button = (name: string) => $$('button').find((b) => (b.getAttribute('aria-label') ?? b.textContent?.trim()) === name) as HTMLButtonElement;
  const box = (label: string) => $<HTMLInputElement>(`input[aria-label="${label}"]`)!;
  const click = async (element: HTMLElement) => {
    element.click();
    await settle(fixture);
  };

  let ref: { close: ReturnType<typeof vi.fn>; disableClose?: boolean };

  async function open(initial = acl(), over: Partial<SharePanelData> = {}): Promise<void> {
    confirm = vi.fn().mockResolvedValue(true);
    const data: SharePanelData = { nodeId: 'n1', name: 'Viajes', isFolder: true, isRoot: false, actions: new Set(ALL), ...over };
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
        { provide: DIALOG_DATA, useValue: data },
        { provide: DialogRef, useValue: (ref = { close: vi.fn() }) },
        { provide: AppDialogs, useValue: { confirm, open: vi.fn() } },
        { provide: LiveAnnouncer, useValue: { announce: vi.fn().mockResolvedValue(undefined) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(SharePanel);
    await settle(fixture);
    http.match('/api/acl/templates').forEach((r) => r.flush(TEMPLATES));
    http.match('/api/nodes/n1/acl').forEach((r) => r.flush(initial));
    await settle(fixture);
  }

  /** Types in the directory selector, waits the debounce and answers the search. */
  async function search(q: string, results: unknown[]): Promise<void> {
    vi.useFakeTimers();
    const input = $<HTMLInputElement>('[data-testid="principal-search"]')!;
    input.value = q;
    input.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(300);
    vi.useRealTimers();
    http.expectOne((r) => r.url === '/api/directory/principals' && r.params.get('q') === q).flush(results);
    await settle(fixture);
  }

  async function pick(name: string, result: unknown = FAMILIA): Promise<void> {
    await search(name, [result]);
    await click($('[data-testid="principal-option"]')!);
  }

  afterEach(() => {
    vi.useRealTimers();
    http.verify();
  });

  it('lists own ACEs and inherited ones read-only, hiding the name of an unreadable origin', async () => {
    await open(
      acl({
        entries: [ace('group', 'g1', 'Familia', ['read', 'history'])],
        inherited: [
          { nodeId: 'p1', name: 'Fotos', entries: [ace('user', 'u2', 'pablo', ['read'])] },
          { nodeId: null, name: null, entries: [ace('user', 'u3', 'ana', [], ['write'])] },
        ],
      }),
    );
    expect($$('[data-testid="ace"]').map((r) => r.textContent)).toEqual([expect.stringContaining('Familia')]);
    expect($$('[data-testid="ace"]')[0].textContent).toContain('Leer, Ver el historial');
    const inherited = $('[data-testid="inherited"]')!;
    expect(inherited.textContent).toContain('Heredado de Fotos');
    expect(inherited.textContent).toContain('Heredado de una carpeta que no puedes ver');
    expect(inherited.textContent).not.toContain('p1');
    expect(inherited.querySelectorAll('button')).toHaveLength(0);
  });

  it('searches from one character, 300 ms after typing, and drops the answer of an older search', async () => {
    await open();
    vi.useFakeTimers();
    const input = $<HTMLInputElement>('[data-testid="principal-search"]')!;
    const type = (value: string) => {
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    type('F');
    vi.advanceTimersByTime(299);
    http.expectNone((r) => r.url === '/api/directory/principals');
    vi.advanceTimersByTime(1);
    const first = http.expectOne((r) => r.params.get('q') === 'F');
    type('Fam');
    vi.advanceTimersByTime(300);
    vi.useRealTimers();
    http.expectOne((r) => r.params.get('q') === 'Fam').flush([FAMILIA]);
    await settle(fixture);
    first.flush([{ type: 'user', id: 'u9', name: 'fede', displayName: 'Fede' }]);
    await settle(fixture);
    expect($$('[data-testid="principal-option"]').map((o) => o.textContent)).toEqual([expect.stringContaining('Familia')]);
  });

  it('adds a group with the Lector template, sending If-Match, and reloads', async () => {
    await open();
    await pick('Fam');
    await click(button('Lector'));
    expect(box('Permitir: Leer').checked).toBe(true);
    expect(box('Permitir: Ver el historial').checked).toBe(true);
    expect(box('Permitir: Escribir').checked).toBe(false);
    await click(button('Guardar'));
    const put = http.expectOne('/api/nodes/n1/acl/entries/group/g1');
    expect(put.request.method).toBe('PUT');
    expect(put.request.headers.get('If-Match')).toBe('"3"');
    expect(put.request.body).toEqual({ allow: ['read', 'history'], deny: [] });
    put.flush({ version: 4 }, { status: 201, statusText: 'Created' });
    await settle(fixture);
    http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 4, entries: [ace('group', 'g1', 'Familia', ['read', 'history'])] }));
    await settle(fixture);
    expect($$('[data-testid="ace"]')).toHaveLength(1);
    expect($('[data-testid="ace-form"]')).toBeNull();
  });

  it('keeps what was being edited on 412, reloads and retries with the new version', async () => {
    await open();
    await pick('Fam');
    await click(box('Denegar: Borrar'));
    await click(button('Guardar'));
    http.expectOne('/api/nodes/n1/acl/entries/group/g1').flush({ code: 'acl_version_mismatch' }, { status: 412, statusText: 'Precondition Failed' });
    await settle(fixture);
    http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 7, entries: [ace('user', 'u2', 'pablo', ['read'])] }));
    await settle(fixture);
    expect($('[role="alert"]')!.textContent).toContain('Otra persona lo cambió; revisa los datos');
    expect(box('Denegar: Borrar').checked).toBe(true);
    expect($$('[data-testid="ace"]')).toHaveLength(1);
    await click(button('Guardar'));
    const retry = http.expectOne('/api/nodes/n1/acl/entries/group/g1');
    expect(retry.request.headers.get('If-Match')).toBe('"7"');
    retry.flush({ version: 8 });
    await settle(fixture);
    http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 8 }));
    await settle(fixture);
  });

  it.each([
    ['share_exceeds_own_permissions', 403, 'No puedes conceder ni quitar permisos que tú no tienes'],
    ['ace_affects_self', 403, 'No puedes cambiar tus propios permisos ni los de tus grupos'],
    ['principal_not_active', 409, 'La persona o el grupo no está activo'],
    ['acl_too_large', 409, 'La carpeta ya tiene el máximo de entradas de permisos'],
  ])('shows the message of %s and leaves the ACE as it was', async (code, status, message) => {
    await open(acl({ entries: [ace('group', 'g1', 'Familia', ['read'])] }));
    await click(button('Editar los permisos de Familia'));
    await click(box('Permitir: Escribir'));
    await click(button('Guardar'));
    http.expectOne('/api/nodes/n1/acl/entries/group/g1').flush({ code }, { status, statusText: 'x' });
    await settle(fixture);
    expect($('[role="alert"]')!.textContent).toContain(message);
    expect($$('[data-testid="ace"]')[0].textContent).not.toContain('Escribir');
    expect(box('Permitir: Escribir').checked).toBe(true);
  });

  it('allow and deny of an action exclude each other, and an empty ACE cannot be saved', async () => {
    await open();
    await pick('Fam');
    expect(button('Guardar').disabled).toBe(true);
    await click(box('Permitir: Leer'));
    await click(box('Denegar: Leer'));
    expect(box('Permitir: Leer').checked).toBe(false);
    expect(box('Denegar: Leer').checked).toBe(true);
  });

  it('warns about move with and without delete in a status region', async () => {
    await open();
    await pick('Fam');
    const warning = () => $('[data-testid="move-warning"]')!;
    expect(warning().getAttribute('role')).toBe('status');
    expect(warning().textContent!.trim()).toBe('');
    await click(button('Editor'));
    expect(warning().textContent).toContain('Quien pueda mover y borrar también podrá llevárselo a otro Espacio en el que pueda escribir');
    await click(box('Permitir: Borrar'));
    expect(warning().textContent).toContain('Podrá reorganizarlo dentro de este Espacio, pero no sacarlo a otro');
  });

  it('offers neither the own ACE nor actions the signed-in user does not have', async () => {
    await open(
      acl({ entries: [ace('user', 'me', 'pablo', ['read', 'share']), ace('user', 'u2', 'ana', ['read', 'write']), ace('user', 'u3', 'eva', ['read'])] }),
      { actions: new Set<NodeAction>(['read', 'share']) },
    );
    expect(button('Editar los permisos de pablo')).toBeUndefined();
    expect(button('Quitar el acceso de pablo')).toBeUndefined();
    expect(button('Editar los permisos de ana')).toBeUndefined();
    expect(button('Quitar el acceso de ana')).toBeUndefined();
    await click(button('Editar los permisos de eva'));
    expect(box('Permitir: Escribir').disabled).toBe(true);
    expect(box('Denegar: Escribir').disabled).toBe(true);
    expect(box('Permitir: Compartir').disabled).toBe(false);
    expect(button('Editor').disabled).toBe(true);
  });

  it('removes an ACE with If-Match after confirming', async () => {
    await open(acl({ entries: [ace('group', 'g1', 'Familia', ['read'])] }));
    await click(button('Quitar el acceso de Familia'));
    expect(confirm).toHaveBeenCalled();
    const del = http.expectOne('/api/nodes/n1/acl/entries/group/g1');
    expect(del.request.method).toBe('DELETE');
    expect(del.request.headers.get('If-Match')).toBe('"3"');
    del.flush({ version: 4 });
    await settle(fixture);
    http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 4 }));
    await settle(fixture);
    expect($$('[data-testid="ace"]')).toHaveLength(0);
  });

  it('asks before cutting the inheritance and sends If-Match', async () => {
    await open();
    await click($('[data-testid="inheritance-cut"]')!);
    expect(confirm).toHaveBeenCalled();
    const put = http.expectOne('/api/nodes/n1/acl/inheritance');
    expect(put.request.body).toEqual({ inherit: false });
    expect(put.request.headers.get('If-Match')).toBe('"3"');
    put.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 4, inheritanceCut: true, inheritanceStopsAt: 'n1' }));
    await settle(fixture);
    expect($<HTMLInputElement>('[data-testid="inheritance-cut"]')!.checked).toBe(true);
  });

  it('offers no inheritance switch on the root of a Space', async () => {
    await open(acl(), { isRoot: true });
    expect($('[data-testid="inheritance-cut"]')).toBeNull();
    expect($('[data-testid="principal-search"]')).not.toBeNull();
  });

  it('offers no inheritance switch on a file', async () => {
    await open(acl(), { isFolder: false });
    expect($('[data-testid="inheritance-cut"]')).toBeNull();
    expect($('[data-testid="principal-search"]')).not.toBeNull();
  });

  it('shows a failure to save next to the buttons of the form, as the only alert', async () => {
    await open();
    await pick('Fam');
    await click(box('Permitir: Leer'));
    await click(button('Guardar'));
    http.expectOne('/api/nodes/n1/acl/entries/group/g1').flush({ code: 'share_exceeds_own_permissions' }, { status: 403, statusText: 'x' });
    await settle(fixture);
    expect($$('[role="alert"]')).toHaveLength(1);
    expect($('[data-testid="ace-form"] [role="alert"]')).not.toBeNull();
  });

  it('keeps a failure to remove at the top and scrolls it into view', async () => {
    const scrolled: Element[] = [];
    const prototype = HTMLElement.prototype as { scrollIntoView: unknown };
    const original = prototype.scrollIntoView;
    prototype.scrollIntoView = function (this: HTMLElement) {
      scrolled.push(this);
    };
    try {
      await open(acl({ entries: [ace('group', 'g1', 'Familia', ['read'])] }));
      await click(button('Quitar el acceso de Familia'));
      http.expectOne('/api/nodes/n1/acl/entries/group/g1').flush({ code: 'acl_version_mismatch' }, { status: 412, statusText: 'x' });
      await settle(fixture);
      http.expectOne('/api/nodes/n1/acl').flush(acl({ version: 4 }));
      await settle(fixture);
      expect($$('[role="alert"]')).toHaveLength(1);
      expect(scrolled).toEqual([$('[role="alert"]')]);
    } finally {
      prototype.scrollIntoView = original;
    }
  });

  it('returns the focus to the search field when picking someone who cannot be edited', async () => {
    await open();
    await search('yo', [{ type: 'user', id: 'me', name: 'yo', displayName: 'Yo' }]);
    $('[data-testid="principal-option"]')!.focus();
    await click($('[data-testid="principal-option"]')!);
    expect(document.activeElement).toBe($('[data-testid="principal-search"]'));
  });

  it('returns the focus to the search field after picking in «¿Por qué?»', async () => {
    await open();
    await click($$('[role="tab"]')[1]);
    await search('Fam', [FAMILIA]);
    $('[data-testid="principal-option"]')!.focus();
    await click($('[data-testid="principal-option"]')!);
    http.expectOne((r) => r.url === '/api/nodes/n1/permissions').flush({ code: 'x' }, { status: 500, statusText: 'x' });
    await settle(fixture);
    expect(document.activeElement).toBe($('[data-testid="principal-search"]'));
  });

  it('moves the focus to the title of the form when one opens', async () => {
    await open();
    await pick('Fam');
    expect(document.activeElement).toBe($('.dc-form-heading'));
  });

  it('explains actions with their reason and the deciding folder, never an id', async () => {
    await open(acl({ entries: [ace('group', 'g1', 'Familia', ['read'])] }));
    await click($$('[role="tab"]')[1]);
    await search('pab', [{ type: 'user', id: 'u2', name: 'pablo', displayName: 'Pablo' }]);
    await click($('[data-testid="principal-option"]')!);
    const explanation: PermissionExplanation = {
      nodeId: 'n1',
      principal: { type: 'user', id: 'u2', name: 'pablo' },
      basis: 'acl',
      inheritanceCut: false,
      inheritanceCutAt: null,
      decidingNodeId: 'n1',
      decidedBy: 'groups',
      decidingEntries: [ace('group', 'g1', 'Familia', ['read'])],
      actions: [
        { action: 'read', allowed: true, reason: 'allowed_by_ace' },
        { action: 'write', allowed: false, reason: 'not_granted_by_ace' },
      ],
    };
    http.expectOne((r) => r.url === '/api/nodes/n1/permissions' && r.params.get('principalId') === 'u2').flush(explanation);
    await settle(fixture);
    const rows = $$('[data-testid="explain-action"]').map((r) => r.textContent!.replace(/\s+/g, ' ').trim());
    expect(rows).toEqual(['Leer: permitido (lo concede una ACE)', 'Escribir: no permitido (no lo concede la ACE)']);
    const result = $('[data-testid="explanation"]')!.textContent!;
    expect(result).toContain('Decide: Viajes');
    expect(result).toContain('Familia');
    expect(result).not.toContain('n1');
  });

  it('cannot be closed while it is writing', async () => {
    await open();
    await click($('[data-testid="inheritance-cut"]')!);
    const put = http.expectOne('/api/nodes/n1/acl/inheritance');
    const close = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Cerrar')!;
    await click(close);
    expect([ref.disableClose, ref.close.mock.calls.length]).toEqual([true, 0]);
    put.flush(null, { status: 500, statusText: 'x' });
    await settle(fixture);
    expect(ref.disableClose).toBe(false);
  });
});
