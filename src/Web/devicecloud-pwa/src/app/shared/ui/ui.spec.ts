import { HttpErrorResponse } from '@angular/common/http';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { firstValueFrom, of, throwError } from 'rxjs';
import { AppDialogs } from './app-dialogs';
import { Breadcrumbs } from './breadcrumbs';
import { Button } from './button';
import { Field, FieldControl } from './field';
import { Menu } from './menu';
import { VirtualList, VirtualListItem } from './virtual-list';
import { VirtualTable } from './virtual-table';

@Component({
  imports: [Button, Field, FieldControl, Menu, Breadcrumbs, VirtualList, VirtualListItem, VirtualTable],
  template: `
    <button dcButton variant="danger">b</button>
    <dc-field label="Nombre" hint="Pista" [error]="error()"><input dcControl /></dc-field>
    <dc-menu label="Acciones" [items]="[{ id: 'rename', label: 'Renombrar' }]" (selected)="chosen = $event" />
    <dc-breadcrumbs [items]="[{ label: 'Archivos', link: '/files' }, { label: 'Fotos' }]" />
    <dc-virtual-list label="Lista" [items]="items" [itemSize]="44" [key]="key"><ng-template dcVirtualListItem let-item>{{ item }}</ng-template></dc-virtual-list>
    <dc-virtual-table label="Tabla" [columns]="columns" [rows]="items" [rowHeight]="44" [key]="key" />
  `,
})
class Host {
  readonly error = signal<string | null>(null);
  readonly items = Array.from({ length: 500 }, (_, i) => `fila ${i}`);
  readonly columns = [{ id: 'name', header: 'Nombre', text: (row: string) => row }];
  readonly key = (row: string) => row;
  chosen = '';
}

describe('shared/ui', () => {
  async function render() {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const root: HTMLElement = fixture.nativeElement;
    return { fixture, root, one: (css: string) => root.querySelector(css) as HTMLElement };
  }

  it('styles buttons by variant', async () => {
    const { one } = await render();
    expect([...one('button[dcButton]').classList]).toEqual(['dc-button', 'dc-button-danger']);
  });

  it('labels the control and ties hint and error to it', async () => {
    const { fixture, one } = await render();
    const input = one('dc-field input');
    expect(one('dc-field label')).not.toBeNull();
    expect(one('dc-field label').getAttribute('for')).toBe(input.id);
    expect(input.getAttribute('aria-invalid')).toBeNull();
    expect(input.getAttribute('aria-describedby')).toBe(one('dc-field .dc-hint')?.id);

    fixture.componentInstance.error.set('Obligatorio');
    await fixture.whenStable();
    const alert = one('dc-field [role="alert"]');
    expect(alert?.textContent?.trim()).toBe('Obligatorio');
    expect(input.getAttribute('aria-invalid')).toBe('true');
    expect(input.getAttribute('aria-describedby')?.split(' ')).toContain(alert.id);
  });

  it('opens a menu and reports the chosen item', async () => {
    const { fixture, one } = await render();
    expect(one('dc-menu button')).not.toBeNull();
    one('dc-menu button').click();
    await fixture.whenStable();
    const item = document.querySelector<HTMLElement>('[role="menu"] [role="menuitem"]');
    expect(item?.textContent?.trim()).toBe('Renombrar');
    item?.click();
    expect(fixture.componentInstance.chosen).toBe('rename');
  });

  it('marks the last breadcrumb as the current page', async () => {
    const { one } = await render();
    expect(one('dc-breadcrumbs nav a')?.getAttribute('href')).toBe('/files');
    expect(one('dc-breadcrumbs [aria-current="page"]')?.textContent?.trim()).toBe('Fotos');
  });

  it('renders only part of a long list and table, with their accessible size', async () => {
    const { root, one } = await render();
    expect(one('dc-virtual-list [role="list"]')?.getAttribute('aria-label')).toBe('Lista');
    expect(root.querySelectorAll('dc-virtual-list [role="listitem"]').length).toBeLessThan(500);
    expect(one('dc-virtual-table [role="table"]')?.getAttribute('aria-rowcount')).toBe('501');
    expect(one('dc-virtual-table [role="columnheader"]')?.textContent?.trim()).toBe('Nombre');
  });
});

describe('AppDialogs.sendWithConfirmation (409 confirmation_required)', () => {
  const required = throwError(
    () => new HttpErrorResponse({ status: 409, error: { code: 'confirmation_required', aceCount: 2 } }),
  );
  const data = { title: 't', message: 'm', confirmLabel: 'c' };

  async function run(accepted: boolean) {
    const dialogs = TestBed.inject(AppDialogs);
    const confirm = vi.spyOn(dialogs, 'confirm').mockResolvedValue(accepted);
    const send = vi.fn((confirmed: boolean) => (confirmed ? of('done') : required));
    const result = await dialogs.sendWithConfirmation(send, () => data);
    return { confirm, send, result };
  }

  it('asks and sends again with confirm: true', async () => {
    const { confirm, send, result } = await run(true);
    expect(confirm).toHaveBeenCalledWith(data);
    expect(send.mock.calls).toEqual([[false], [true]]);
    expect(result).toBe('done');
  });

  it('sends nothing more when the user cancels', async () => {
    const { send, result } = await run(false);
    expect(send.mock.calls).toEqual([[false]]);
    expect(result).toBeNull();
  });
});
