import { AuthService } from '../../core/auth/auth.service';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { NoticeService } from '../../core/notice/notice.service';
import { NodeChild } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { FolderPickerData } from '../../shared/ui/folder-picker';
import { NodeOperations } from './node-operations';
import { file, folder } from './testing';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('node operations (issue 0155)', () => {
  let backend: HttpTestingController;
  let operations: NodeOperations;
  let confirm: ReturnType<typeof vi.fn<AppDialogs['confirm']>>;
  let openDialog: ReturnType<typeof vi.fn>;

  const source = { folderId: 'docs', spaceId: 's1' };
  const same = { nodeId: 'archive', name: 'Archivo', spaceId: 's1' };
  const other = { nodeId: 'photos', name: 'Fotos familia', spaceId: 's2' };

  let person: string | null;

  beforeEach(() => (person = 'u1'));
  beforeEach(() => {
    confirm = vi.fn<AppDialogs['confirm']>().mockResolvedValue(true);
    openDialog = vi.fn().mockResolvedValue(undefined);
    TestBed.configureTestingModule({ providers: [{ provide: AuthService, useValue: { user: () => (person ? { id: person } : null) } }, provideHttpClient(), provideHttpClientTesting()] });
    const dialogs = TestBed.inject(AppDialogs);
    dialogs.confirm = confirm;
    dialogs.open = openDialog as unknown as AppDialogs['open'];
    backend = TestBed.inject(HttpTestingController);
    operations = TestBed.inject(NodeOperations);
  });

  const message = () => TestBed.inject(NoticeService).message();
  const patch = (id: string): TestRequest => backend.expectOne((r) => r.method === 'PATCH' && r.url === `/api/nodes/${id}`);
  const noContent = { status: 204, statusText: 'No Content' };
  const problem = (req: TestRequest, status: number, body: object) => req.flush(body, { status, statusText: 'x' });

  describe('move', () => {
    it('moves within the Space without asking, and says where it went', async () => {
      const done = operations.move([file('a', 'a.txt')], source, same);
      await tick();
      const req = patch('a');
      expect(req.request.body).toEqual({ parentId: 'archive' });
      req.flush(null, noContent);
      expect(await done).toBe(true);
      expect(confirm).not.toHaveBeenCalled();
      expect(message()).toBe('Se ha movido «a.txt» a «Archivo»');
    });

    it('warns before moving to another Space, and sends nothing if the warning is refused', async () => {
      confirm.mockResolvedValue(false);
      expect(await operations.move([folder('v', 'Viajes')], source, other)).toBe(false);
      expect(confirm.mock.calls[0][0].message).toBe(
        'Se moverá a otro Espacio: cambian su cuota, su política de versionado y quién tiene acceso',
      );
      backend.verify();
    });

    it('shows the affected Versions and trashed elements, and resends with confirm', async () => {
      const done = operations.move([folder('v', 'Viajes')], source, other);
      await tick();
      problem(patch('v'), 409, { code: 'confirmation_required', affectedVersions: 3, affectedTrashedNodes: 2 });
      await tick();
      expect(confirm.mock.calls[1][0]).toMatchObject({
        message: 'Afecta a 3 Versiones anteriores y a 2 elementos de la papelera.',
        confirmLabel: 'Mover igualmente',
      });
      const again = patch('v');
      expect(again.request.body).toEqual({ parentId: 'photos', confirm: true });
      again.flush(null, noContent);
      expect(await done).toBe(true);
      expect(message()).toBe('Se ha movido «Viajes» a «Fotos familia»');
    });

    it('leaves it where it was when the confirmation is refused', async () => {
      confirm.mockResolvedValueOnce(true).mockResolvedValueOnce(false);
      const done = operations.move([folder('v', 'Viajes')], source, other);
      await tick();
      problem(patch('v'), 409, { code: 'confirmation_required', affectedVersions: 1 });
      await done;
      expect(confirm.mock.calls[1][0].message).toBe('Afecta a 1 Versión anterior.');
      backend.verify();
    });

    it.each([
      [507, { code: 'quota_exceeded', scope: 'space', requiredBytes: 3072, availableBytes: 1024 }, 'No cabe en el Espacio destino: faltan 2 KB'],
      [409, { code: 'device_root_cross_space_move' }, 'Las carpetas de Dispositivo no se pueden mover a otro Espacio, ni se puede mover nada desde otro Espacio a una de ellas'],
      [409, { code: 'move_too_large' }, 'Hay demasiados elementos para moverlos de una vez; muévelos por partes'],
      [409, { code: 'purge_in_progress' }, 'Se está purgando; inténtalo cuando termine'],
      [403, { code: 'move_requires_superadmin' }, 'Solo el superadmin puede mover este contenido a ese Espacio'],
      [403, { code: 'node_action_denied' }, 'No tienes permiso para sacar este contenido de su Espacio'],
      [409, { code: 'name_conflict' }, 'Ya existe un elemento con ese nombre'],
      [409, { code: 'node_in_trash' }, 'Ese elemento está en la papelera'],
      [409, { code: 'invalid_move' }, 'No se puede mover una carpeta dentro de sí misma'],
      [404, { code: 'node_not_found' }, 'No existe o no tienes acceso'],
    ])('explains a %i %j to another Space', async (status, body, expected) => {
      const done = operations.move([folder('v', 'Viajes')], source, other);
      await tick();
      problem(patch('v'), status, body);
      expect(await done).toBe(true);
      expect(message()).toBe(expected);
    });

    it('uses the common denial text within the same Space', async () => {
      const done = operations.move([file('a', 'a.txt')], source, same);
      await tick();
      problem(patch('a'), 403, { code: 'node_action_denied' });
      await done;
      expect(message()).toBe('No tienes permiso para hacer esto');
    });

    it('moves several one by one and shows the result of each', async () => {
      const done = operations.move([file('a', 'a.txt'), file('b', 'b.txt')], source, same);
      await tick();
      problem(patch('a'), 409, { code: 'name_conflict' });
      await tick();
      patch('b').flush(null, noContent);
      await done;
      expect(openDialog.mock.calls[0][1].data.results).toEqual([
        { name: 'a.txt', ok: false, message: 'Ya existe un elemento con ese nombre' },
        { name: 'b.txt', ok: true, message: 'Movido' },
      ]);
    });
  });

  describe('destinations offered', () => {
    async function pickerFor(items: NodeChild[], actions: string[][]): Promise<FolderPickerData> {
      const done = operations.moveWithPicker(items, source);
      await tick();
      items.forEach((item, i) => backend.expectOne(`/api/nodes/${item.id}/permissions/mine`).flush({ actions: actions[i] }));
      await done;
      return openDialog.mock.calls[0][1].data as FolderPickerData;
    }

    it('offers other Spaces when the element can be deleted, without their Device folders', async () => {
      const data = await pickerFor([folder('v')], [['move', 'delete']]);
      const offers = data.offers!;
      expect(offers({ nodeId: 'x', spaceId: 's2', kind: 'folder' })).toBe(true);
      expect(offers({ nodeId: 'x', spaceId: 's2', kind: 'deviceroot' })).toBe(false);
      expect(offers({ nodeId: 'x', spaceId: 's1', kind: 'deviceroot' })).toBe(true);
      expect(offers({ nodeId: 'v', spaceId: 's1', kind: 'folder' })).toBe(false);
      expect(data.disabledId).toBe('docs');
    });

    it('offers only the same Space when any element cannot be deleted (Q87)', async () => {
      const data = await pickerFor([folder('v'), file('a')], [['move', 'delete'], ['move']]);
      expect(data.offers!({ nodeId: 'x', spaceId: 's2', kind: 'folder' })).toBe(false);
      expect(data.offers!({ nodeId: 'x', spaceId: 's1', kind: 'folder' })).toBe(true);
    });
  });

  describe('create and rename', () => {
    const save = () => openDialog.mock.calls[0][1].data.save as (name: string) => Promise<string | null>;

    it('creates the folder, keeping the dialog open on a name error', async () => {
      openDialog.mockResolvedValue(true);
      const done = operations.createFolder('docs');
      const first = save()('Facturas');
      const req = backend.expectOne('/api/nodes/docs/folders');
      expect(req.request.body).toEqual({ name: 'Facturas' });
      problem(req, 409, { code: 'name_conflict' });
      expect(await first).toBe('Ya existe un elemento con ese nombre');

      const second = save()('a/b');
      problem(backend.expectOne('/api/nodes/docs/folders'), 400, { code: 'invalid_name' });
      expect(await second).toBe('El nombre no es válido: de 1 a 255 caracteres, sin «/»');

      const third = save()('Facturas 2');
      backend.expectOne('/api/nodes/docs/folders').flush({}, { status: 201, statusText: 'Created' });
      expect(await third).toBeNull();
      expect(await done).toBe(true);
      expect(message()).toBe('Carpeta «Facturas 2» creada');
    });

    it('renames, and reports other errors outside the dialog', async () => {
      const done = operations.rename(file('a', 'a.txt'));
      expect(openDialog.mock.calls[0][1].data.initial).toBe('a.txt');
      const first = save()('b.txt');
      const req = patch('a');
      expect(req.request.body).toEqual({ name: 'b.txt' });
      problem(req, 409, { code: 'root_node_immutable' });
      expect(await first).toBeNull();
      expect(message()).toBe('La carpeta raíz de un Espacio no se puede cambiar');
      await done;
    });

    it('does nothing when the dialog is closed', async () => {
      expect(await operations.rename(file('a'))).toBe(false);
    });
  });

  describe('trash', () => {
    it('asks first, then sends each element and reports each result', async () => {
      const done = operations.trash([file('a', 'a.txt'), file('b', 'b.txt')]);
      await tick();
      expect(confirm.mock.calls[0][0].confirmLabel).toBe('Enviar a la papelera');
      backend.expectOne((r) => r.method === 'DELETE' && r.url === '/api/nodes/a').flush({ trashRootId: 'a', nodeCount: 1 });
      await tick();
      problem(backend.expectOne('/api/nodes/b'), 409, { code: 'node_in_trash' });
      expect(await done).toBe(true);
      expect(openDialog.mock.calls[0][1].data.results).toEqual([
        { name: 'a.txt', ok: true, message: 'En la papelera' },
        { name: 'b.txt', ok: false, message: 'Ese elemento está en la papelera' },
      ]);
    });

    it('sends nothing when refused', async () => {
      confirm.mockResolvedValue(false);
      expect(await operations.trash([file('a')])).toBe(false);
      backend.verify();
    });
  });

  describe('left behind (final review of E5)', () => {
    it('sends nothing more, and reports nothing, once the Session has ended', async () => {
      const done = operations.trash([file('a', 'a.txt'), file('b', 'b.txt')]);
      await tick();
      const first = backend.expectOne('/api/nodes/a');
      person = null;
      first.flush({ trashRootId: 'a', nodeCount: 1 });
      await tick();
      backend.expectNone('/api/nodes/b');
      expect(await done).toBe(false);
      expect(openDialog).not.toHaveBeenCalled();
      expect(message()).toBeNull();
    });

    it('stops a move too', async () => {
      const done = operations.move([file('a', 'a.txt'), file('b', 'b.txt')], source, same);
      await tick();
      const first = patch('a');
      person = 'u2';
      first.flush(null, noContent);
      await tick();
      backend.expectNone('/api/nodes/b');
      expect(await done).toBe(false);
      expect(openDialog).not.toHaveBeenCalled();
    });

    it('does not open the folder picker on another folder', async () => {
      let here = true;
      const done = operations.moveWithPicker([file('a')], source, () => here);
      await tick();
      here = false;
      backend.expectOne('/api/nodes/a/permissions/mine').flush({ actions: ['move', 'delete'] });
      expect(await done).toBe(false);
      expect(openDialog).not.toHaveBeenCalled();
    });
  });
});
