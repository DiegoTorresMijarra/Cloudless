import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { settle, submit, text, type } from '../../form-testing';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { UserCreatePage } from './user-create-page';

const superadmin: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
const admin: Me = { id: 'a1', userName: 'ana', displayName: 'Ana', role: 'admin', principalType: 'user' };
const URL = 'https://nas.local/invitation#un-token-de-un-solo-uso';

const GONE: [string, Me | null][] = [
  ['signs out', null],
  ['is replaced by another person', { id: 'x9', userName: 'eva', displayName: 'Eva', role: 'superadmin', principalType: 'user' }],
];

describe('UserCreatePage (/admin/users/new)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let user: ReturnType<typeof signal<Me | null>>;

  beforeEach(() => {
    user = signal<Me | null>(superadmin);
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/users/new', component: UserCreatePage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user } },
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function open() {
    const harness = await RouterTestingHarness.create('/admin/users/new');
    await settle(harness.fixture);
    return harness;
  }

  const options = (harness: RouterTestingHarness) =>
    Array.from((harness.routeNativeElement as HTMLElement).querySelectorAll<HTMLOptionElement>('#user-create-role option')).map(
      (o) => o.textContent?.trim(),
    );

  it('offers a superadmin every role and an admin only user', async () => {
    expect(options(await open())).toEqual(['Usuario', 'Administrador', 'Superadministrador']);
  });

  it('offers an admin only the user role (Q19)', async () => {
    user.set(admin);
    expect(options(await open())).toEqual(['Usuario']);
  });

  it('creates the user, shows the invitation link once and opens the detail', async () => {
    const harness = await open();
    type(harness.fixture, '#user-create-username', 'lucia');
    type(harness.fixture, '#user-create-display-name', 'Lucía García');
    submit(harness.fixture);
    const request = backend.expectOne('/api/admin/users');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ userName: 'lucia', displayName: 'Lucía García', role: 'user' });
    request.flush(
      {
        user: { id: 'u9', userName: 'lucia', displayName: 'Lucía García', role: 'user', status: 'pendingactivation' },
        invitationUrl: URL,
        expiresAt: '2026-12-08T10:00:00Z',
      },
      { status: 201, statusText: 'Created' },
    );
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).toHaveBeenCalledTimes(1);
    expect(dialogs.showOneTimeLink.mock.calls[0][0]).toMatchObject({ url: URL, expiresAt: '2026-12-08T10:00:00Z' });
    expect(TestBed.inject(Router).url).toBe('/admin/users/u9');
  });

  it('sends the chosen role', async () => {
    const harness = await open();
    type(harness.fixture, '#user-create-username', 'marta');
    type(harness.fixture, '#user-create-display-name', 'Marta');
    const role = (harness.routeNativeElement as HTMLElement).querySelector<HTMLSelectElement>('#user-create-role')!;
    role.value = 'admin';
    role.dispatchEvent(new Event('change'));
    submit(harness.fixture);
    expect(backend.expectOne('/api/admin/users').request.body.role).toBe('admin');
  });

  it('does not send an incomplete form', async () => {
    const harness = await open();
    submit(harness.fixture);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('Escribe el nombre de usuario y el nombre visible');
  });

  it('shows the message of the code and shows no link on a 409', async () => {
    const harness = await open();
    type(harness.fixture, '#user-create-username', 'lucia');
    type(harness.fixture, '#user-create-display-name', 'Lucía');
    submit(harness.fixture);
    backend.expectOne('/api/admin/users').flush({ code: 'username_taken' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('Ese nombre de usuario ya existe');
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/admin/users/new');
  });

  it.each(GONE)('does not show an invitation link that arrives once the person who asked %s', async (_how, next) => {
    const harness = await open();
    type(harness.fixture, '#user-create-username', 'lucia');
    type(harness.fixture, '#user-create-display-name', 'Lucía García');
    submit(harness.fixture);
    const request = backend.expectOne('/api/admin/users');
    user.set(next);
    request.flush(
      { user: { id: 'u9', displayName: 'Lucía García' }, invitationUrl: URL, expiresAt: '2026-12-08T10:00:00Z' },
      { status: 201, statusText: 'Created' },
    );
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/admin/users/new');
  });

  it('goes nowhere when the Session ends with the link on screen', async () => {
    const harness = await open();
    dialogs.showOneTimeLink.mockImplementation(async () => user.set(null));
    type(harness.fixture, '#user-create-username', 'lucia');
    type(harness.fixture, '#user-create-display-name', 'Lucía García');
    submit(harness.fixture);
    backend.expectOne('/api/admin/users').flush(
      { user: { id: 'u9', displayName: 'Lucía García' }, invitationUrl: URL, expiresAt: '2026-12-08T10:00:00Z' },
      { status: 201, statusText: 'Created' },
    );
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/admin/users/new');
  });
});
