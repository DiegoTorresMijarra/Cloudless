import { Component, input } from '@angular/core';

export interface TableColumn<T> {
  readonly id: string;
  readonly header: string;
  readonly text: (row: T) => string;
}

@Component({ selector: 'dc-virtual-table', template: '' })
export class VirtualTable<T> {
  readonly label = input.required<string>();
  readonly columns = input.required<readonly TableColumn<T>[]>();
  readonly rows = input.required<readonly T[]>();
  readonly rowHeight = input.required<number>();
}
