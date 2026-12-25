import { afterEach, describe, expect, it, vi } from 'vitest';
import { appConfig } from './app.config';
import { ShellState } from './shared/native/shell';

describe('appConfig and the service worker (app-android.md section 3.2)', () => {
  const createPolicy = vi.fn(() => ({ createScriptURL: (url: string) => url }));
  const build = (shell: Partial<ShellState>) => {
    vi.stubGlobal('trustedTypes', { createPolicy });
    appConfig(shell as ShellState);
  };

  afterEach(() => {
    vi.unstubAllGlobals();
    createPolicy.mockClear();
  });

  it('creates no Trusted Types policy in the app, whose CSP allows only the ones of Angular', () => {
    build({ native: true, serverUrls: ['https://nas.local:8443'] } as Partial<ShellState>);

    expect(createPolicy).not.toHaveBeenCalled();
  });

  it('registers through the devicecloud-sw policy in the browser', () => {
    build({ native: false });

    expect(createPolicy).toHaveBeenCalledExactlyOnceWith('devicecloud-sw', expect.anything());
  });
});
