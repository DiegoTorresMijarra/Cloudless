import { DOCUMENT } from '@angular/common';
import { DestroyRef, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, NavigationStart, Router } from '@angular/router';

const SAME_VISIT_MS = 1_000;

/**
 * Calls `reread` when what the screen shows may have changed under it: a navigation to the URL it is already on (a
 * tapped notification, with `onSameUrlNavigation: 'reload'`) or coming back to the front. Call it in a constructor.
 * A notification tapped with the app behind causes both, in either order: they count as one visit.
 */
export function onRevisit(reread: () => void): void {
  const router = inject(Router);
  const document = inject(DOCUMENT);
  let again = false;
  let last = -Infinity;
  const visit = () => {
    const now = performance.now();
    if (now - last < SAME_VISIT_MS) return;
    last = now;
    reread();
  };
  router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
    if (event instanceof NavigationStart) again = event.url === router.url;
    else if (event instanceof NavigationEnd && again) visit();
  });
  const onVisible = () => {
    if (document.visibilityState === 'visible') visit();
  };
  document.addEventListener('visibilitychange', onVisible);
  inject(DestroyRef).onDestroy(() => document.removeEventListener('visibilitychange', onVisible));
}
