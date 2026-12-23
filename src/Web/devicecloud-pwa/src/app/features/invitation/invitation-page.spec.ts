import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { BROWSER_LOCATION } from '../../core/browser';
import { settle, submit, text, type } from '../form-testing';
import { InvitationPage } from './invitation-page';

const TOKEN = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ';

describe('InvitationPage', () => {
  let backend: HttpTestingController;
  let location: { assign: ReturnType<typeof vi.fn>; hash: () => string; clearHash: ReturnType<typeof vi.fn>; reload: ReturnType<typeof vi.fn> };
  let hash: string;

  beforeEach(() => {
    hash = TOKEN;
    location = { assign: vi.fn(), hash: () => hash, clearHash: vi.fn(), reload: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'invitation', component: InvitationPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: BROWSER_LOCATION, useValue: location },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function open(info: object | null) {
    const harness = await RouterTestingHarness.create('/invitation');
    const fixture = harness.fixture;
    const inspect = backend.expectOne('/api/invitations/inspect');
    expect(inspect.request.body).toEqual({ token: TOKEN });
    if (info) inspect.flush(info);
    else inspect.flush({ code: 'invitation_invalid' }, { status: 404, statusText: 'Not Found' });
    await settle(fixture);
    return fixture;
  }

  const activation = { userName: 'ana', displayName: 'Ana Pérez', purpose: 'activation', expiresAt: '2026-12-08T00:00:00Z' };

  it('removes the token from the address bar', async () => {
    await open(activation);
    expect(location.clearHash).toHaveBeenCalled();
  });

  it('activates the account and offers the login', async () => {
    const fixture = await open(activation);
    expect(text(fixture, 'h1')).toBe('Activa tu cuenta');
    expect(text(fixture, '[data-testid="invitation-user"]')).toContain('ana');
    type(fixture, '#invitation-password', 'una frase de paso larga');
    type(fixture, '#invitation-password-confirmation', 'una frase de paso larga');
    submit(fixture);
    const accept = backend.expectOne('/api/invitations/accept');
    expect(accept.request.body).toEqual({ token: TOKEN, password: 'una frase de paso larga' });
    accept.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(text(fixture, '[role="status"]')).toBe('Tu cuenta está activa. Ya puedes iniciar sesión.');
    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/login"]')).not.toBeNull();
    expect((fixture.nativeElement as HTMLElement).querySelector('form')).toBeNull();
  });

  it('uses its own wording for a password reset', async () => {
    const fixture = await open({ ...activation, purpose: 'password_reset' });
    expect(text(fixture, 'h1')).toBe('Restablece tu contraseña');
  });

  it('shows «El enlace no es válido o ha caducado» without a password form', async () => {
    const fixture = await open(null);
    expect(text(fixture, '[role="alert"]')).toBe('El enlace no es válido o ha caducado');
    expect((fixture.nativeElement as HTMLElement).querySelector('input[type="password"]')).toBeNull();
  });

  it('treats a link without token as invalid without asking the server', async () => {
    hash = '';
    const harness = await RouterTestingHarness.create('/invitation');
    await settle(harness.fixture);
    backend.expectNone('/api/invitations/inspect');
    expect(text(harness.fixture, '[role="alert"]')).toBe('El enlace no es válido o ha caducado');
  });

  it('keeps the form and lists the rules when the password is rejected', async () => {
    const fixture = await open(activation);
    type(fixture, '#invitation-password', 'contraseña123');
    type(fixture, '#invitation-password-confirmation', 'contraseña123');
    submit(fixture);
    backend
      .expectOne('/api/invitations/accept')
      .flush({ code: 'password_policy_violation', reasons: ['too_short'] }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('La contraseña no cumple la política Debe tener al menos 12 caracteres.');
    expect((fixture.nativeElement as HTMLElement).querySelector('form')).not.toBeNull();
  });
});
