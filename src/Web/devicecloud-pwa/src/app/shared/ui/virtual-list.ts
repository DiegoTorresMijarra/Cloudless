import { Component, Directive, input } from '@angular/core';

@Directive({ selector: 'ng-template[dcVirtualListItem]' })
export class VirtualListItem {}

@Component({ selector: 'dc-virtual-list', template: '' })
export class VirtualList<T> {
  readonly label = input.required<string>();
  readonly items = input.required<readonly T[]>();
  readonly itemSize = input.required<number>();
}
