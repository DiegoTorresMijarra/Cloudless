import { BROWSER_SHELL, SHELL } from '../shared/native/shell';
import { Dialog } from '@angular/cdk/dialog';
import { computed, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ConnectivityService } from '../core/connectivity/connectivity.service';
import { AuthService } from '../core/auth/auth.service';
import { NoticeService } from '../core/notice/notice.service';
import { Me } from '../shared/api/identity-api';
import { settle, text } from '../features/form-testing';
import { SecurityNotices } from './security-notices';
import { ApprovalCounter } from '../core/approvals/approval-counter';
import { Shell } from './shell';

describe('Shell', () => {
  let user: ReturnType<typeof signal<Me | null>>;
  let auth: { user: typeof user; isAdmin: ReturnType<typeof computed<boolean>>; logout: ReturnType<typeof vi.fn>; onPersonGone: ReturnType<typeof vi.fn> };
  let stopListening: ReturnType<typeof vi.fn>;
  let fixture: ComponentFixture<Shell>;
  let approvals: { watch: ReturnType<typeof vi.fn>; pending: ReturnType<typeof signal<number>>; rejectedBySuperadmin: ReturnType<typeof signal<number>> };
  let securityNotices: { watch: ReturnType<typeof vi.fn> };

  const me = (role: Me['role']): Me => ({ id: 'u1', userName: 'ana', displayName: 'Ana Pérez', role, principalType: 'user' });

  beforeEach(async () => {
    user = signal<Me | null>(me('user'));
    stopListening = vi.fn();
    auth = { onPersonGone: vi.fn(() => stopListening), user, isAdmin: computed(() => user()?.role === 'admin' || user()?.role === 'superadmin'), logout: vi.fn(async () => undefined) };
    securityNotices = { watch: vi.fn() };
    approvals = { watch: vi.fn(), pending: signal(0), rejectedBySuperadmin: signal(0) };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthService, useValue: auth }, { provide: SecurityNotices, useValue: securityNotices }, { provide: ApprovalCounter, useValue: approvals }],
    });
    fixture = TestBed.createComponent(Shell);
    await settle(fixture);
  });

  const nav = () => text(fixture, 'nav') ?? '';

  it('looks for security notices of whoever is signed in, and stops when it goes away (issue 0172)', async () => {
    expect(securityNotices.watch.mock.calls).toEqual([['u1']]);
    user.set({ ...me('user'), id: 'u2' });
    await settle(fixture);
    fixture.destroy();
    expect(securityNotices.watch.mock.calls).toEqual([['u1'], ['u2'], [null]]);
  });

  it('closes the dialogs when the person goes, for as long as the frame lives (final review of E5)', () => {
    const closeAll = vi.spyOn(TestBed.inject(Dialog), 'closeAll');
    (auth.onPersonGone.mock.calls[0][0] as () => void)();
    expect(closeAll).toHaveBeenCalledOnce();
    fixture.destroy();
    expect(stopListening).toHaveBeenCalledOnce();
  });

  it('shows the name of the signed in user', () => {
    expect(text(fixture, '[data-testid="user-display-name"]')).toBe('Ana Pérez');
  });

  const links = () =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('nav a')).map((a) => [a.textContent?.trim(), a.getAttribute('href')]);

  it('links to Archivos, Dispositivos, Cuenta and the own Tokens (issues 0037, 0153)', () => {
    expect(links()).toEqual([
      ['Archivos', '/files'],
      ['Dispositivos', '/devices'],
      ['Aprobaciones', '/approvals'],
      ['Cuenta', '/account'],
      ['Tokens', '/tokens'],
    ]);
  });

  it('lists the pages of the role under Administración (issue 0153)', async () => {
    user.set(me('admin'));
    await settle(fixture);
    const labels = links().map(([label]) => label);
    expect(labels.slice(labels.indexOf('Administración') + 1)).toEqual(['Usuarios', 'Grupos', 'Espacios', 'Cuotas', 'Auditoría', 'Mis asignaciones']);
  });

  it('shows the pending approvals next to «Aprobaciones» and watches them for whoever is signed in (issue 0292)', async () => {
    expect(approvals.watch.mock.calls).toEqual([['u1']]);
    approvals.pending.set(2);
    await settle(fixture);
    expect(text(fixture, 'a[href="/approvals"]')).toBe('Aprobaciones 2 pendientes');
    approvals.rejectedBySuperadmin.set(1);
    await fixture.whenStable();
    expect(text(fixture, 'a[href="/approvals"]')).toBe('Aprobaciones 3 pendientes');
    user.set(null);
    await settle(fixture);
    expect(approvals.watch).toHaveBeenLastCalledWith(null);
  });

  it('hides the admin menu from a user', () => {
    expect(nav()).not.toContain('Administración');
  });

  it('shows the admin menu to an admin', async () => {
    user.set(me('admin'));
    await settle(fixture);
    expect(nav()).toContain('Administración');
  });

  it('cannot sign out offline in the browser, and can in the Android app (issue 0245)', async () => {
    const button = () =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Cerrar sesión')!;
    window.dispatchEvent(new Event('offline'));
    fixture.detectChanges();
    expect(button().disabled).toBe(true);

    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthService, useValue: auth },
        { provide: SecurityNotices, useValue: securityNotices },
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
      ],
    });
    fixture = TestBed.createComponent(Shell);
    window.dispatchEvent(new Event('offline'));
    fixture.detectChanges();
    expect(button().disabled).toBe(false);
    window.dispatchEvent(new Event('online'));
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

  describe('without connection (issue 0153)', () => {
    const element = () => fixture.nativeElement as HTMLElement;

    afterEach(() => window.dispatchEvent(new Event('online')));

    it('shows the band and disables what needs the network, not the navigation', async () => {
      expect(element().textContent).not.toContain('Sin conexión');
      window.dispatchEvent(new Event('offline'));
      await settle(fixture);
      expect(TestBed.inject(ConnectivityService).online()).toBe(false);
      expect(text(fixture, '[data-testid="offline-band"]')).toContain('Sin conexión');
      expect(element().querySelector('button[type="button"]')!.matches(':disabled')).toBe(true);
      expect(element().querySelector('#main')!.closest('fieldset')?.disabled).toBe(true);
      expect(element().querySelector('nav')!.closest('fieldset')).toBeNull();
    });

    it('removes the band when the connection is back', async () => {
      window.dispatchEvent(new Event('offline'));
      await settle(fixture);
      window.dispatchEvent(new Event('online'));
      await settle(fixture);
      expect(element().querySelector('[data-testid="offline-band"]')).toBeNull();
      expect(element().querySelector('fieldset')?.disabled).toBe(false);
    });
  });

  it.each([
    ['dragover', ['Files'], true],
    ['drop', ['Files'], true],
    ['dragover', ['text/plain'], false],
    ['drop', ['text/plain'], false],
  ])('keeps the browser from opening what is dropped outside a drop zone: %s of %j (issue 0159)', (type, types, prevented) => {
    const event = new Event(type, { bubbles: true, cancelable: true });
    Object.defineProperty(event, 'dataTransfer', { value: { types, dropEffect: '' } });

    document.body.dispatchEvent(event);

    expect(event.defaultPrevented).toBe(prevented);
  });
});

describe('Shell in the app: «Este móvil» (issue 0247)', () => {
  const online = signal(true);

  async function frame(native: boolean, url: string): Promise<ComponentFixture<Shell>> {
    const user = signal<Me | null>({ id: 'u1', userName: 'ana', displayName: 'Ana', role: 'user', principalType: 'user' });
    TestBed.configureTestingModule({
      providers: [
        provideRouter(['files', 'this-device', 'this-device/unlink'].map((path) => ({ path, children: [] }))),
        { provide: AuthService, useValue: { user, isAdmin: () => false, logout: async () => undefined, onPersonGone: () => () => undefined } },
        { provide: SecurityNotices, useValue: { watch: () => undefined } },
        { provide: ConnectivityService, useValue: { online } },
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native } },
      ],
    });
    await TestBed.inject(Router).navigateByUrl(url);
    const fixture = TestBed.createComponent(Shell);
    await settle(fixture);
    return fixture;
  }

  const fieldset = (fixture: ComponentFixture<Shell>) => (fixture.nativeElement as HTMLElement).querySelector('fieldset')!;

  beforeEach(() => online.set(true));

  it('adds «Este móvil» to the navigation of the app only', async () => {
    const hrefs = async (native: boolean) =>
      Array.from(((await frame(native, '/files')).nativeElement as HTMLElement).querySelectorAll('nav a'), (a) => a.getAttribute('href'));
    expect(await hrefs(true)).toContain('/this-device');
    TestBed.resetTestingModule();
    expect(await hrefs(false)).not.toContain('/this-device');
  });

  it('keeps the controls of «Este móvil» enabled without connection, and only those', async () => {
    const fixture = await frame(true, '/this-device/unlink');
    online.set(false);
    await settle(fixture);
    expect(fieldset(fixture).disabled).toBe(false);
    await TestBed.inject(Router).navigateByUrl('/files');
    await settle(fixture);
    expect(fieldset(fixture).disabled).toBe(true);
  });
});
