import { computed, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../core/auth/auth.service';
import { NoticeService } from '../core/notice/notice.service';
import { Me } from '../shared/api/identity-api';
import { settle, text } from '../features/form-testing';
import { Shell } from './shell';

describe('Shell', () => {
  let user: ReturnType<typeof signal<Me | null>>;
  let auth: { user: typeof user; isAdmin: ReturnType<typeof computed<boolean>>; logout: ReturnType<typeof vi.fn> };
  let fixture: ComponentFixture<Shell>;

  const me = (role: Me['role']): Me => ({ id: 'u1', userName: 'ana', displayName: 'Ana Pérez', role, principalType: 'user' });

  beforeEach(async () => {
    user = signal<Me | null>(me('user'));
    auth = { user, isAdmin: computed(() => user()?.role === 'admin' || user()?.role === 'superadmin'), logout: vi.fn(async () => undefined) };
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: AuthService, useValue: auth }] });
    fixture = TestBed.createComponent(Shell);
    await settle(fixture);
  });

  const nav = () => text(fixture, 'nav') ?? '';

  it('shows the name of the signed in user', () => {
    expect(text(fixture, '[data-testid="user-display-name"]')).toBe('Ana Pérez');
  });

  it('links to the own Devices and Tokens (issue 0037)', () => {
    const links = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('nav a')).map((a) => [a.textContent?.trim(), a.getAttribute('href')]);
    expect(links).toEqual(expect.arrayContaining([['Dispositivos', '/devices'], ['Tokens', '/tokens']]));
  });

  it('hides the admin menu from a user', () => {
    expect(nav()).not.toContain('Administración');
  });

  it('shows the admin menu to an admin', async () => {
    user.set(me('admin'));
    await settle(fixture);
    expect(nav()).toContain('Administración');
  });

  it('signs out', () => {
    const button = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Cerrar sesión',
    );
    button!.click();
    expect(auth.logout).toHaveBeenCalled();
  });

  it('shows and dismisses notices', async () => {
    TestBed.inject(NoticeService).show('No tienes permiso para ver esta página');
    await settle(fixture);
    expect(text(fixture, '[role="status"] p')).toBe('No tienes permiso para ver esta página');
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('[aria-label="Cerrar aviso"]')!.click();
    await settle(fixture);
    expect(TestBed.inject(NoticeService).message()).toBeNull();
  });
});
