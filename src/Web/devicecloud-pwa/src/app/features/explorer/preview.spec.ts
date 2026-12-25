import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { settle } from '../form-testing';
import { previewKind } from './preview-kind';
import { PreviewData, PreviewPanel } from './preview-panel';

const item = (id: string, name: string) => ({ id, name, versionId: `v-${id}` });
const webp = () => new Blob(['x'], { type: 'image/webp' });
const ticket = (url: string, contentType: string, disposition = 'inline') => ({ url, contentType, disposition, expiresAt: '2030-01-01T00:00:00Z' });

describe('preview by type (issue 0157)', () => {
  it.each([
    ['image/jpeg', 'image'],
    ['image/png', 'image'],
    ['image/webp', 'image'],
    ['video/mp4', 'video'],
    ['video/webm', 'video'],
    ['audio/mpeg', 'audio'],
    ['audio/wav', 'audio'],
    ['application/pdf', 'pdf'],
    ['image/svg+xml', 'download'],
    ['text/html', 'download'],
    ['application/octet-stream', 'download'],
  ])('%s -> %s', (contentType, kind) => expect(previewKind(contentType)).toBe(kind));
});

describe('preview panel (issue 0157)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<PreviewPanel>;
  let created: Blob[];
  let revoked: string[];

  beforeEach(() => {
    created = [];
    revoked = [];
    vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => `blob:${created.push(blob as Blob)}`);
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation((url) => void revoked.push(url));
  });

  afterEach(() => vi.restoreAllMocks());

  async function open(data: PreviewData, shell = BROWSER_SHELL): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
        { provide: SHELL, useValue: shell },
        { provide: DIALOG_DATA, useValue: data },
        { provide: DialogRef, useValue: { close: () => undefined } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PreviewPanel);
    await settle(fixture);
  }

  const element = <T extends Element = HTMLElement>(id: string) => (fixture.nativeElement as HTMLElement).querySelector<T>(`[data-testid="${id}"]`);
  const shown = () => (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');

  /** Answers the pending ticket and thumbnail requests until the panel stops asking. */
  async function serve(types: Record<string, string>): Promise<void> {
    for (let round = 0; round < 10; round++) {
      await settle(fixture);
      const tickets = backend.match((r) => r.url.endsWith('/content-tickets'));
      const thumbnails = backend.match((r) => r.url.endsWith('/thumbnail'));
      if (!tickets.length && !thumbnails.length) return;
      for (const request of tickets) {
        const id = request.request.url.split('/')[3];
        request.flush(ticket(`/api/content/t-${id}`, types[id]));
      }
      for (const request of thumbnails) {
        expect(request.request.params.get('size')).toBe('m');
        request.flush(webp());
      }
    }
  }

  const click = async (id: string) => {
    const button = element<HTMLButtonElement>(id);
    expect(button, id).not.toBeNull();
    button!.click();
    await settle(fixture);
  };

  it('shows the M thumbnail and goes through the images of the folder, skipping what is not one', async () => {
    const types = { a: 'image/jpeg', p: 'application/pdf', b: 'image/png', c: 'image/webp' };
    await open({ items: [item('a', 'a.jpg'), item('p', 'foto.jpg'), item('b', 'b.bin'), item('c', 'c.jpg')], id: 'a' });
    await serve(types);
    const source = () => element<HTMLImageElement>('preview-image')?.getAttribute('src');
    const title = () => (fixture.nativeElement as HTMLElement).querySelector('h2')?.textContent?.trim();

    expect([title(), source()?.startsWith('blob:')]).toEqual(['a.jpg', true]);
    expect(element<HTMLButtonElement>('preview-prev')?.disabled).toBe(true);

    await click('preview-next');
    await serve(types);
    expect(title()).toBe('b.bin');
    await click('preview-next');
    await serve(types);
    expect(title()).toBe('c.jpg');
    expect(element<HTMLButtonElement>('preview-next')?.disabled).toBe(true);
  });

  it('asks for the tickets and the thumbnail of an older Version, without a gallery (issue 0160)', async () => {
    await open({ items: [item('a', 'a.jpg')], id: 'a', versioned: true });
    const first = backend.expectOne('/api/nodes/a/content-tickets');
    expect(first.request.body).toEqual({ versionId: 'v-a', disposition: 'inline' });
    first.flush(ticket('/api/content/t-a', 'image/jpeg'));
    await settle(fixture);
    const thumbnail = backend.expectOne((r) => r.url === '/api/nodes/a/thumbnail');
    expect(thumbnail.request.params.get('versionId')).toBe('v-a');
    thumbnail.flush(webp());
    await settle(fixture);

    expect(element('preview-prev')).toBeNull();
    expect(element('preview-next')).toBeNull();
    await click('preview-download');
    expect(backend.expectOne('/api/nodes/a/content-tickets').request.body).toEqual({ versionId: 'v-a', disposition: 'attachment' });
  });

  it('asks again with the Version when the ticket of a video expired (issue 0160)', async () => {
    await open({ items: [item('v', 'v.mp4')], id: 'v', versioned: true });
    backend.expectOne('/api/nodes/v/content-tickets').flush(ticket('/api/content/t-v', 'video/mp4'));
    await settle(fixture);
    element('preview-video')!.dispatchEvent(new Event('error'));
    await settle(fixture);
    backend.expectOne({ method: 'HEAD', url: '/api/content/t-v' }).flush(null, { status: 404, statusText: 'Not Found' });

    await vi.waitFor(() => expect(backend.match('/api/nodes/v/content-tickets').map((r) => r.request.body.versionId)).toEqual(['v-v']));
  });

  it('creates object URLs only from WebP thumbnails and revokes them on change and close', async () => {
    const types = { a: 'image/jpeg', b: 'image/jpeg' };
    await open({ items: [item('a', 'a.jpg'), item('b', 'b.jpg')], id: 'a' });
    await serve(types);
    const first = element('preview-image')?.getAttribute('src');

    await click('preview-next');
    await serve(types);
    expect(revoked).toContain(first);
    const second = element('preview-image')?.getAttribute('src');
    fixture.destroy();

    expect(revoked).toContain(second);
    expect(created.map((blob) => blob.type).filter((type) => type !== 'image/webp')).toEqual([]);
    expect([...created.keys()].map((i) => `blob:${i + 1}`).filter((url) => !revoked.includes(url))).toEqual([]);
  });

  it('does not make an object URL of anything that is not a WebP, and offers the download', async () => {
    await open({ items: [item('a', 'a.jpg')], id: 'a' });
    backend.match((r) => r.url.endsWith('/content-tickets')).forEach((r) => r.flush(ticket('/api/content/t', 'image/jpeg')));
    await settle(fixture);
    backend.match((r) => r.url.endsWith('/thumbnail')).forEach((r) => r.flush(new Blob(['<svg/>'], { type: 'image/svg+xml' })));
    await settle(fixture);

    expect(created).toEqual([]);
    expect(element('preview-download')).not.toBeNull();
    expect(element('preview-image')).toBeNull();
  });

  it('offers only «Descargar» for what has no preview, without showing anything of it', async () => {
    await open({ items: [item('h', 'pagina.html')], id: 'h' });
    await serve({ h: 'text/html' });

    expect(element('preview-download')?.textContent ?? '').toContain('Descargar');
    expect((fixture.nativeElement as HTMLElement).querySelector('img, video, audio, iframe, object, embed')).toBeNull();
    backend.verify();
  });

  it('opens a PDF in a new tab without access to the PWA', async () => {
    await open({ items: [item('p', 'informe')], id: 'p' });
    await serve({ p: 'application/pdf' });

    const link = element<HTMLAnchorElement>('preview-pdf');
    expect(link?.getAttribute('href')).toBe('/api/content/t-p');
    expect([link?.target, link?.rel]).toEqual(['_blank', 'noopener']);
  });

  it.each([
    ['image/jpeg', 'preview-image'],
    ['video/mp4', 'preview-video'],
    ['audio/mpeg', 'preview-audio'],
  ])('loads %s with crossorigin="anonymous" (issue 0244)', async (type, testid) => {
    await open({ items: [item('a', 'a')], id: 'a' });
    await serve({ a: type });
    expect(element(testid)?.getAttribute('crossorigin')).toBe('anonymous');
  });

  it('in the Android app sends a PDF to the system browser, whatever the WebView says (issue 0244)', async () => {
    Object.defineProperty(navigator, 'pdfViewerEnabled', { configurable: true, value: false });
    try {
      await open({ items: [item('p', 'informe')], id: 'p' }, { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local' });
      await serve({ p: 'application/pdf' });

      const link = element<HTMLAnchorElement>('preview-pdf');
      expect(link?.getAttribute('href')).toBe('https://nas.local/api/content/t-p');
      expect(link?.target).toBe('_blank');
    } finally {
      delete (navigator as { pdfViewerEnabled?: boolean }).pdfViewerEnabled;
    }
  });

  it('offers the download of a PDF when the browser has no viewer', async () => {
    Object.defineProperty(navigator, 'pdfViewerEnabled', { configurable: true, value: false });
    try {
      await open({ items: [item('p', 'informe')], id: 'p' });
      await serve({ p: 'application/pdf' });

      expect(element('preview-pdf')).toBeNull();
      expect(element('preview-download')).not.toBeNull();
    } finally {
      delete (navigator as { pdfViewerEnabled?: boolean }).pdfViewerEnabled;
    }
  });

  describe('expired ticket', () => {
    const player = () => element<HTMLMediaElement>('preview-video')!;

    async function openVideo(): Promise<void> {
      await open({ items: [item('v', 'v.mp4')], id: 'v' });
      backend.match((r) => r.url.endsWith('/content-tickets')).forEach((r) => r.flush(ticket('/api/content/one', 'video/mp4')));
      await settle(fixture);
      expect(player()?.getAttribute('src')).toBe('/api/content/one');
      expect(player().getAttribute('preload')).toBe('metadata');
    }

    async function fail(status: number): Promise<void> {
      player().dispatchEvent(new Event('error'));
      await settle(fixture);
      const probe = backend.expectOne((r) => r.method === 'HEAD');
      if (status === 200) probe.flush(null);
      else probe.flush(null, { status, statusText: 'Not Found' });
      await settle(fixture);
    }

    const retries = () => backend.match((r) => r.url.endsWith('/content-tickets'));

    it('asks for another one and goes on from the same position', async () => {
      await openVideo();
      player().currentTime = 1234;

      await fail(404);
      const [again] = retries();
      again.flush(ticket('/api/content/two', 'video/mp4'));
      await settle(fixture);
      expect(player().getAttribute('src')).toBe('/api/content/two');
      player().currentTime = 0;
      player().dispatchEvent(new Event('loadedmetadata'));

      expect(player().currentTime).toBe(1234);
    });

    it('tries once: a second failure says that it cannot be read', async () => {
      await openVideo();
      await fail(404);
      retries()[0].flush(ticket('/api/content/two', 'video/mp4'));
      await settle(fixture);
      await fail(404);

      expect(retries()).toEqual([]);
      expect(shown()).toContain('No existe o no tienes acceso');
    });

    it('says it too when the other ticket is refused', async () => {
      await openVideo();
      await fail(404);
      retries()[0].flush({ code: 'node_not_found' }, { status: 404, statusText: 'Not Found' });
      await settle(fixture);

      expect(shown()).toContain('No existe o no tienes acceso');
    });

    it('does not ask again for content the browser cannot play: the ticket still answers', async () => {
      await openVideo();
      await fail(200);

      expect(retries()).toEqual([]);
      expect(shown()).toContain('El navegador no puede reproducir este fichero');
      expect(element('preview-download')).not.toBeNull();
    });
  });
});
