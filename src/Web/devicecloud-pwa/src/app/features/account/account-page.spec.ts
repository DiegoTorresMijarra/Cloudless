import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { SecurityNoticeState } from '../../core/security/security-notice-state';
import { Me, OwnSession, SecurityActivity } from '../../shared/api/identity-api';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { settle, submit, text, type } from '../form-testing';
import { AccountPage } from './account-page';

const ana: Me = { id: 'u1', userName: 'ana', displayName: 'Ana Pérez', role: 'admin', principalType: 'user' };

const sessions: OwnSession[] = [
  { id: 's1', kind: 'pwa', clientId: 'devicecloud-pwa', createdAt: '2026-11-30T10:00:00Z', lastUsedAt: '2026-12-01T09:00:00Z', current: true },
  { id: 's2', kind: 'pwa', clientId: 'devicecloud-pwa', createdAt: '2026-11-20T10:00:00Z', lastUsedAt: null, current: false },
  { id: 's3', kind: 'device', clientId: 'devicecloud-android', deviceId: 'd1', createdAt: '2026-11-01T10:00:00Z', lastUsedAt: null, current: false },
  // The Android app signs in as a `pwa` Session with its own client (identity.md section 14.1).
  { id: 's4', kind: 'pwa', clientId: 'devicecloud-android', createdAt: '2026-10-01T10:00:00Z', lastUsedAt: null, current: false },
];

describe('AccountPage', () => {
  let backend: HttpTestingController;
  let auth: { user: ReturnType<typeof signal<Me | null>>; logout: ReturnType<typeof vi.fn> };
  let fixture: ComponentFixture<AccountPage>;

  beforeEach(async () => {
    auth = { user: signal<Me | null>(ana), logout: vi.fn(async () => undefined) };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: AuthService, useValue: auth }],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AccountPage);
    await settle(fixture);
    backend.expectOne('/api/me/sessions').flush(sessions);
    for (const request of backend.match('/api/me/security-activity')) request.flush({ passwordChangedAt: null, resets: [] });
    await settle(fixture);
  });

  afterEach(() => backend.verify());

  const rows = () => Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-testid="session"]'));

  it('links to the own Tokens, which the bottom bar of a phone does not list (issue 0153)', () => {
    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/tokens"]')?.textContent?.trim()).toBe('Tokens');
  });

  it('offers no change of server in the browser', () => {
    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/setup/server"]')).toBeNull();
  });

  it('shows the profile', () => {
    expect(text(fixture, '[data-testid="profile-display-name"]')).toBe('Ana Pérez');
    expect(text(fixture, '[data-testid="profile-username"]')).toBe('ana');
    expect(text(fixture, '[data-testid="profile-role"]')).toBe('Administrador');
  });

  it('lists the own Sessions and marks the current one', () => {
    expect(rows().length).toBe(4);
    expect(rows()[0].textContent).toContain('Esta sesión');
    expect(rows()[2].textContent).toContain('Dispositivo');
  });

  it('names a pwa Session by its client: the browser or the Android app', () => {
    expect(rows()[0].textContent).toContain('Navegador');
    expect(rows()[3].textContent).toContain('App Android');
    expect(rows()[3].textContent).not.toContain('Navegador');
  });

  it('revokes another Session', async () => {
    const button = rows()[1].querySelector('button')!;
    expect(button.textContent?.trim()).toBe('Cerrar esta sesión');
    button.click();
    backend.expectOne((r) => r.method === 'DELETE' && r.url === '/api/me/sessions/s2').flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(rows().length).toBe(3);
    expect(text(fixture, '[role="status"]')).toBe('Sesión cerrada');
  });

  it('signs out when the current Session is revoked', async () => {
    rows()[0].querySelector('button')!.click();
    backend.expectOne('/api/me/sessions/s1').flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(auth.logout).toHaveBeenCalled();
  });

  it('does not offer to revoke a Device Session here', () => {
    expect(rows()[2].querySelector('button')).toBeNull();
  });

  function changePassword(current: string, next: string, confirmation = next) {
    type(fixture, '#account-current-password', current);
    type(fixture, '#account-new-password', next);
    type(fixture, '#account-new-password-confirmation', confirmation);
    submit(fixture);
  }

  it('changes the password and reloads the Sessions', async () => {
    changePassword('la contraseña de antes', 'la contraseña nueva y larga');
    const request = backend.expectOne('/api/me/password');
    expect(request.request.body).toEqual({ currentPassword: 'la contraseña de antes', newPassword: 'la contraseña nueva y larga' });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(text(fixture, '[role="status"]')).toBe('Contraseña cambiada. Se han cerrado tus demás sesiones.');
    backend.expectOne('/api/me/sessions').flush([sessions[0]]);
    for (const request of backend.match('/api/me/security-activity')) request.flush({ passwordChangedAt: null, resets: [] });
    await settle(fixture);
    expect(rows().length).toBe(1);
  });

  it('reports a wrong current password', async () => {
    changePassword('mal', 'la contraseña nueva y larga');
    backend.expectOne('/api/me/password').flush({ code: 'invalid_current_password' }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('La contraseña actual no es correcta');
  });

  it('does not send mismatched passwords', async () => {
    changePassword('la contraseña de antes', 'la contraseña nueva y larga', 'otra');
    await settle(fixture);
    backend.expectNone('/api/me/password');
    expect(text(fixture, '[role="alert"]')).toBe('Las contraseñas no coinciden');
  });
});

describe('AccountPage in the Android app (issue 0244)', () => {
  it('offers to change the server', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
        { provide: AuthService, useValue: { user: signal<Me | null>(ana), logout: vi.fn() } },
      ],
    });
    const fixture = TestBed.createComponent(AccountPage);
    await settle(fixture);
    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/setup/server"]')?.textContent?.trim()).toBe('Cambiar de servidor');
  });
});

describe('AccountPage · Actividad de seguridad (issue 0172)', () => {
  let backend: HttpTestingController;
  let state: SecurityNoticeState;
  let fixture: ComponentFixture<AccountPage>;

  const marta = { id: 'a1', userName: 'marta', displayName: 'Marta Ruiz' };
  const activity: SecurityActivity = {
    passwordChangedAt: '2026-12-20T11:00:00Z',
    resets: [
      { issuedBy: marta, issuedAt: '2026-12-20T10:00:00Z', acceptedAt: '2026-12-20T11:00:00Z', acknowledgedAt: '2026-12-21T08:00:00Z' },
      { issuedBy: null, issuedAt: '2026-11-02T10:00:00Z', acceptedAt: '2026-11-02T11:00:00Z', acknowledgedAt: null },
    ],
  };

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal<Me | null>(ana), logout: vi.fn() } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    state = TestBed.inject(SecurityNoticeState);
    fixture = TestBed.createComponent(AccountPage);
    document.body.append(fixture.nativeElement);
    await settle(fixture);
    backend.expectOne('/api/me/sessions').flush(sessions);
  });

  afterEach(() => (fixture.nativeElement as HTMLElement).remove());

  async function answer(body: SecurityActivity): Promise<void> {
    backend.expectOne('/api/me/security-activity').flush(body);
    await settle(fixture);
  }

  const section = () => text(fixture, '[data-testid="security-activity"]');
  const resets = () =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-testid="security-reset"]')).map((item) =>
      item.textContent!.replace(/\s+/g, ' ').trim(),
    );

  it('shows the last password change and each reset with who, when and whether it was read', async () => {
    await answer(activity);
    expect(section()).toContain('Actividad de seguridad');
    expect(section()).toContain('Último cambio de tu contraseña: 20 dic 2026');
    expect(resets()).toHaveLength(2);
    expect(resets()[0]).toContain('La restableció Marta Ruiz (marta) el 20 dic 2026');
    expect(resets()[0]).toContain('Marcado como leído el 21 dic 2026');
    expect(resets()[1]).toContain('Se restableció desde el servidor el 2 nov 2026');
    expect(resets()[1]).toContain('Sin marcar como leído');
  });

  it('is understandable when there was never a change nor a reset', async () => {
    await answer({ passwordChangedAt: null, resets: [] });
    expect(section()).toContain('No has cambiado la contraseña desde que activaste la cuenta.');
    expect(section()).toContain('Nadie te ha restablecido la contraseña en los últimos 365 días.');
  });

  it('keeps the rest of the page working when it cannot be loaded', async () => {
    backend.expectOne('/api/me/security-activity').flush(null, { status: 500, statusText: 'Server Error' });
    await settle(fixture);
    expect(text(fixture, '[data-testid="security-activity"] [role="alert"]')).toContain('Algo ha fallado');
    expect(section()).not.toContain('Nadie te ha restablecido');
    expect((fixture.nativeElement as HTMLElement).querySelectorAll('[data-testid="session"]')).toHaveLength(4);
  });

  it('loads again after a notice is marked as read', async () => {
    await answer({ passwordChangedAt: null, resets: [] });
    state.acknowledged.update((n) => n + 1);
    await settle(fixture);
    await answer(activity);
    expect(resets()).toHaveLength(2);
  });

  it('focuses the password form when the notice asks for it', async () => {
    await answer(activity);
    state.passwordRequested.set(true);
    await settle(fixture);
    expect(document.activeElement?.id).toBe('account-current-password');
    expect(state.passwordRequested()).toBe(false);
  });
});
