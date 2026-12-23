import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { Me, OwnSession } from '../../shared/api/identity-api';
import { settle, submit, text, type } from '../form-testing';
import { AccountPage } from './account-page';

const ana: Me = { id: 'u1', userName: 'ana', displayName: 'Ana Pérez', role: 'admin', principalType: 'user' };

const sessions: OwnSession[] = [
  { id: 's1', kind: 'pwa', clientId: 'devicecloud-pwa', createdAt: '2026-11-30T10:00:00Z', lastUsedAt: '2026-12-01T09:00:00Z', current: true },
  { id: 's2', kind: 'pwa', clientId: 'devicecloud-pwa', createdAt: '2026-11-20T10:00:00Z', lastUsedAt: null, current: false },
  { id: 's3', kind: 'device', clientId: 'devicecloud-android', deviceId: 'd1', createdAt: '2026-11-01T10:00:00Z', lastUsedAt: null, current: false },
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
    await settle(fixture);
  });

  afterEach(() => backend.verify());

  const rows = () => Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('[data-testid="session"]'));

  it('links to the own Tokens, which the bottom bar of a phone does not list (issue 0153)', () => {
    expect((fixture.nativeElement as HTMLElement).querySelector('a[href="/tokens"]')?.textContent?.trim()).toBe('Tokens');
  });

  it('shows the profile', () => {
    expect(text(fixture, '[data-testid="profile-display-name"]')).toBe('Ana Pérez');
    expect(text(fixture, '[data-testid="profile-username"]')).toBe('ana');
    expect(text(fixture, '[data-testid="profile-role"]')).toBe('Administrador');
  });

  it('lists the own Sessions and marks the current one', () => {
    expect(rows().length).toBe(3);
    expect(rows()[0].textContent).toContain('Esta sesión');
    expect(rows()[2].textContent).toContain('Dispositivo');
  });

  it('revokes another Session', async () => {
    const button = rows()[1].querySelector('button')!;
    expect(button.textContent?.trim()).toBe('Cerrar esta sesión');
    button.click();
    backend.expectOne((r) => r.method === 'DELETE' && r.url === '/api/me/sessions/s2').flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(rows().length).toBe(2);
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
