import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { PendingDeletion, PendingDeletionItem } from '../../shared/api/backup-api';
import { settle, text } from '../form-testing';
import { PendingDeletionSection } from './pending-deletion-section';

const LIST = '/api/backup/jobs/j1/pending-deletions';
const DETAIL = '/api/backup/pending-deletions/p1';

const pending = (extra: Partial<PendingDeletion> = {}): PendingDeletion => ({
  id: 'p1',
  state: 'pending',
  fileCount: 150,
  createdAt: '2026-11-25T08:00:00Z',
  expiresAt: '2026-12-02T08:00:00Z',
  ...extra,
});

const items = (from: number, count: number): PendingDeletionItem[] =>
  Array.from({ length: count }, (_, i) => ({ nodeId: `n${from + i}`, source: 'Docs', path: `fotos/${from + i}.jpg` }));

describe('PendingDeletionSection (issue 0171)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<PendingDeletionSection>;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => fixture.nativeElement as HTMLElement;
  const query = <T extends HTMLElement = HTMLElement>(selector: string) => root().querySelector<T>(selector);
  const button = (name: string) => [...root().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === name);
  const checkbox = () => query<HTMLInputElement>('input[type="checkbox"]')!;
  const rows = () => [...root().querySelectorAll('[data-testid="pending-items"] li')];
  const expect1 = (method: string, url: string): TestRequest => backend.expectOne((r) => r.method === method && r.url === url);

  async function answer(method: string, url: string, body: Parameters<TestRequest['flush']>[0], options?: Parameters<TestRequest['flush']>[1]): Promise<TestRequest> {
    const request = expect1(method, url);
    request.flush(body, options);
    await settle(fixture);
    return request;
  }

  async function click(name: string): Promise<void> {
    const found = button(name);
    expect(found, `button ${name}`).toBeDefined();
    found!.focus();
    found!.click();
    await settle(fixture);
  }

  async function open(list: PendingDeletion[] = [pending()]): Promise<void> {
    fixture = TestBed.createComponent(PendingDeletionSection);
    document.body.appendChild(fixture.nativeElement);
    fixture.componentRef.setInput('jobId', 'j1');
    await settle(fixture);
    await answer('GET', LIST, list);
  }

  async function review(count = 100, fileCount = 150): Promise<TestRequest> {
    await click('Revisar los ficheros');
    return answer('GET', DETAIL, { ...pending({ fileCount }), decidedAt: null, items: items(0, count) });
  }

  async function accept(): Promise<void> {
    checkbox().click();
    await settle(fixture);
  }

  afterEach(() => fixture?.nativeElement.remove());

  it('shows nothing when there is no pending deletion, even with decided ones', async () => {
    await open([pending({ id: 'p0', state: 'superseded' }), pending({ id: 'p9', state: 'rejected' })]);
    expect(root().textContent!.trim()).toBe('');
  });

  it('announces the pending deletion with the number of files and the expiry, without asking for the paths', async () => {
    await open([pending({ id: 'p0', state: 'expired', fileCount: 7 }), pending()]);
    const notice = text(fixture, '[data-testid="pending-notice"]')!;
    expect(notice).toContain('Borrado pendiente de confirmar');
    expect(notice).toContain('150 ficheros');
    expect(notice).toContain('Caduca el');
    expect(button('Revisar los ficheros')!.getAttribute('aria-expanded')).toBe('false');
  });

  it('pages the paths by offset, without gaps or repeats, and keeps the focus on the first new one', async () => {
    await open();
    const first = await review();
    expect([first.request.params.get('offset'), first.request.params.get('limit')]).toEqual(['0', '100']);
    expect(rows()).toHaveLength(100);
    expect(rows()[0].textContent).toContain('Docs / fotos/0.jpg');

    await click('Cargar más');
    const next = await answer('GET', DETAIL, { ...pending(), decidedAt: null, items: items(100, 50) });
    expect(next.request.params.get('offset')).toBe('100');
    expect(rows()).toHaveLength(150);
    expect(new Set(rows().map((r) => r.textContent)).size).toBe(150);
    expect(button('Cargar más')).toBeUndefined();
    expect(document.activeElement).toBe(rows()[100]);
  });

  it('keeps the paths, the button and the focus when the next page fails', async () => {
    await open();
    await review();
    await click('Cargar más');
    await answer('GET', DETAIL, { code: 'invalid_query' }, { status: 400, statusText: 'Bad Request' });
    expect(rows()).toHaveLength(100);
    expect(query('[role="alert"]')).not.toBeNull();
    expect(document.activeElement).toBe(button('Cargar más'));
  });

  it('moves the focus to the paths when retrying the first page removes the button', async () => {
    await open();
    await click('Revisar los ficheros');
    await answer('GET', DETAIL, { code: 'invalid_query' }, { status: 400, statusText: 'Bad Request' });
    await click('Cargar más');
    await answer('GET', DETAIL, { ...pending({ fileCount: 2 }), decidedAt: null, items: items(0, 2) });
    expect(button('Cargar más')).toBeUndefined();
    expect(document.activeElement).toBe(rows()[0]);
  });

  it('cannot send without the box checked, with the number of the server in its label', async () => {
    await open();
    await review();
    expect(checkbox().closest('label')!.textContent!.trim()).toBe('Entiendo que se enviarán 150 ficheros a la papelera');
    expect(button('Enviar a la papelera')!.getAttribute('aria-disabled')).toBe('true');
    await click('Enviar a la papelera');
    backend.expectNone((r) => r.method === 'POST');
    await accept();
    expect(button('Enviar a la papelera')!.getAttribute('aria-disabled')).toBeNull();
  });

  it('confirms once with confirm: true and says how many were sent', async () => {
    await open();
    await review();
    await accept();
    await click('Enviar a la papelera');
    expect(button('Enviar a la papelera')!.getAttribute('aria-disabled')).toBe('true');
    button('Enviar a la papelera')!.click();
    const request = await answer('POST', `${DETAIL}/confirm`, { trashed: 150, skipped: [] });
    expect(request.request.body).toEqual({ confirm: true });
    await answer('GET', LIST, [pending({ state: 'confirmed' })]);
    expect(text(fixture, '[data-testid="pending-result"]')).toContain('150 enviados a la papelera');
    expect(query('[data-testid="pending-notice"]')).toBeNull();
    expect(document.activeElement).toBe(query('[data-testid="pending-result"]'));
  });

  it('groups the skipped files by reason, with an explanation also for an unknown one', async () => {
    await open();
    await review();
    await accept();
    await click('Enviar a la papelera');
    await answer('POST', `${DETAIL}/confirm`, {
      trashed: 145,
      skipped: [
        { nodeId: 'n1', reason: 'seen_by_later_run' },
        { nodeId: 'n2', reason: 'seen_by_later_run' },
        { nodeId: 'n3', reason: 'busy' },
        { nodeId: 'n4', reason: 'brand_new' },
      ],
    });
    await answer('GET', LIST, []);
    const result = text(fixture, '[data-testid="pending-result"]')!;
    expect(result).toContain('145 enviados a la papelera');
    expect(result).toContain('2 · Una Ejecución posterior volvió a ver el fichero en el Dispositivo');
    expect(result).toContain('1 · El fichero estaba ocupado; sigue en su sitio');
    expect(result).toContain('1 · Otro motivo (brand_new)');
    // 150 - 145 - 4: the server does not list the ones that were already gone.
    expect(result).toContain('1 ya no existía o ya estaba en la papelera');
  });

  it('does not look like a success when nothing was sent', async () => {
    await open([pending({ fileCount: 1 })]);
    await review(1, 1);
    expect(checkbox().closest('label')!.textContent!.trim()).toBe('Entiendo que se enviará 1 fichero a la papelera');
    await accept();
    await click('Enviar a la papelera');
    await answer('POST', `${DETAIL}/confirm`, { trashed: 0, skipped: [{ nodeId: 'n0', reason: 'denied' }] });
    await answer('GET', LIST, []);
    const result = query('[data-testid="pending-result"]')!;
    expect(result.textContent).toContain('No se ha enviado ningún fichero a la papelera');
    expect(result.querySelector('.dc-status')).toBeNull();
    expect(result.textContent).toContain('No tienes permiso para enviarlo a la papelera');
  });

  it('rejects without the box and says that nothing was deleted', async () => {
    await open();
    await review();
    expect(root().textContent).toContain('Rechazar no borra nada en el servidor');
    await click('Rechazar');
    await answer('POST', `${DETAIL}/reject`, null, { status: 204, statusText: 'No Content' });
    await answer('GET', LIST, [pending({ state: 'rejected' })]);
    expect(text(fixture, '[data-testid="pending-message"]')).toContain('No se ha borrado nada');
    expect(query('[data-testid="pending-notice"]')).toBeNull();
    expect(document.activeElement).toBe(query('[data-testid="pending-message"]'));
  });

  it('reloads and unchecks the box when the deletion was superseded meanwhile', async () => {
    await open();
    await review();
    await accept();
    await click('Enviar a la papelera');
    await answer('POST', `${DETAIL}/confirm`, { code: 'pending_deletion_not_pending' }, { status: 409, statusText: 'Conflict' });
    await answer('GET', LIST, [pending({ id: 'p2', fileCount: 120 }), pending({ state: 'superseded' })]);
    expect(text(fixture, '[data-testid="pending-message"]')).toBe('Este borrado ya no está pendiente de aprobación');
    expect(text(fixture, '[data-testid="pending-notice"]')).toContain('120 ficheros');
    expect(document.activeElement).toBe(query('[data-testid="pending-notice"] h2'));
    await click('Revisar los ficheros');
    await answer('GET', '/api/backup/pending-deletions/p2', { ...pending({ id: 'p2', fileCount: 120 }), decidedAt: null, items: items(0, 100) });
    expect(checkbox().checked).toBe(false);
  });

  it('says so when the detail shows that it expired', async () => {
    await open();
    await click('Revisar los ficheros');
    await answer('GET', DETAIL, { ...pending({ state: 'expired' }), decidedAt: '2026-12-02T08:00:00Z', items: items(0, 100) });
    await answer('GET', LIST, [pending({ state: 'expired' })]);
    expect(text(fixture, '[data-testid="pending-message"]')).toBe('Este borrado ya no está pendiente de aprobación');
    expect(query('input[type="checkbox"]')).toBeNull();
    expect(document.activeElement).toBe(query('[data-testid="pending-message"]'));
  });

  it('keeps the box and the focus when sending fails for another reason', async () => {
    await open();
    await review();
    await accept();
    await click('Enviar a la papelera');
    await answer('POST', `${DETAIL}/confirm`, { code: 'boom' }, { status: 500, statusText: 'Error' });
    expect(query('[role="alert"]')).not.toBeNull();
    expect(checkbox().checked).toBe(true);
    expect(document.activeElement).toBe(button('Enviar a la papelera'));
  });

  it('says that the pending deletions could not be checked', async () => {
    fixture = TestBed.createComponent(PendingDeletionSection);
    fixture.componentRef.setInput('jobId', 'j1');
    await settle(fixture);
    await answer('GET', LIST, { code: 'boom' }, { status: 500, statusText: 'Error' });
    expect(text(fixture, '[role="alert"]')).toContain('No se pudo consultar si hay borrados pendientes');
  });

  it('drops a read asked for before the user acted on the deletion', async () => {
    await open();
    await review();
    void fixture.componentInstance.reread();
    const stale = expect1('GET', LIST);
    await click('Rechazar');
    stale.flush([]);
    await settle(fixture);
    expect(query('[data-testid="pending-notice"]')).not.toBeNull();
    await answer('POST', `${DETAIL}/reject`, null, { status: 204, statusText: 'No Content' });
    await answer('GET', LIST, []);
  });
});
