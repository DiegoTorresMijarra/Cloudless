import { CdkMenu, CdkMenuItem, CdkMenuTrigger } from '@angular/cdk/menu';
import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { Button } from './button';

export interface MenuItem {
  readonly id: string;
  readonly label: string;
  readonly disabled?: boolean;
}

/** Button that opens a menu of actions (arrows, Enter, Escape by CDK). Reports the `id` of the chosen item. */
@Component({
  selector: 'dc-menu',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CdkMenu, CdkMenuItem, CdkMenuTrigger, Button],
  template: `
    <button dcButton variant="secondary" type="button" [cdkMenuTriggerFor]="menu">{{ label() }}</button>
    <ng-template #menu>
      <div class="dc-menu" cdkMenu>
        @for (item of items(); track item.id) {
          <button class="dc-menu-item" type="button" cdkMenuItem [cdkMenuItemDisabled]="!!item.disabled" (cdkMenuItemTriggered)="selected.emit(item.id)">
            {{ item.label }}
          </button>
        }
      </div>
    </ng-template>
  `,
})
export class Menu {
  readonly label = input.required<string>();
  readonly items = input.required<readonly MenuItem[]>();
  readonly selected = output<string>();
}
