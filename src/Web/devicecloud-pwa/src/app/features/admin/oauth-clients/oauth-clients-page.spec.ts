import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, submit, text, type } from '../../form-testing';
import { OAuthClientsPage } from './oauth-clients-page';

const URL_ = '/api/admin/oauth-clients';
const PWA = client({
  clientId: 'devicecloud-pwa',
  displayName: 'Device Cloud',
  kind: 'first_party_pwa',
  createdAt: null,
});
const CLAUDE = client({ clientId: 'c-1', displayName: 'Claude Desktop' });

function client(values: Record<string, unknown>) {
  return {
    clientId: 'c',
    displayName: 'x',
    kind: 'third_party',
    redirectUris: ['http://127.0.0.1/callback'],
    allowedScopes: ['openid', 'dc.api'],
    createdAt: '2026-12-30T10:00:00Z',
    disabledAt: null,
    ...values,
  };
}

describe('OAuthClientsPage', () => {
  let backend: HttpTestingController;
  let confirm: ReturnType<typeof vi.fn>;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    confirm = vi.fn().mockResolvedValue(true);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'admin/oauth-clients', component: OAuthClientsPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: { confirm } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const all = (selector: string) => [...element().querySelectorAll<HTMLElement>(selector)];
  const rows = () => all('[data-testid="oauth-client-row"]');

  async function open(clients: unknown[] = [PWA, CLAUDE]) {
    harness = await RouterTestingHarness.create('/admin/oauth-clients');
    await list(clients);
  }

  async function list(clients: unknown[]) {
    const request = backend.expectOne(URL_);
    expect(request.request.method).toBe('GET');
    request.flush(clients as object);
    await settle(harness.fixture);
  }

  async function click(target: HTMLElement) {
    target.click();
    await settle(harness.fixture);
  }

  async function fill(name: string, uris: string) {
    type(harness.fixture, '#new-client-name', name);
    type(harness.fixture, '#new-client-uris', uris);
    submit(harness.fixture);
    await settle(harness.fixture);
  }

  it('lists the clients; those of Device Cloud cannot be edited nor disabled', async () => {
    await open();
    expect(rows()).toHaveLength(2);
    expect(rows()[0].textContent).toContain('De Device Cloud');
    expect(rows()[0].querySelector('button')).toBeNull();
    expect(rows()[1].textContent).toContain('Claude Desktop');
    expect(rows()[1].textContent).toContain('c-1');
    expect(rows()[1].textContent).toContain('http://127.0.0.1/callback');
    expect([...rows()[1].querySelectorAll('button')].map((b) => b.textContent?.trim())).toEqual([
      'Editar',
      'Desactivar',
    ]);
  });

  it('shows the name of a client as sanitized text', async () => {
    await open([client({ displayName: '<b>x</b>\u202E' + 'y'.repeat(300) })]);
    const name = rows()[0].querySelector('[data-testid="oauth-client-name"]')!;
    expect(name.textContent?.trim()).toBe('<b>x</b>' + 'y'.repeat(72) + '…');
    expect(name.children).toHaveLength(0);
  });

  it('creates a client and shows its client_id with instructions and a copy button', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    await open([PWA]);
    await fill(' Claude Desktop ', 'http://127.0.0.1/callback\n\n http://localhost/callback ');
    const post = backend.expectOne(URL_);
    expect(post.request.body).toEqual({
      displayName: 'Claude Desktop',
      redirectUris: ['http://127.0.0.1/callback', 'http://localhost/callback'],
      allowedScopes: ['openid', 'profile', 'offline_access', 'dc.api'],
    });
    post.flush({ clientId: 'c-1' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    await list([PWA, CLAUDE]);
    expect(text(harness.fixture, '[data-testid="oauth-client-id"]')).toBe('c-1');
    const created = element().querySelector('[data-testid="oauth-client-created"]')!;
    expect(created.textContent).toContain('/.well-known/openid-configuration');
    expect(rows()).toHaveLength(2);
    await click(created.querySelector('button')!);
    expect(writeText).toHaveBeenCalledExactlyOnceWith('c-1');
  });

  it('sends one request while the creation is in flight', async () => {
    await open([]);
    await fill('a', 'http://127.0.0.1/callback');
    submit(harness.fixture);
    await settle(harness.fixture);
    backend
      .expectOne(URL_)
      .flush({ code: 'invalid_display_name' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
  });

  it.each([
    ['invalid_redirect_uri', '#new-client-uris', 'Alguna dirección de retorno no es válida'],
    ['invalid_display_name', '#new-client-name', 'El nombre visible no es válido'],
    ['invalid_scope', '#new-client-scope-openid', 'Elige al menos un alcance válido'],
  ])('marks the field of %s with the reason', async (code, selector, reason) => {
    await open([]);
    await fill('Claude', 'http://evil.example/callback');
    backend.expectOne(URL_).flush({ code }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    const control = element().querySelector(selector)!;
    expect(control.getAttribute('aria-invalid')).toBe('true');
    const described = control.getAttribute('aria-describedby')!.split(' ');
    expect(
      described.map((id) => element().querySelector(`[id="${id}"]`)?.textContent).join(' '),
    ).toContain(reason);
  });

  it('edits the name, the redirect URIs and the scopes', async () => {
    await open();
    await click(rows()[1].querySelector('button')!);
    expect(element().querySelector<HTMLInputElement>('#edit-client-name')?.value).toBe(
      'Claude Desktop',
    );
    type(harness.fixture, '#edit-client-name', 'Claude');
    element()
      .querySelector('#edit-client-name')!
      .closest('form')!
      .dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    const patch = backend.expectOne(`${URL_}/c-1`);
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({
      displayName: 'Claude',
      redirectUris: CLAUDE.redirectUris,
      allowedScopes: CLAUDE.allowedScopes,
    });
    patch.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await list([{ ...CLAUDE, displayName: 'Claude' }]);
    expect(element().querySelector('#edit-client-name')).toBeNull();
  });

  it.each(['concurrent_update', 'client_not_found'])('reloads the list on %s', async (code) => {
    await open();
    await click(rows()[1].querySelector('button')!);
    element()
      .querySelector('#edit-client-name')!
      .closest('form')!
      .dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    backend
      .expectOne(`${URL_}/c-1`)
      .flush({ code }, { status: code === 'client_not_found' ? 404 : 409, statusText: 'x' });
    await settle(harness.fixture);
    await list([PWA]);
    expect(rows()).toHaveLength(1);
    expect(element().querySelector('[role="alert"]')?.textContent).toContain(
      code === 'client_not_found'
        ? 'No existe o no tienes acceso'
        : 'Otra persona ha cambiado estos datos',
    );
  });

  it('disables a client only after confirmation', async () => {
    await open();
    confirm.mockResolvedValueOnce(false);
    await click(rows()[1].querySelectorAll('button')[1]);
    await click(rows()[1].querySelectorAll('button')[1]);
    expect(confirm).toHaveBeenCalledTimes(2);
    backend.expectOne(`${URL_}/c-1/disable`).flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await list([{ ...CLAUDE, disabledAt: '2026-12-30T11:00:00Z' }]);
    expect(rows()[0].textContent).toContain('Desactivado');
    expect(rows()[0].querySelector('button')).toBeNull();
  });
});
