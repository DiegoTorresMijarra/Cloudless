import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';
import { appRoutes, routes } from './app.routes';
import { BROWSER_SHELL, SHELL, ShellState } from './shared/native/shell';

const native: ShellState = { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local' };

describe('routes of the start (issue 0244)', () => {
  const paths = (shell: ShellState) => appRoutes(shell).map((route) => route.path);

  it('in the browser are those of the application, without /setup/server', () => {
    expect(appRoutes(BROWSER_SHELL)).toBe(routes);
    expect(paths(BROWSER_SHELL)).not.toContain('setup/server');
  });

  it('without a server only offer /setup/server', () => {
    expect(appRoutes({ ...native, apiBaseUrl: '', configured: false })).toMatchObject([
      { path: 'setup/server' },
      { path: '**', redirectTo: 'setup/server' },
    ]);
  });

  it('in the configured app add /setup/server', () => {
    expect(paths(native)).toEqual(['setup/server', ...routes.map((route) => route.path)]);
  });

  it('load nothing when the start failed', () => {
    expect(paths({ ...native, failure: 'unknown' })).toEqual(['**']);
  });

  it('show the error screen instead of the router', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: SHELL, useValue: { ...native, failure: 'bridge_unsupported' } }] });
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('router-outlet')).toBeNull();
    expect(element.textContent).toContain('Android System WebView');
  });
});
