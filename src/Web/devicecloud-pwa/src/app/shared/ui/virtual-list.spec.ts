import { Component, signal, viewChild } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { settle } from '../../features/form-testing';
import { Menu } from './menu';
import { VirtualList, VirtualListItem } from './virtual-list';
import { VirtualTable } from './virtual-table';

interface Row {
  readonly id: string;
}

const rows = (...ids: string[]): Row[] => ids.map((id) => ({ id }));

@Component({
  imports: [Menu, VirtualList, VirtualListItem, VirtualTable],
  template: `
    <dc-virtual-list label="Lista" [items]="items()" [itemSize]="56" [key]="key" [keep]="keep()" [more]="more()">
      <ng-template dcVirtualListItem let-item>
        <div class="row" [attr.data-id]="item.id">
          <input type="checkbox" />
          <button type="button" class="name">{{ item.id }}</button>
          <dc-menu label="⋯" [name]="item.id" [items]="[{ id: 'go', label: 'Hacer' }]" (selected)="acted.push(item.id)" />
        </div>
      </ng-template>
    </dc-virtual-list>
    <dc-virtual-table label="Tabla" [columns]="columns" [rows]="items()" [rowHeight]="44" [key]="key" />
  `,
})
class Host {
  readonly items = signal(rows('a', 'b', 'c'));
  readonly keep = signal<string | null>(null);
  readonly more = signal(false);
  readonly columns = [{ id: 'name', header: 'Nombre', text: (row: Row) => row.id }];
  readonly key = (row: Row) => row.id;
  readonly list = viewChild.required(VirtualList);
  readonly acted: string[] = [];
}

/** A list is read again: the objects are new even when the elements are the same ones. */
describe('virtual list after a reload', () => {
  let fixture: ComponentFixture<Host>;
  const host = () => fixture.nativeElement as HTMLElement;
  const row = (id: string) => host().querySelector<HTMLElement>(`.row[data-id="${id}"]`)!;
  const order = () => [...host().querySelectorAll<HTMLElement>('.row')].map((element) => element.dataset['id']);
  const menuItem = () => document.querySelector<HTMLButtonElement>('[role="menuitem"]');

  beforeEach(async () => {
    fixture = TestBed.createComponent(Host);
    document.body.appendChild(fixture.nativeElement);
    await settle(fixture);
  });

  afterEach(() => host().remove());

  async function reload(...ids: string[]): Promise<void> {
    fixture.componentInstance.items.set(rows(...ids));
    await settle(fixture);
    // With no layout only the first rows are drawn.
    expect(order().slice(0, 3)).toEqual(ids.slice(0, 3));
  }

  async function openMenu(id: string): Promise<void> {
    row(id).querySelector<HTMLButtonElement>('dc-menu button')!.click();
    await settle(fixture);
    expect(menuItem()).not.toBeNull();
  }

  it.each([
    ['in the same order', ['a', 'b', 'c']],
    ['in another order', ['c', 'a', 'b']],
    ['with a row less before it', ['b', 'c']],
    ['with a row more before it', ['z', 'a', 'b', 'c']],
  ])('keeps the open menu on its element when the rows come back %s', async (_case, ids) => {
    await openMenu('b');
    await reload(...ids);
    menuItem()?.click();
    expect(fixture.componentInstance.acted).toEqual(['b']);
  });

  it('closes the menu of an element that is gone, which acts on nothing', async () => {
    await openMenu('b');
    await reload('a', 'c', 'd');
    const item = menuItem();
    item?.click();
    expect([item, fixture.componentInstance.acted]).toEqual([null, []]);
  });

  it.each([
    ['in the same order', ['a', 'b', 'c']],
    ['in another order', ['c', 'a', 'b']],
    ['with a row less before it', ['b', 'c']],
  ])('keeps the row, its checkbox and the focus of an element when the rows come back %s', async (_case, ids) => {
    const before = row('b');
    const checkbox = before.querySelector<HTMLInputElement>('input')!;
    checkbox.checked = true;
    before.querySelector<HTMLButtonElement>('.name')!.focus();
    await reload(...ids);
    expect(row('b')).toBe(before);
    expect(row('b').querySelector('input')).toBe(checkbox);
    expect(document.activeElement).toBe(before.querySelector('.name'));
  });

  it('never draws an element in the row of another', async () => {
    const before = [row('a'), row('b'), row('c')];
    await reload('d', 'e', 'f');
    expect([row('d'), row('e'), row('f')].filter((element) => before.includes(element))).toEqual([]);
  });

  it('keeps the row of `keep` drawn, the same one, wherever the list is', async () => {
    const list = fixture.componentInstance;
    // With no layout the list draws from the top: the tenth row is outside of it.
    list.items.set(rows('a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j'));
    await settle(fixture);
    expect(row('j')).toBeNull();
    list.keep.set('j');
    await settle(fixture);
    const kept = row('j');
    expect(kept).not.toBeNull();
    expect(kept.closest('[role="listitem"]')!.getAttribute('aria-posinset')).toBe('10');
    await reload('a', 'b', 'c', 'j', 'd');
    expect(row('j')).toBe(kept);
    list.keep.set(null);
    list.items.set(rows('a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j'));
    await settle(fixture);
    expect(row('j')).toBeNull();
  });

  it('keeps the rows of a table by their key too', async () => {
    const cell = () => [...host().querySelectorAll<HTMLElement>('dc-virtual-table [role="cell"]')].find((c) => c.textContent!.trim() === 'b')!;
    const before = cell();
    await reload('b', 'c');
    expect(cell()).toBe(before);
  });

  it('announces an unknown size while there are pages to come', async () => {
    const sizes = () => [...host().querySelectorAll('dc-virtual-list [role="listitem"]')].map((item) => item.getAttribute('aria-setsize'));
    expect(sizes()).toEqual(['3', '3', '3']);
    fixture.componentInstance.more.set(true);
    await settle(fixture);
    expect(sizes()).toEqual(['-1', '-1', '-1']);
  });
});
