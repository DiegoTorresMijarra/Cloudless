import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { AuthService } from '../../core/auth/auth.service';
import { Selection } from '../../core/upload/dropped-items';
import { UploadIntake } from '../../core/upload/upload-intake';
import { UploadQueue } from '../../core/upload/upload-queue';
import { settle } from '../form-testing';
import { FolderPage } from './folder-page';
import { detail } from './testing';

describe('folder page uploads (issue 0158)', () => {
  const added: [string, string[]][] = [];
  const completed = new Subject<string>();
  const online = signal(true);

  async function open(actions: string[]) {
    added.length = 0;
    online.set(true);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'files/:nodeId', component: FolderPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
        { provide: UploadQueue, useValue: { completed } },
        { provide: UploadIntake, useValue: { add: async (id: string, s: Selection) => void added.push([id, s.files.map((f) => f.path)]) } },
        { provide: ConnectivityService, useValue: { online, reportNoResponse: () => {}, reportResponse: () => {} } },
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

  it('does not read the folder once per finished file (issue 0159)', async () => {
    const { backend, harness } = await open(['read', 'write']);

    for (let i = 0; i < 5; i++) completed.next('d');
    await settle(harness.fixture);

    expect(backend.match((r) => r.url === '/api/nodes/d/children')).toHaveLength(1);
  });

  const drag = (host: HTMLElement, type: string, types = ['Files']) => {
    const event = new Event(type, { bubbles: true, cancelable: true });
    const file = new File(['x'], 's.txt');
    Object.defineProperty(event, 'dataTransfer', { value: { types, dropEffect: '', items: [{ kind: 'file', webkitGetAsEntry: () => null, getAsFile: () => file }] } });
    host.querySelector('[data-testid="drop-zone"]')!.dispatchEvent(event);
    return event;
  };

  it('offers "Subir carpeta" with a folder input (issue 0159)', async () => {
    const { host } = await open(['read', 'write']);
    const input = host.querySelector('input[data-testid="upload-folder-input"]') as HTMLInputElement | null;
    expect(input?.hasAttribute('webkitdirectory')).toBe(true);
    expect([...host.querySelectorAll('button')].map((b) => b.textContent?.trim())).toContain('Subir carpeta');
  });

  it('takes files dropped on the open folder with write', async () => {
    const { host, harness } = await open(['read', 'write']);

    expect(drag(host, 'dragover').defaultPrevented).toBe(true);
    drag(host, 'drop');
    await settle(harness.fixture);

    expect(added).toEqual([['d', ['s.txt']]]);
  });

  it.each([
    ['without write', ['read'], true, ['Files']],
    ['without connection', ['read', 'write'], false, ['Files']],
    ['for something that is not a file', ['read', 'write'], true, ['text/plain']],
  ])('is no drop zone %s', async (_name, actions, connected, types) => {
    const { host, harness } = await open(actions);
    online.set(connected);
    await settle(harness.fixture);

    expect(drag(host, 'dragover', types).defaultPrevented).toBe(false);
    drag(host, 'drop', types);
    await settle(harness.fixture);
    expect(added).toEqual([]);
  });
});
