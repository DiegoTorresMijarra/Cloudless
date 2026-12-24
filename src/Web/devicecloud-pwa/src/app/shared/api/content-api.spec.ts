import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { API_BASE_URL } from './api-base-url';
import { ContentApi } from './content-api';

describe('ticket URLs (issue 0244)', () => {
  it.each([
    ['https://nas.local:8443', 'https://nas.local:8443/api/content/t1'],
    ['', '/api/content/t1'],
  ])('with API base «%s»', async (base, expected) => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), { provide: API_BASE_URL, useValue: base }] });
    const api = TestBed.inject(ContentApi);
    const backend = TestBed.inject(HttpTestingController);
    const ticket = firstValueFrom(api.ticket('n1', 'inline'));
    backend.expectOne('/api/nodes/n1/content-tickets').flush({ url: '/api/content/t1', disposition: 'inline', contentType: 'video/mp4', expiresAt: 'x' });
    const zip = firstValueFrom(api.zipTicket('n1'));
    backend.expectOne('/api/nodes/n1/zip-tickets').flush({ url: '/api/content/t1', fileCount: 1, totalBytes: 1, expiresAt: 'x' });
    expect((await ticket).url).toBe(expected);
    expect((await zip).url).toBe(expected);
  });
});
