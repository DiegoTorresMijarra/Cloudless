import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';

/** Placeholder of an administration page; its heading comes from the route. */
@Component({
  selector: 'app-pending-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>{{ heading }}</h1>
    <p i18n class="dc-hint mt-2">Esta pantalla todavía no está disponible.</p>
  `,
})
export class PendingPage {
  protected readonly heading: string = inject(ActivatedRoute).snapshot.data['heading'];
}
