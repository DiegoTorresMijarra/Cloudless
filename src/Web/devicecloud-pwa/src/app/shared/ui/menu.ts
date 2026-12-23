import { Component, input, output } from '@angular/core';

export interface MenuItem {
  readonly id: string;
  readonly label: string;
  readonly disabled?: boolean;
}

@Component({ selector: 'dc-menu', template: '' })
export class Menu {
  readonly label = input.required<string>();
  readonly items = input.required<readonly MenuItem[]>();
  readonly selected = output<string>();
}
