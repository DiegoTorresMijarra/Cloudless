import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { onRevisit } from './revisit';

const reread = vi.fn();

@Component({ template: '' })
class Host {
  constructor() {
    onRevisit(reread);
  }
}

describe('onRevisit', () => {
  let now = 0;

  beforeEach(async () => {
    now = 10_000;
    vi.spyOn(performance, 'now').mockImplementation(() => now);
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'x', component: Host }])] });
    await RouterTestingHarness.create('/x');
    reread.mockClear();
  });

  afterEach(() => vi.restoreAllMocks());

  const front = () => document.dispatchEvent(new Event('visibilitychange'));
  const tap = () => TestBed.inject(Router).navigateByUrl('/x', { onSameUrlNavigation: 'reload' });

  it('reads once when a tapped notification brings the app to the front and navigates', async () => {
    front();
    now += 200;
    await tap();
    expect(reread).toHaveBeenCalledTimes(1);
  });

  it('also when the navigation is heard first', async () => {
    await tap();
    front();
    expect(reread).toHaveBeenCalledTimes(1);
  });

  it('reads again on a later visit', () => {
    front();
    now += 5_000;
    front();
    expect(reread).toHaveBeenCalledTimes(2);
  });
});
