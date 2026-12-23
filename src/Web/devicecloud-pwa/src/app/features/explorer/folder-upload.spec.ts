import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { UploadQueue } from '../../core/upload/upload-queue';
import { settle } from '../form-testing';
import { FolderPage } from './folder-page';
import { detail } from './testing';

describe('folder page uploads (issue 0158)', () => {
  const added: [string, string[]][] = [];
  const completed = new Subject<string>();

  async function open(actions: string[]) {
    added.length = 0;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'files/:nodeId', component: FolderPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
        { provide: UploadQueue, useValue: { completed, add: (id: string, files: File[]) => added.push([id, files.map((f) => f.name)]) } },
      ],
    });
    const backend = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/files/d');
    backend.expectOne('/api/nodes/d').flush(detail('d', [{ id: 'd', name: 'Docs' }]));
    await settle(harness.fixture);
    backend.expectOne('/api/nodes/d/permissions/mine').flush({ actions });
    backend.expectOne((r) => r.url === '/api/nodes/d/children').flush({ items: [], nextCursor: null });
    await settle(harness.fixture);
    const host = harness.routeNativeElement as HTMLElement;
    const button = [...host.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Subir ficheros');
    return { backend, harness, host, button };
  }

  it('offers "Subir ficheros" with write and queues what is chosen in this folder', async () => {
    const { host, button } = await open(['read', 'write']);
    const input = host.querySelector('input[type="file"]') as HTMLInputElement;
    expect(button).toBeDefined();
    expect(input.multiple).toBe(true);
    const click = vi.spyOn(input, 'click').mockImplementation(() => {});

    button!.click();
    Object.defineProperty(input, 'files', { configurable: true, value: [new File(['x'], 'a.pdf')] });
    input.dispatchEvent(new Event('change'));

    expect(click).toHaveBeenCalled();
    expect(added).toEqual([['d', ['a.pdf']]]);
  });

  it('offers nothing without write', async () => {
    const { host, button } = await open(['read']);

    expect(button).toBeUndefined();
    expect(host.querySelector('input[type="file"]')).toBeNull();
  });

  it('reads the folder again only when the upload was to it', async () => {
    const { backend, harness } = await open(['read', 'write']);

    completed.next('other');
    await settle(harness.fixture);
    backend.expectNone('/api/nodes/d');
    completed.next('d');
    await settle(harness.fixture);

    expect(backend.match((r) => r.url.startsWith('/api/nodes/d')).length).toBeGreaterThan(0);
  });
});
