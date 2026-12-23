import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, type } from '../form-testing';
import { itemMenu } from './item-menu';
import { folder } from './testing';
import { VersioningPanel } from './versioning-panel';

const url = '/api/nodes/sub/versioning';
const ten = { enabled: true, maxVersions: 10, maxAgeDays: 90 };
const three = { enabled: true, maxVersions: 3, maxAgeDays: null };
const path = [{ id: 'root', name: 'Lucía' }, { id: 'docs', name: 'Docs' }, { id: 'sub', name: 'Sub' }];

describe('VersioningPanel', () => {
  let fixture: ComponentFixture<VersioningPanel>;
  let backend: HttpTestingController;
  let confirm: ReturnType<typeof vi.fn>;
  let ref: { close: ReturnType<typeof vi.fn>; disableClose?: boolean };

  async function open(answer: object = { override: null, effective: three, inheritedFromNodeId: 'docs' }) {
    confirm = vi.fn(async () => true);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: DIALOG_DATA, useValue: { nodeId: 'sub', name: 'Sub', path } },
        { provide: DialogRef, useValue: (ref = { close: vi.fn() }) },
        { provide: AppDialogs, useValue: { confirm, sendWithConfirmation: AppDialogs.prototype.sendWithConfirmation } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(VersioningPanel);
    fixture.detectChanges();
    backend.expectOne(url).flush(answer);
    await settle(fixture);
  }

  afterEach(() => backend.verify());

  const host = () => fixture.nativeElement as HTMLElement;
  const text = (testid: string) => host().querySelector(`[data-testid="${testid}"]`)?.textContent?.trim();
  const button = (name: string) => Array.from(host().querySelectorAll('button')).find((b) => b.textContent?.trim() === name);
  const click = async (name: string) => {
    button(name)!.click();
    await settle(fixture);
  };
  const conflict = { status: 409, statusText: 'Conflict' };

  it('cannot be closed while it is being saved', async () => {
    await open();
    await click('Guardar la política propia');
    const request = backend.expectOne((r) => r.method === 'PUT');
    await click('Cerrar');
    expect([ref.disableClose, ref.close.mock.calls.length]).toEqual([true, 0]);
    request.flush(null, { status: 500, statusText: 'x' });
    await settle(fixture);
    expect(ref.disableClose).toBe(false);
  });

  it('tells the effective policy, its origin and that there is no own one', async () => {
    await open();
    expect(text('effective')).toContain('3 Versiones');
    expect(text('origin')).toBe('Heredada de «Docs»');
    expect(text('own')).toBe('Esta carpeta no tiene política propia');
    expect(button('Quitar la política propia')).toBeUndefined();
  });

  it('asks before keeping less history and sends again with confirm', async () => {
    await open({ override: null, effective: ten, inheritedFromNodeId: null });
    type(fixture, '#folder-max-versions', '2');
    await click('Guardar la política propia');
    const first = backend.expectOne((r) => r.method === 'PUT');
    expect(first.request.body).toEqual({ enabled: true, maxVersions: 2, maxAgeDays: 90, confirm: false });
    first.flush({ code: 'confirmation_required', affectedVersions: 12 }, conflict);
    await settle(fixture);
    expect(confirm.mock.calls[0][0].message).toBe('Se eliminarán 12 Versiones en la próxima pasada');
    const again = backend.expectOne((r) => r.method === 'PUT');
    expect(again.request.body.confirm).toBe(true);
    again.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    backend.expectOne(url).flush({ override: { ...ten, maxVersions: 2 }, effective: { ...ten, maxVersions: 2 }, inheritedFromNodeId: 'sub' });
    await settle(fixture);
    expect(text('origin')).toBe('Propia de esta carpeta');
    expect(host().querySelector('[role="status"]')?.textContent).toContain('Política guardada');
  });

  it('saves nothing and keeps the form when the confirmation is cancelled', async () => {
    await open();
    confirm.mockResolvedValue(false);
    type(fixture, '#folder-max-versions', '1');
    await click('Guardar la política propia');
    backend.expectOne((r) => r.method === 'PUT').flush({ code: 'confirmation_required', affectedVersions: 1 }, conflict);
    await settle(fixture);
    expect(host().querySelector<HTMLInputElement>('#folder-max-versions')!.value).toBe('1');
    expect(host().querySelector('[role="status"]')?.textContent?.trim()).toBe('');
  });

  it('removes the override as its own action', async () => {
    await open({ override: three, effective: three, inheritedFromNodeId: 'sub' });
    await click('Quitar la política propia');
    const request = backend.expectOne((r) => r.method === 'DELETE');
    expect(request.request.body).toEqual({ confirm: false });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    backend.expectOne(url).flush({ override: null, effective: ten, inheritedFromNodeId: null });
    await settle(fixture);
    expect(button('Quitar la política propia')).toBeUndefined();
    expect(text('origin')).toBe('Heredada del Espacio');
  });

  it('shows the range and the message of invalid_policy when forced', async () => {
    await open();
    type(fixture, '#folder-max-versions', '5000');
    await settle(fixture);
    expect(text('folder-max-versions-hint')).toContain('Fuera del intervalo: de 1 a 1000');
    expect(host().querySelector('#folder-max-versions')!.getAttribute('aria-invalid')).toBe('true');
    await click('Guardar la política propia');
    backend.expectOne((r) => r.method === 'PUT').flush({ code: 'invalid_policy' }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
    expect(host().querySelector('[role="alert"]')?.textContent).toContain('La política no es válida');
  });
});

describe('itemMenu: Política de versionado', () => {
  it('is offered for a folder with admin only', () => {
    const ids = (kind: 'folder' | 'file', actions: ('read' | 'write' | 'admin')[]) =>
      itemMenu({ ...folder('f'), kind }, new Set(actions)).map((item) => item.id);
    expect(ids('folder', ['read', 'admin'])).toContain('versioning');
    expect(ids('folder', ['read', 'write'])).not.toContain('versioning');
    expect(ids('file', ['read', 'admin'])).not.toContain('versioning');
  });
});
