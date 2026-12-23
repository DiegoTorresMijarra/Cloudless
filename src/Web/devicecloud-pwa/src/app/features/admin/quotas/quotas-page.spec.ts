import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle } from '../../form-testing';
import { GB, marta, reservation, root, space, storage, user } from './quota-testing';
import { QuotasPage } from './quotas-page';

const RESERVATIONS = '/api/admin/backup/active-reservations';

describe('QuotasPage (/admin/quotas)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  let dialogs: { open: ReturnType<typeof vi.fn> };
  const me = signal<Me | null>(root);

  const spaces = [
    space('sp1', 'Fotos familia', 12 * GB, 50 * GB, 3 * GB),
    space('sp2', 'Casi llena', 8 * GB, 10 * GB),
    space('sp3', 'Llena', 10 * GB, 10 * GB),
    space('sp4', 'Libre', GB, null),
    space('sp5', 'A cero', 0, 0),
  ];

  async function open(who: Me = root, held = [reservation()]) {
    me.set(who);
    dialogs = { open: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/quotas', component: QuotasPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: me } },
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/admin/quotas');
    await settle(harness.fixture);
    backend.match('/api/spaces').forEach((r) => r.flush(spaces));
    if (who.role === 'superadmin') backend.match(RESERVATIONS).forEach((r) => r.flush(answer(held)));
    await settle(harness.fixture);
  }

  afterEach(() => backend.verify());

  const answer = (items: ReturnType<typeof reservation>[]) => ({ items, totals: { remainingBytes: items.reduce((sum, i) => sum + i.remainingBytes, 0) } });
  const page = () => harness.routeNativeElement as HTMLElement;
  const rows = () => Array.from(page().querySelectorAll<HTMLElement>('[data-testid="quota-row"]'));
  const row = (name: string) => rows().find((r) => r.querySelector('h2')?.textContent?.includes(name));
  const content = (element: Element | null | undefined) => element?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const runs = () => Array.from(page().querySelectorAll<HTMLElement>('[data-testid="reservation"]'));
  const section = () => page().querySelector<HTMLElement>('[data-testid="reservations"]');
  const buttonIn = (scope: Element | null | undefined, name: string) =>
    Array.from(scope?.querySelectorAll('button') ?? []).find((b) => b.textContent?.trim() === name);
  const click = async (button: HTMLButtonElement | undefined) => {
    expect(button).toBeDefined();
    button!.click();
    await settle(harness.fixture);
  };
  const choose = async (id: string, value: string) => {
    const select = page().querySelector<HTMLSelectElement>(id)!;
    expect(select).not.toBeNull();
    select.value = value;
    select.dispatchEvent(new Event('change'));
    await settle(harness.fixture);
  };
  const userTab = async (users = [user('u1', 'lucia', 'Lucía García'), user('u2', 'pablo', 'Pablo Gil')]) => {
    await click(Array.from(page().querySelectorAll<HTMLButtonElement>('[role="tab"]')).find((t) => t.textContent?.trim() === 'Usuarios'));
    backend.expectOne('/api/admin/users').flush(users);
    await settle(harness.fixture);
    if (me()?.role === 'superadmin') backend.match(RESERVATIONS).forEach((r) => r.flush(answer([])));
    await settle(harness.fixture);
  };
  const storageRequests = () => backend.match((r) => r.url.endsWith('/storage'));

  it('shows used, reserved, quota and percentage of each Space, with the warnings in words', async () => {
    await open();
    expect(content(row('Fotos familia'))).toContain('Usado: 12 GB');
    expect(content(row('Fotos familia'))).toContain('Reservado: 3 GB');
    expect(content(row('Fotos familia'))).toContain('Cuota: 50 GB');
    expect(content(row('Fotos familia'))).toContain('24 % usado (30 % con lo reservado)');
    expect(row('Fotos familia')?.querySelector('progress')?.getAttribute('aria-label')).toBe('Fotos familia: 24 % de la cuota usado');
    expect(content(row('Casi llena'))).toContain('Cerca del límite');
    expect(row('Casi llena')?.querySelector('progress')?.getAttribute('aria-label')).toBe('Casi llena: 80 % de la cuota usado. Cerca del límite');
    expect(content(row('Llena'))).toContain('Cuota completa');
    expect(content(row('Libre'))).toContain('Cuota: sin límite');
    expect(content(row('Libre'))).not.toContain('%');
    expect(row('Libre')?.querySelector('progress')).toBeNull();
    expect(content(row('A cero'))).toContain('0 % usado');
    expect(content(page())).not.toMatch(/NaN|Infinity/);
  });

  it('does not show the reservations to an admin, nor ask for them', async () => {
    await open(marta);
    expect(rows().length).toBe(5);
    expect(section()).toBeNull();
    backend.expectNone((r) => r.url === RESERVATIONS);
  });

  it('shows the superadmin the Runs that hold quota and their total; an orphan reservation has no action', async () => {
    await open(root, [reservation(), reservation({ runId: 'r2', runState: 'orphan', jobName: null, deviceName: null, userName: null, remainingBytes: GB })]);
    expect(content(section())).toContain('Total retenido: 4 GB');
    expect(runs().length).toBe(2);
    expect(content(runs()[0])).toContain('Pixel de Lucía');
    expect(buttonIn(runs()[0], 'Cancelar Ejecución')).toBeDefined();
    expect(content(runs()[1])).toContain('sin Ejecución');
    expect(runs()[1].querySelector('button')).toBeNull();
  });

  it('asks for the reservations of the chosen Space, and of the chosen user in the other tab', async () => {
    await open();
    await choose('#reservations-space', 'sp1');
    const bySpace = backend.expectOne((r) => r.url === RESERVATIONS);
    expect(bySpace.request.params.toString()).toBe('spaceId=sp1');
    bySpace.flush(answer([]));
    await settle(harness.fixture);
    expect(content(section())).toContain('Ninguna Ejecución retiene cuota');

    await userTab();
    storageRequests().forEach((r) => r.flush(storage('u1', 0, null)));
    await choose('#reservations-user', 'u1');
    const byUser = backend.expectOne((r) => r.url === RESERVATIONS);
    expect(byUser.request.params.toString()).toBe('userId=u1');
    byUser.flush(answer([]));
  });

  it('cancels a Run after confirming and reads the reservations and the totals again', async () => {
    await open();
    await click(buttonIn(runs()[0], 'Cancelar Ejecución'));
    expect(dialogs.open.mock.calls[0][1]).toMatchObject({ data: { runId: 'r1' }, role: 'alertdialog' });
    const cancel = backend.expectOne('/api/backup/runs/r1/cancel');
    expect(cancel.request.method).toBe('POST');
    cancel.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne((r) => r.url === RESERVATIONS).flush(answer([]));
    backend.expectOne('/api/spaces').flush([space('sp1', 'Fotos familia', 12 * GB, 50 * GB, 0)]);
    await settle(harness.fixture);
    expect(runs().length).toBe(0);
    expect(content(row('Fotos familia'))).toContain('Reservado: 0 B');
    expect(content(page().querySelector('[role="status"]'))).toContain('Ejecución cancelada');
    expect(document.activeElement?.id).toBe('reservations-title');
  });

  it('does nothing when the confirmation is dismissed', async () => {
    await open();
    dialogs.open.mockResolvedValue(false);
    await click(buttonIn(runs()[0], 'Cancelar Ejecución'));
    expect(dialogs.open).toHaveBeenCalledTimes(1);
    backend.expectNone('/api/backup/runs/r1/cancel');
  });

  it('explains a Run that had already ended and reads again', async () => {
    await open();
    await click(buttonIn(runs()[0], 'Cancelar Ejecución'));
    backend.expectOne('/api/backup/runs/r1/cancel').flush({ code: 'run_not_active' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    backend.expectOne((r) => r.url === RESERVATIONS).flush(answer([]));
    backend.expectOne('/api/spaces').flush(spaces);
    await settle(harness.fixture);
    expect(content(section()?.querySelector('[role="alert"]'))).toContain('La Ejecución ya había terminado');
    expect(document.activeElement?.id).toBe('reservations-title');
  });

  it('opens the edition of a Space quota and reads the list again after saving', async () => {
    await open(marta);
    await click(buttonIn(row('Fotos familia'), 'Cambiar la cuota'));
    const [, options] = dialogs.open.mock.calls[0];
    expect(options.data.quotaBytes).toBe(50 * GB);
    options.data.save(20 * GB).subscribe();
    const put = backend.expectOne('/api/spaces/sp1/quota');
    expect(put.request.body).toEqual({ quotaBytes: 20 * GB });
    put.flush(null);
    backend.expectOne('/api/spaces').flush(spaces);
  });

  it('shows the storage of each manageable user and saves their quota', async () => {
    await open();
    await userTab();
    storageRequests().forEach((r) => r.flush(storage(r.request.url.split('/')[4], GB, null)));
    await settle(harness.fixture);
    await click(buttonIn(row('pablo'), 'Cambiar la cuota'));
    const [, options] = dialogs.open.mock.calls[0];
    options.data.save(20 * GB).subscribe();
    const put = backend.expectOne('/api/admin/users/u2/quota');
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual({ quotaBytes: 20 * GB });
    put.flush(null);
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u2/storage').flush(storage('u2', GB, 20 * GB));
    await settle(harness.fixture);
    expect(content(row('pablo'))).toContain('Cuota: 20 GB');
    expect(content(row('pablo'))).toContain('5 % usado');
  });

  it('keeps the figures and the button of a user whose storage cannot be read again after saving', async () => {
    await open();
    await userTab();
    storageRequests().forEach((r) => r.flush(storage(r.request.url.split('/')[4], GB, null)));
    await settle(harness.fixture);
    await click(buttonIn(row('pablo'), 'Cambiar la cuota'));
    dialogs.open.mock.calls[0][1].data.save(null).subscribe();
    backend.expectOne('/api/admin/users/u2/quota').flush(null);
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u2/storage').flush(null, { status: 500, statusText: 'Server Error' });
    await settle(harness.fixture);
    expect(buttonIn(row('pablo'), 'Cambiar la cuota')).toBeDefined();
    expect(row('pablo')?.querySelector('[role="alert"]')).not.toBeNull();
    await click(buttonIn(row('pablo'), 'Reintentar'));
    backend.expectOne('/api/admin/users/u2/storage').flush(storage('u2', GB, null));
    await settle(harness.fixture);
    expect(row('pablo')?.querySelector('[role="alert"]')).toBeNull();
  });

  it('asks for at most four storages at a time and a failing one does not stop the others', async () => {
    await open();
    await userTab(Array.from({ length: 10 }, (_, i) => user(`u${i}`, `user${i}`, `Persona ${i}`)));
    const first = storageRequests();
    expect(first.length).toBe(4);
    first[0].flush({ code: 'user_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    first.slice(1).forEach((r) => r.flush(storage(r.request.url.split('/')[4], 0, null)));
    for (let pending = storageRequests(); pending.length > 0; pending = storageRequests()) {
      expect(pending.length).toBeLessThanOrEqual(4);
      pending.forEach((r) => r.flush(storage(r.request.url.split('/')[4], 0, null)));
      await settle(harness.fixture);
    }
    await settle(harness.fixture);
    expect(content(row('user0'))).toContain('No puedes gestionar');
    expect(content(row('user9'))).toContain('Cuota: sin límite');
    await click(buttonIn(row('user0'), 'Reintentar'));
    backend.expectOne('/api/admin/users/u0/storage').flush(storage('u0', 0, null));
  });
});
