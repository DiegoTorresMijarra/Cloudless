import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { SearchResult } from '../../shared/api/node-api';
import { settle } from '../form-testing';
import { SearchBox } from './search-box';
import { SearchPage } from './search-page';
import { detail } from './testing';

const limits = { searchMinChars: 3, zipMaxFiles: 10000, zipMaxBytes: 1024 };
const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

const result = (id: string, name: string, over: Partial<SearchResult> = {}): SearchResult => ({
  id,
  kind: 'file',
  name,
  parentId: 'docs',
  path: [
    { id: 'r', name: 'Lucía' },
    { id: 'docs', name: 'Docs' },
  ],
  current: { size: 10, uploadedAt: '2026-03-05T09:07:00Z' },
  ...over,
});

describe('search (issue 0156)', () => {
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'files/:nodeId/search', component: SearchPage },
          { path: 'files/:nodeId', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  describe('field', () => {
    async function box() {
      const fixture = TestBed.createComponent(SearchBox);
      const terms: string[] = [];
      fixture.componentInstance.term.subscribe((term) => terms.push(term));
      await settle(fixture);
      backend.match('/api/storage/limits').forEach((r) => r.flush({ ...limits, searchMinChars: 4 }));
      await settle(fixture);
      const write = (value: string) => {
        const input = (fixture.nativeElement as HTMLElement).querySelector('input');
        expect(input, 'the search field').not.toBeNull();
        input!.value = value;
        input!.dispatchEvent(new Event('input'));
      };
      return { fixture, terms, write };
    }

    it('reports the term 300 ms after the last key, not one per key', async () => {
      const { terms, write } = await box();

      write('play');
      await wait(200);
      write('playa');
      await wait(200);
      expect(terms).toEqual([]);
      await wait(200);
      expect(terms).toEqual(['playa']);
    });

    it('takes the minimum length from the server and says it instead of searching', async () => {
      const { fixture, terms, write } = await box();

      write('pla');
      await wait(400);
      await settle(fixture);

      expect(terms).toEqual([]);
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('Escribe al menos 4 caracteres');
    });
  });

  describe('results page', () => {
    let harness: RouterTestingHarness;
    const root = () => harness.routeNativeElement as HTMLElement;
    const links = () => [...root().querySelectorAll<HTMLAnchorElement>('[data-testid="result-link"]')];
    const shown = () => root().textContent!.replace(/\s+/g, ' ');
    const searches = () => backend.match((r) => r.url === '/api/nodes/r/search');

    async function open(q: string): Promise<void> {
      harness = await RouterTestingHarness.create();
      await harness.navigateByUrl(`/files/r/search?q=${q}`);
      await answerContext();
    }

    async function answerContext(): Promise<void> {
      await settle(harness.fixture);
      backend.match('/api/nodes/r').forEach((r) => r.flush(detail('r', [{ id: 'r', name: 'Lucía' }])));
      backend.match('/api/storage/limits').forEach((r) => r.flush(limits));
      await settle(harness.fixture);
    }

    async function answer(request: TestRequest, items: SearchResult[], nextCursor: string | null = null): Promise<void> {
      request.flush({ items, nextCursor });
      await settle(harness.fixture);
    }

    function theSearch(): TestRequest {
      const [request, ...others] = searches();
      expect(request, 'a search request').toBeDefined();
      expect(others).toEqual([]);
      return request;
    }

    it('lists name, trimmed path and a link to the containing folder with the element selected, and announces the count', async () => {
      await open('playa');
      const request = theSearch();
      expect(request.request.params.get('q')).toBe('playa');

      await answer(request, [
        result('a', 'playa.txt'),
        result('b', 'Playa 2023.jpg', { parentId: 'v', path: [{ id: 'r', name: 'Lucía' }, { hidden: true }, { id: 'v', name: 'Viajes' }] }),
      ]);

      expect(links().map((a) => a.getAttribute('href'))).toEqual(['/files/docs?selected=a', '/files/v?selected=b']);
      expect(links()[1].textContent!.replace(/\s+/g, ' ')).toContain('Lucía / … / Viajes');
      expect(root().querySelector('[aria-live]')?.textContent).toContain('2 resultados');
    });

    it('does not search a term shorter than the minimum', async () => {
      await open('pl');

      expect(searches()).toEqual([]);
      expect(shown()).toContain('Escribe al menos 3 caracteres');
    });

    it('asks for the next page after an empty one: neither the end nor «Sin resultados»', async () => {
      await open('playa');
      await answer(theSearch(), [], 'c1');

      expect(shown()).not.toContain('Sin resultados');
      const next = theSearch();
      expect(next.request.params.get('cursor')).toBe('c1');
      await answer(next, [result('a', 'playa.txt')]);

      expect(links()).toHaveLength(1);
    });

    it('says «Sin resultados» when the last page leaves nothing', async () => {
      await open('playa');
      await answer(theSearch(), []);

      expect(shown()).toContain('Sin resultados');
    });

    it('ignores the answer of an earlier term', async () => {
      await open('playa');
      const old = theSearch();
      await TestBed.inject(Router).navigateByUrl('/files/r/search?q=monte');
      await answerContext();
      const fresh = theSearch();
      await answer(fresh, [result('m', 'monte.txt')]);
      if (!old.cancelled) await answer(old, [result('a', 'playa.txt')]);

      expect(links().map((a) => a.getAttribute('href'))).toEqual(['/files/docs?selected=m']);
    });
  });
});
