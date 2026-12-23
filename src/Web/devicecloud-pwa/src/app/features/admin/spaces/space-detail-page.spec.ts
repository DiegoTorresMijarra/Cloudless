import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { SpaceDetail } from '../../../shared/api/space-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, type } from '../../form-testing';
import { SPACE_DELETION_POLL, SpaceDetailPage } from './space-detail-page';
import { marta, root, space, users } from './space-testing';

const conflict = { status: 409, statusText: 'Conflict' };

describe('SpaceDetailPage (/admin/spaces/:id)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let dialogs: { open: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  const user = signal<Me | null>(root);

  async function open(target: SpaceDetail = space(), me: Me = root, listed = users) {
    user.set(me);
    dialogs = { open: vi.fn(async () => true), confirm: vi.fn(async () => true), sendWithConfirmation: AppDialogs.prototype.sendWithConfirmation } as typeof dialogs;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/spaces/:id', component: SpaceDetailPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user } },
        { provide: AppDialogs, useValue: dialogs },
        { provide: SPACE_DELETION_POLL, useValue: { ms: 1, attempts: 2 } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create(`/admin/spaces/${target.id}`);
    backend.expectOne('/api/admin/users').flush(listed);
    backend.expectOne('/api/spaces/sp1').flush(target);
    await settle(harness.fixture);
  }

  afterEach(() => backend.verify());

  const page = () => harness.routeNativeElement as HTMLElement;
  const button = (name: string) => Array.from(page().querySelectorAll('button')).find((b) => b.textContent?.trim() === name);
  const alert = () => page().querySelector('[role="alert"]')?.textContent ?? '';
  const choose = (id: string, value: string) => {
    const select = page().querySelector<HTMLSelectElement>(id)!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
  };
  const click = async (name: string) => {
    button(name)!.click();
    await settle(harness.fixture);
  };
  const reload = async (over: Partial<SpaceDetail> = {}) => {
    backend.expectOne('/api/spaces/sp1').flush(space(over));
    await settle(harness.fixture);
  };
  const wait = () => new Promise((resolve) => setTimeout(resolve, 10));

  it('renames the Space', async () => {
    await open();
    type(harness.fixture, '#space-name', ' Fotos ');
    await click('Cambiar el nombre');
    const request = backend.expectOne((r) => r.method === 'PATCH');
    expect(request.request.body).toEqual({ name: 'Fotos' });
    request.flush(null);
    await settle(harness.fixture);
    await reload({ name: 'Fotos' });
    expect(page().querySelector('h1')?.textContent).toContain('Fotos');
  });

  it('keeps the exact bytes of a quota that is not touched and converts an edited one', async () => {
    await open(space({ usage: { usedBytes: 0, quotaBytes: 1_234_567_890, percent: 0, reservedBytes: 0 } }));
    expect(page().querySelector<HTMLInputElement>('#space-quota')?.value).toBe('1,15');
    await click('Guardar la cuota');
    const same = backend.expectOne('/api/spaces/sp1/quota');
    expect(same.request.body).toEqual({ quotaBytes: 1_234_567_890 });
    same.flush(null);
    await settle(harness.fixture);
    await reload();
    type(harness.fixture, '#space-quota', '');
    await click('Guardar la cuota');
    const none = backend.expectOne('/api/spaces/sp1/quota');
    expect(none.request.body).toEqual({ quotaBytes: null });
    none.flush(null);
    await settle(harness.fixture);
    await reload();
  });

  it('changes the owner after checking that it is still the one shown', async () => {
    await open();
    choose('#space-owner', 'u2');
    await click('Cambiar el propietario');
    await reload();
    const request = backend.expectOne('/api/spaces/sp1/owner');
    expect(request.request.body).toEqual({ ownerUserId: 'u2' });
    request.flush(null);
    await settle(harness.fixture);
    await reload({ ownerUserId: 'u2' });
    expect(page().querySelector('[data-testid="space-owner"]')?.textContent).toContain('Pablo Gil');
  });

  it('does not overwrite an owner changed meanwhile: reloads and says so', async () => {
    await open();
    choose('#space-owner', 'u2');
    await click('Cambiar el propietario');
    await reload({ ownerUserId: 's1' });
    expect(alert()).toContain('El propietario del Espacio ha cambiado mientras tanto');
    expect(page().querySelector('[data-testid="space-owner"]')?.textContent).toContain('Root');
  });

  it.each([
    ['space_owner_changed', 409, 'El propietario del Espacio ha cambiado mientras tanto', true],
    ['cannot_take_ownership', 403, 'No puedes nombrarte propietario', false],
    ['owner_change_requires_superadmin', 403, 'Solo un superadmin puede dar este Espacio a esa persona', false],
    ['personal_space_owner_fixed', 409, 'El propietario de un Espacio personal no se puede cambiar', false],
  ])('shows the message of %s', async (code, status, message, reloads) => {
    await open(space({ ownerUserId: 'u2' }), marta, [users[1]]);
    choose('#space-owner', 'a1');
    await click('Cambiar el propietario');
    await reload({ ownerUserId: 'u2' });
    backend.expectOne('/api/spaces/sp1/owner').flush({ code }, { status, statusText: 'x' });
    await settle(harness.fixture);
    if (reloads) await reload({ ownerUserId: 'u1' });
    expect(alert()).toContain(message);
  });

  it('does not offer to change the owner of a personal Space, nor to delete the one of an active user', async () => {
    await open(space({ kind: 'personal' }));
    expect(button('Cambiar el propietario')).toBeUndefined();
    expect(button('Eliminar el Espacio…')).toBeUndefined();
    expect(button('Guardar la cuota')).toBeDefined();
  });

  it('lets only the superadmin delete the personal Space of a deactivated user', async () => {
    await open(space({ kind: 'personal', ownerUserId: 'u3', ownerInactiveSince: '2026-12-01T00:00:00Z' }), marta, [users[2]]);
    expect(button('Eliminar el Espacio…')).toBeUndefined();
  });

  it('shows «Eliminándose» after the deletion and follows it until the Space is gone', async () => {
    await open();
    await click('Eliminar el Espacio…');
    expect(dialogs.open).toHaveBeenCalled();
    await reload({ state: 'deleting' });
    expect(page().textContent).toContain('Eliminándose');
    expect(button('Guardar la cuota')).toBeUndefined();
    await wait();
    backend.expectOne('/api/spaces/sp1').flush({ code: 'space_not_found' }, { status: 404, statusText: 'x' });
    await settle(harness.fixture);
    expect(page().textContent).toContain('El Espacio se ha eliminado');
    await wait();
  });

  it('stops asking after its attempts and offers to check again', async () => {
    await open(space({ state: 'deleting' }));
    for (let i = 0; i < 2; i++) {
      await wait();
      await reload({ state: 'deleting' });
    }
    await wait();
    backend.expectNone('/api/spaces/sp1');
    expect(button('Comprobar otra vez')).toBeDefined();
  });

  it('stops asking when the page is left', async () => {
    await open(space({ state: 'deleting' }));
    await harness.navigateByUrl('/other');
    await wait();
    backend.expectNone('/api/spaces/sp1');
  });

  it('writes the ranges as «de 1 a N»', async () => {
    await open();
    const hint = (id: string) => page().querySelector(id)?.textContent?.trim();
    expect(hint('#space-trash-hint')).toBe('De 1 a 3650 días antes de borrar definitivamente.');
    expect(hint('#space-max-versions-hint')).toBe('De 1 a 1000; vacío, sin límite');
  });

  it('saves the trash days, and says the range of invalid_trash_days', async () => {
    await open();
    expect(page().querySelector<HTMLInputElement>('#space-trash-days')?.value).toBe('30');
    type(harness.fixture, '#space-trash-days', '5000');
    await click('Guardar los días de papelera');
    const request = backend.expectOne((r) => r.method === 'PATCH');
    expect(request.request.body).toEqual({ trashDays: 5000 });
    request.flush({ code: 'invalid_trash_days' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    expect(alert()).toContain('van de 1 a 3650');
  });

  it('saves the versioning only once the loss of history is confirmed', async () => {
    await open();
    type(harness.fixture, '#space-max-versions', '2');
    await click('Guardar el versionado');
    const first = backend.expectOne('/api/spaces/sp1/versioning');
    expect(first.request.body).toEqual({ enabled: true, maxVersions: 2, maxAgeDays: null, confirm: false });
    first.flush({ code: 'confirmation_required', affectedVersions: 7 }, conflict);
    await settle(harness.fixture);
    expect(dialogs.confirm.mock.calls[0][0].message).toBe('Se eliminarán 7 Versiones en la próxima pasada');
    const again = backend.expectOne('/api/spaces/sp1/versioning');
    expect(again.request.body.confirm).toBe(true);
    again.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await reload({ versioning: { enabled: true, maxVersions: 2, maxAgeDays: null } });
    expect(page().textContent).toContain('Versionado guardado');
  });

  it('asks nothing about a Space that is no longer on screen', async () => {
    await open();
    type(harness.fixture, '#space-max-versions', '2');
    await click('Guardar el versionado');
    const first = backend.expectOne('/api/spaces/sp1/versioning');
    await harness.navigateByUrl('/other');
    first.flush({ code: 'confirmation_required', affectedVersions: 7 }, conflict);
    await settle(harness.fixture);
    expect(dialogs.confirm).not.toHaveBeenCalled();
    backend.expectNone('/api/spaces/sp1/versioning');
  });
});
