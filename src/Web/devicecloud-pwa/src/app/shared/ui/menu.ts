import { CdkMenu, CdkMenuItem, CdkMenuTrigger } from '@angular/cdk/menu';
import { STANDARD_DROPDOWN_BELOW_POSITIONS } from '@angular/cdk/overlay';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterEveryRender,
  afterRenderEffect,
  computed,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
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
    <button
      dcButton
      variant="secondary"
      type="button"
      [attr.aria-label]="name()"
      [attr.data-testid]="testId()"
      [cdkMenuTriggerFor]="menu"
      [cdkMenuPosition]="positions()"
      (cdkMenuOpened)="open()"
    >
      {{ label() }}
    </button>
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
  /** Accessible name when the visible label is only a symbol. */
  readonly name = input<string | null>(null);
  readonly testId = input<string | null>(null);
  readonly opened = output<void>();
  readonly selected = output<string>();

  /** Items of the last render: the menu may grow while open (permissions arrive after it). */
  private readonly rendered = signal(0);
  /** Times the button changed place with the menu open: its row moved when the list was read again. */
  private readonly moved = signal(0);
  private readonly trigger = viewChild.required(CdkMenuTrigger);
  private readonly button = viewChild.required(CdkMenuTrigger, { read: ElementRef<HTMLElement> });
  private place = '';
  /** A new list makes CDK choose the position again; CDK locks the one it chose when the menu opened. */
  protected readonly positions = computed(() => {
    this.rendered();
    this.moved();
    return [...STANDARD_DROPDOWN_BELOW_POSITIONS];
  });

  constructor() {
    afterRenderEffect(() => this.rendered.set(this.items().length));
    afterEveryRender({ read: () => this.follow() });
  }

  protected open(): void {
    this.place = this.where();
    this.opened.emit();
  }

  private follow(): void {
    if (!this.trigger().isOpen()) return;
    const place = this.where();
    if (place === this.place) return;
    this.place = place;
    this.moved.update((times) => times + 1);
  }

  private where(): string {
    const { top, left } = this.button().nativeElement.getBoundingClientRect();
    return `${top} ${left}`;
  }
}
