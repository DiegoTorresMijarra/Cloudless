import { DestroyRef, ElementRef, Injector, afterNextRender, inject } from '@angular/core';

/**
 * Moves the focus to an element of the component once it is painted, for when what the person pressed goes away
 * (WCAG 2.4.3). It stays put if the person is already somewhere else on the page.
 */
export function injectFocus(): (selector: string) => void {
  const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  const injector = inject(Injector);
  const destroy = inject(DestroyRef);
  return (selector) => {
    if (destroy.destroyed) return;
    afterNextRender(
      () => {
        const active = host.ownerDocument.activeElement;
        if (active && active !== host.ownerDocument.body && !host.contains(active)) return;
        host.querySelector<HTMLElement>(selector)?.focus();
      },
      { injector },
    );
  };
}
