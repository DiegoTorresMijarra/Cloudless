import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Downloads } from './downloads';
import { itemMenu } from './item-menu';
import { file, folder } from './testing';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('downloads (issue 0157)', () => {
  let backend: HttpTestingController;
  let downloads: Downloads;
  let navigations: { href: string | null; download: boolean }[];
  const dialogs = { open: vi.fn(async (..._args: unknown[]) => undefined) };
  const errors = { notify: vi.fn() };

  beforeEach(() => {
    navigations = [];
    dialogs.open.mockClear();
    errors.notify.mockClear();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      navigations.push({ href: this.getAttribute('href'), download: this.hasAttribute('download') });
    });
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
        { provide: ErrorNotifier, useValue: errors },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    downloads = TestBed.inject(Downloads);
  });

  afterEach(() => vi.restoreAllMocks());

  it('asks for the ticket of the chosen Version (issue 0160)', async () => {
    const done = downloads.file('n1', 'v2');
    const request = backend.expectOne('/api/nodes/n1/content-tickets');
    expect(request.request.body).toEqual({ versionId: 'v2', disposition: 'attachment' });
    request.flush({ url: '/api/content/t', expiresAt: '2030-01-01T00:00:00Z', contentType: 'text/plain' });
    await done;
  });

  it('asks for a new attachment ticket each time and follows it in a hidden link with download', async () => {
    for (const url of ['/api/content/one', '/api/content/two']) {
      const done = downloads.file('f');
      const [request] = backend.match('/api/nodes/f/content-tickets');
      expect(request, 'a ticket request').toBeDefined();
      expect(request.request.body).toEqual({ disposition: 'attachment' });
      request.flush({ url, disposition: 'attachment', contentType: 'text/html', expiresAt: '2030-01-01T00:00:00Z' });
      await done;
    }

    expect(navigations).toEqual([
      { href: '/api/content/one', download: true },
      { href: '/api/content/two', download: true },
    ]);
    expect(document.querySelector('a[download]')).toBeNull();
  });

  async function zip(status: number, body: object): Promise<void> {
    const done = downloads.zip('d');
    const [request] = backend.match('/api/nodes/d/zip-tickets');
    expect(request, 'a ZIP ticket request').toBeDefined();
    request.flush(body, { status, statusText: String(status) });
    await done;
    await tick();
  }

  const dialogMessage = () => (dialogs.open.mock.calls[0]?.[1] as { data: { message: string } } | undefined)?.data.message;

  it('follows the ZIP ticket', async () => {
    await zip(201, { url: '/api/content/z', fileCount: 3, totalBytes: 10, expiresAt: '2030-01-01T00:00:00Z' });

    expect(navigations).toEqual([{ href: '/api/content/z', download: true }]);
  });

  it('explains the limits of a folder that is too large for a ZIP and suggests the export', async () => {
    await zip(413, { code: 'zip_too_large', fileCount: 101, totalBytes: 2 * 1024 ** 3, maxFiles: 100, maxBytes: 20 * 1024 ** 3 });

    expect(dialogMessage()).toBe(
      'La carpeta tiene al menos 101 ficheros y 2 GB; el máximo para descargar en ZIP es 100 ficheros y 20 GB. Para copias grandes, usa el export a disco.',
    );
    expect(navigations).toEqual([]);
  });

  it('explains a folder too large to be checked', async () => {
    await zip(413, { code: 'zip_scan_limit_exceeded', scanned: 1, maxScan: 1 });

    expect(dialogMessage()).toContain('La carpeta es demasiado grande para revisarla; usa el export a disco');
  });

  it('reports the other errors as notices', async () => {
    await zip(429, { code: 'too_many_zip_downloads' });

    expect(dialogs.open).not.toHaveBeenCalled();
    expect(errors.notify).toHaveBeenCalledTimes(1);
  });

  it('offers preview and download only with read, disabled without connection', () => {
    const ids = (items: ReturnType<typeof itemMenu>) => items.map((i) => i.id);
    expect(ids(itemMenu(file('a'), new Set(['read'])))).toEqual(['open', 'preview', 'download']);
    expect(ids(itemMenu(folder('d'), new Set(['read'])))).toEqual(['open', 'zip']);
    expect(ids(itemMenu(file('a'), new Set(['move'])))).toEqual(['open', 'rename', 'move']);
    expect(itemMenu(file('a'), new Set(['read']), false).filter((i) => i.disabled).map((i) => i.id)).toEqual(['preview', 'download']);
    expect(itemMenu(folder('d'), new Set(['read']), false).filter((i) => i.disabled).map((i) => i.id)).toEqual(['zip']);
  });
});
