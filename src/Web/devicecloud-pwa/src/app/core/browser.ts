import { InjectionToken } from '@angular/core';

/** Full-page navigation and fragment handling, behind a token so that components can be tested. */
export interface BrowserLocation {
  /** Loads the page again (a new version of the PWA). */
  reload(): void;
  /** Leaves the SPA for a server URL of the same origin (for example `/connect/authorize`). */
  assign(url: string): void;
  /** Fragment without the leading `#`. */
  hash(): string;
  /** Removes the fragment from the address bar and the history entry. */
  clearHash(): void;
}

export const BROWSER_LOCATION = new InjectionToken<BrowserLocation>('BROWSER_LOCATION', {
  providedIn: 'root',
  factory: () => ({
    reload: () => window.location.reload(),
    assign: (url) => window.location.assign(url),
    hash: () => window.location.hash.replace(/^#/, ''),
    clearHash: () => window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search),
  }),
});
