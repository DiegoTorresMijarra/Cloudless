import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ApprovalCounter } from './approval-counter';

const URL = '/api/approvals/summary';

describe('ApprovalCounter (issue 0292)', () => {
  let counter: ApprovalCounter;
  let backend: HttpTestingController;
  let visibility: DocumentVisibilityState;

  const show = (state: DocumentVisibilityState) => {
    visibility = state;
    document.dispatchEvent(new Event('visibilitychange'));
  };
  const answer = (pending: number) => backend.expectOne(URL).flush({ pending, rejectedBySuperadmin: 0 });

  beforeEach(() => {
    vi.useFakeTimers();
    visibility = 'visible';
    vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility);
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    counter = TestBed.inject(ApprovalCounter);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    counter.watch(null);
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('asks on start and every 60 s, without overlapping requests', () => {
    counter.watch('u1');
    const first = backend.expectOne(URL);
    vi.advanceTimersByTime(120_000);
    backend.expectNone(URL);
    first.flush({ pending: 2, rejectedBySuperadmin: 0 });
    expect(counter.pending()).toBe(2);
    vi.advanceTimersByTime(60_000);
    answer(3);
    expect(counter.pending()).toBe(3);
  });

  it('stops while the tab is hidden and asks again when it comes back', () => {
    counter.watch('u1');
    answer(1);
    show('hidden');
    vi.advanceTimersByTime(300_000);
    backend.expectNone(URL);
    show('visible');
    answer(4);
    expect(counter.pending()).toBe(4);
  });

  it('stops on sign out and never shows the number of the previous account', () => {
    counter.watch('u1');
    answer(5);
    vi.advanceTimersByTime(60_000);
    const late = backend.expectOne(URL);
    counter.watch('u2');
    expect(counter.pending()).toBe(0);
    if (!late.cancelled) late.flush({ pending: 5, rejectedBySuperadmin: 0 });
    expect(counter.pending()).toBe(0);
    answer(1);
    counter.watch(null);
    expect(counter.pending()).toBe(0);
    vi.advanceTimersByTime(300_000);
    show('visible');
    backend.expectNone(URL);
  });

  it('asks again after a decision even with a request under way, and ignores errors', () => {
    counter.watch('u1');
    counter.refresh();
    answer(2);
    backend.expectOne(URL).flush(null, { status: 500, statusText: 'x' });
    expect(counter.pending()).toBe(2);
  });

  it('keeps the unseen rejections of the superadmin apart and forgets them with the account (issue 0306)', () => {
    counter.watch('u1');
    backend.expectOne(URL).flush({ pending: 1, rejectedBySuperadmin: 2 });
    expect(counter.rejectedBySuperadmin()).toBe(2);
    counter.watch(null);
    expect(counter.rejectedBySuperadmin()).toBe(0);
  });
});
