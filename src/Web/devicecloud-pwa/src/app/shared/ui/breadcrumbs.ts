import { Component, input } from '@angular/core';

export interface Crumb {
  readonly label: string;
  readonly link?: string | readonly unknown[];
}

@Component({ selector: 'dc-breadcrumbs', template: '' })
export class Breadcrumbs {
  readonly items = input.required<readonly Crumb[]>();
}
