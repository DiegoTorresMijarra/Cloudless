import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Dialog } from '@angular/cdk/dialog';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SecurityNoticeState } from '../core/security/security-notice-state';
import { SecurityNotice } from '../shared/api/identity-api';
import { SecurityNotices } from './security-notices';

const marta = { id: 'a1', userName: 'marta', displayName: 'Marta Ruiz' };
const notice = (id: string, issuedBy: SecurityNotice['issuedBy'] = marta): SecurityNotice => ({
  id,
  kind: 'password_reset_by_admin',
  issuedBy,
  issuedAt: '2026-12-20T10:00:00Z',
  acceptedAt: '2026-12-20T11:00:00Z',
});

const noContent = { status: 204, statusText: 'No Content' };

describe('SecurityNotices', () => {
  let backend: HttpTestingController;
  let notices: SecurityNotices;
  let state: SecurityNoticeState;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'account', children: [] }]), provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
    notices = TestBed.inject(SecurityNotices);
    state = TestBed.inject(SecurityNoticeState);
  });

  afterEach(() => {
    TestBed.inject(Dialog).closeAll();
    backend.verify();
  });

  const dialog = () => document.querySelector<HTMLElement>('cdk-dialog-container');
  const content = () => (dialog()?.textContent ?? '').replace(/\s+/g, ' ').trim();
  const button = (name: string) =>
    Array.from(dialog()?.querySelectorAll('button') ?? []).find((b) => b.textContent?.trim() === name)!;

  /** Lets promises, the lazy import of the dialog and change detection run. */
  async function idle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve, 0));
      TestBed.tick();
    }
  }

  const pending = () => backend.match('/api/me/security-notices');

  async function open(list: SecurityNotice[], userId = 'u1'): Promise<void> {
    notices.watch(userId);
    await idle();
    backend.expectOne('/api/me/security-notices').flush(list);
    if (list.length > 0) await vi.waitFor(() => expect(dialog()).not.toBeNull());
    await idle();
  }

  async function acknowledge(id: string): Promise<TestRequest> {
    button('Entendido').click();
    await idle();
    return backend.expectOne(`/api/me/security-notices/${id}/acknowledge`);
  }

  it('says who reset the password and when, with a title that names the dialog', async () => {
    await open([notice('n1')]);
    expect(content()).toContain('Tu contraseña la restableció Marta Ruiz (marta) el 20 dic 2026');
    expect(content()).toContain('Si no lo pediste, cámbiala y avisa al superadmin');
    const title = document.getElementById(dialog()!.getAttribute('aria-labelledby')!);
    expect(title?.textContent?.trim()).toBe('Aviso de seguridad');
    expect(dialog()!.getAttribute('role')).toBe('alertdialog');
    const description = document.getElementById(dialog()!.getAttribute('aria-describedby')!);
    expect(description?.textContent).toContain('marta');
  });

  it('says it was reset from the server when nobody issued it', async () => {
    await open([notice('n1', null)]);
    expect(content()).toContain('Tu contraseña se restableció desde el servidor el 20 dic 2026');
    expect(content()).not.toContain('la restableció');
  });

  it('renders the names as text', async () => {
    await open([notice('n1', { id: 'a1', userName: 'x', displayName: '<img src=x onerror=alert(1)>' })]);
    expect(content()).toContain('<img src=x onerror=alert(1)>');
    expect(dialog()!.querySelector('img')).toBeNull();
  });

  it('does not close with Escape nor with a click outside', async () => {
    await open([notice('n1')]);
    dialog()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
    document.querySelector<HTMLElement>('.cdk-overlay-backdrop')!.click();
    await idle();
    expect(dialog()).not.toBeNull();
  });

  it('puts the focus on the text when it opens', async () => {
    await open([notice('n1')]);
    await vi.waitFor(() => expect(document.activeElement?.textContent).toContain('Tu contraseña la restableció'));
  });

  it('marks each notice only when «Entendido» is pressed on it, and then gives the focus to the content', async () => {
    const main = document.createElement('main');
    main.id = 'main';
    main.tabIndex = -1;
    document.body.append(main);
    await open([notice('n1'), notice('n2', null)]);
    expect(content()).toContain('Aviso 1 de 2');
    expect(content()).not.toContain('desde el servidor');

    (await acknowledge('n1')).flush(null, noContent);
    await idle();
    expect(content()).toContain('Aviso 2 de 2');
    expect(content()).toContain('desde el servidor');
    expect(state.acknowledged()).toBe(1);
    await vi.waitFor(() => expect(document.activeElement?.textContent).toContain('desde el servidor'));

    (await acknowledge('n2')).flush(null, noContent);
    await vi.waitFor(() => expect(dialog()).toBeNull());
    expect(state.acknowledged()).toBe(2);
    await vi.waitFor(() => expect(document.activeElement).toBe(main));
    main.remove();
  });

  it('stays open with the error when the notice cannot be marked, and tries again', async () => {
    await open([notice('n1')]);
    (await acknowledge('n1')).flush(null, { status: 503, statusText: 'Unavailable', headers: { 'retry-after': '120' } });
    await idle();
    expect(dialog()!.querySelector('[role="alert"]')?.textContent?.trim()).toBe('No se pudo guardar; inténtalo otra vez');
    expect(state.acknowledged()).toBe(0);

    (await acknowledge('n1')).flush(null, noContent);
    await vi.waitFor(() => expect(dialog()).toBeNull());
  });

  it('does not trap the user with a notice that no longer exists', async () => {
    await open([notice('n1')]);
    (await acknowledge('n1')).flush({ code: 'notice_not_found' }, { status: 404, statusText: 'Not Found' });
    await vi.waitFor(() => expect(dialog()).toBeNull());
  });

  it('sends one request while it is saving, keeping the button focusable', async () => {
    await open([notice('n1')]);
    const request = await acknowledge('n1');
    expect(button('Entendido').getAttribute('aria-disabled')).toBe('true');
    expect(button('Entendido').disabled).toBe(false);
    button('Entendido').click();
    await idle();
    backend.expectNone('/api/me/security-notices/n1/acknowledge');
    request.flush(null, noContent);
    await vi.waitFor(() => expect(dialog()).toBeNull());
  });

  it('goes to the password form without marking the notice', async () => {
    await open([notice('n1')]);
    const link = dialog()!.querySelector('a')!;
    expect(link.textContent?.trim()).toBe('Cambiar la contraseña');
    expect(link.getAttribute('href')).toBe('/account');
    link.click();
    await vi.waitFor(() => expect(dialog()).toBeNull());
    await idle();
    expect(state.passwordRequested()).toBe(true);
    expect(state.acknowledged()).toBe(0);
  });

  it('stays quiet when the notices cannot be read, or there are none', async () => {
    notices.watch('u1');
    await idle();
    backend
      .expectOne('/api/me/security-notices')
      .flush(null, { status: 500, statusText: 'Server Error' });
    await idle();
    expect(dialog()).toBeNull();
    notices.watch(null);
    await open([]);
    expect(dialog()).toBeNull();
  });

  it('asks once per user, and again when the shell comes back', async () => {
    await open([]);
    notices.watch('u1');
    await idle();
    expect(pending()).toHaveLength(0);
    notices.watch(null);
    await open([notice('n1')]);
    expect(dialog()).not.toBeNull();
  });

  it('drops the dialog of the previous user without marking it', async () => {
    await open([notice('n1')]);
    notices.watch('u2');
    await idle();
    expect(dialog()).toBeNull();
    backend.expectOne('/api/me/security-notices').flush([]);
  });

  it('ignores the late answer for the previous user', async () => {
    notices.watch('u1');
    await idle();
    const late = backend.expectOne('/api/me/security-notices');
    notices.watch(null);
    late.flush([notice('n1')]);
    await idle();
    expect(dialog()).toBeNull();
  });
});
