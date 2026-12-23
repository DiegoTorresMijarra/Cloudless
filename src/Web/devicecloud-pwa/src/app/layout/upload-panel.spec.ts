import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { UploadIntake } from '../core/upload/upload-intake';
import { UploadItem, UploadQueue, UploadSummary } from '../core/upload/upload-queue';
import { UploadPanel } from './upload-panel';

class ComponentFixtureRef {
  fixture: ComponentFixture<UploadPanel> | null = null;
}

const item = (name: string, over: Partial<UploadItem> = {}): UploadItem => ({
  key: name, parentId: 'p', name, size: 2048, sent: 1024, state: 'uploading', message: null, canRetry: false, finalName: null, ...over,
});

describe('UploadPanel (issue 0158)', () => {
  const items = signal<readonly UploadItem[]>([]);
  const summary = signal<UploadSummary>({ total: 3, done: 1, failed: 1, cancelled: 0, skipped: 0, totalBytes: 6144, sentBytes: 4096, bytesPerSecond: 1024, secondsLeft: 2 });
  const calls: string[] = [];
  const record = (name: string) => (key?: string) => void calls.push(key ? `${name} ${key}` : name);

  async function render(cancel: (key: string) => void = record('cancel')) {
    calls.length = 0;
    TestBed.configureTestingModule({
      providers: [
        ComponentFixtureRef,
        { provide: UploadIntake, useValue: { resolve: record('resolve') } },
        {
          provide: UploadQueue,
          useValue: { items, summary, pause: record('pause'), resume: record('resume'), cancel, retry: record('retry'),
            pauseAll: record('pauseAll'), resumeAll: record('resumeAll'), cancelAll: record('cancelAll'), clearFinished: record('clear') },
        },
      ],
    });
    const fixture = TestBed.createComponent(UploadPanel);
    TestBed.inject(ComponentFixtureRef).fixture = fixture;
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }
  const press = (host: HTMLElement, label: string) => (host.querySelector(`button[aria-label="${label}"]`) as HTMLButtonElement).click();

  it('is not there with an empty queue', async () => {
    items.set([]);
    expect((await render()).textContent?.trim()).toBe('');
  });

  it('shows progress, totals and the actions of each file', async () => {
    // Without layout the virtual list draws two rows.
    items.set([item('a.pdf'), item('c.txt', { state: 'failed', message: 'Falló', canRetry: true })]);

    const host = await render();

    const bar = host.querySelector('progress[aria-label="Progreso de a.pdf"]') as HTMLProgressElement;
    expect([bar.value, bar.max]).toEqual([1024, 2048]);
    expect(host.textContent).toContain('1 de 3 ficheros');
    expect(host.textContent).toContain('1 KB/s');
    expect(host.textContent).toContain('Falló');
    press(host, 'Pausar a.pdf');
    press(host, 'Cancelar a.pdf');
    press(host, 'Reintentar c.txt');
    items.set([item('b.jpg', { state: 'paused' })]);
    await TestBed.inject(ComponentFixtureRef).fixture!.whenStable();
    press(host, 'Reanudar b.jpg');
    expect(calls).toEqual(['pause a.pdf', 'cancel a.pdf', 'retry c.txt', 'resume b.jpg']);
  });

  it('offers no retry when it cannot help', async () => {
    items.set([item('a', { state: 'failed', message: 'x' })]);
    const host = await render();

    expect(host.querySelector('button[aria-label="Reintentar a"]')).toBeNull();
    expect(host.querySelector('button[aria-label="Quitar a"]')).not.toBeNull();
  });

  it('asks again for a conflict instead of retrying, and counts the omitted ones', async () => {
    items.set([item('a', { state: 'conflict', canRetry: true })]);
    summary.update((s) => ({ ...s, skipped: 2 }));
    const host = await render();

    press(host, 'Reintentar a');

    expect(calls).toEqual(['resolve a']);
    expect(host.textContent).toContain('2 omitidos');
  });

  it('is there when everything was omitted', async () => {
    items.set([]);
    summary.set({ total: 0, done: 0, failed: 0, cancelled: 0, skipped: 3, totalBytes: 0, sentBytes: 0, bytesPerSecond: null, secondsLeft: null });

    expect((await render()).textContent).toContain('3 omitidos');
  });

  it('gives no time left while nothing advances', async () => {
    items.set([item('a')]);
    summary.set({ total: 1, done: 0, failed: 0, cancelled: 0, skipped: 0, totalBytes: 2048, sentBytes: 0, bytesPerSecond: 0, secondsLeft: null });

    expect((await render()).textContent).not.toContain('quedan');
  });

  it('draws only the rows in view of a long queue (issue 0159)', async () => {
    items.set(Array.from({ length: 500 }, (_, i) => item(`f${i}`)));
    const host = await render();

    const rows = host.querySelectorAll('[role="listitem"]').length;
    expect(rows).toBeGreaterThan(0);
    expect(rows).toBeLessThan(50);
  });

  it('moves the focus to the next row, or to the title, after removing one (issue 0159)', async () => {
    items.set([item('a', { state: 'done' }), item('b')]);
    const host = await render((key) => items.update((all) => all.filter((i) => i.key !== key)));
    const fixture = TestBed.inject(ComponentFixtureRef).fixture!;

    for (const [label, expected] of [['Quitar a', 'Cancelar b'], ['Cancelar b', 'Subidas']]) {
      (host.querySelector(`button[aria-label="${label}"]`) as HTMLButtonElement).focus();
      press(host, label);
      await fixture.whenStable();
      const focused = document.activeElement as HTMLElement;
      expect(focused.getAttribute('aria-label') ?? focused.textContent?.trim()).toBe(expected);
    }
  });
});
