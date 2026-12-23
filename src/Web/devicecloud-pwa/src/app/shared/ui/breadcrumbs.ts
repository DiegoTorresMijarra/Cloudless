import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

export interface Crumb {
  readonly label: string;
  /** Router link; the last crumb is the current page and never a link. */
  readonly link?: string | readonly unknown[];
  /** Marks the crumb as a place to drop on (`data-drop-id`). */
  readonly dropId?: string;
}

@Component({
  selector: 'dc-breadcrumbs',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <nav i18n-aria-label aria-label="Ruta de navegación">
      <ol class="flex flex-wrap items-center gap-x-2">
        @for (crumb of items(); track $index) {
          <li class="flex min-h-11 items-center gap-2" [attr.data-drop-id]="crumb.dropId ?? null">
            @if ($last) {
              <span class="font-semibold" aria-current="page">{{ crumb.label }}</span>
            } @else {
              @if (crumb.link) {
                <a class="dc-touch" [routerLink]="crumb.link">{{ crumb.label }}</a>
              } @else {
                <span>{{ crumb.label }}</span>
              }
              <span aria-hidden="true">›</span>
            }
          </li>
        }
      </ol>
    </nav>
  `,
})
export class Breadcrumbs {
  readonly items = input.required<readonly Crumb[]>();
}
