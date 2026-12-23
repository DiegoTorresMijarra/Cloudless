import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { ErrorNotifier } from '../core/http/error-notifier';
import { AppDialogs } from '../shared/ui/app-dialogs';
import { Breadcrumbs, Crumb } from '../shared/ui/breadcrumbs';
import { Button } from '../shared/ui/button';
import { Field, FieldControl } from '../shared/ui/field';
import { formatBytes, formatDateTime } from '../shared/ui/format';
import { Menu, MenuItem } from '../shared/ui/menu';
import { Notice } from '../shared/ui/notice';
import { VirtualList, VirtualListItem } from '../shared/ui/virtual-list';
import { TableColumn, VirtualTable } from '../shared/ui/virtual-table';

interface Row {
  readonly name: string;
  readonly bytes: number;
}

/** Samples of every component of shared/ui, only in development and E2E builds (issue 0152). */
@Component({
  selector: 'app-components-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Breadcrumbs, Button, Field, FieldControl, Menu, Notice, VirtualList, VirtualListItem, VirtualTable],
  template: `
    <main class="mx-auto flex max-w-3xl flex-col gap-6 p-4">
      <h1 i18n>Componentes</h1>
      <dc-notice />
      <dc-breadcrumbs [items]="crumbs" />

      <div class="flex flex-wrap gap-3">
        <button i18n dcButton type="button">Guardar</button>
        <dc-menu i18n-label label="Acciones" [items]="actions" />
        <button i18n dcButton variant="danger" type="button" (click)="remove()">Borrar</button>
        <button i18n dcButton variant="secondary" type="button" (click)="conflict()">Simular conflicto</button>
        <button i18n dcButton variant="secondary" type="button" (click)="toggleError()">Mostrar u ocultar el error</button>
      </div>

      <dc-field i18n-label label="Nombre" i18n-hint hint="Como se verá en la lista" [error]="error()">
        <input dcControl class="dc-input" type="text" />
      </dc-field>

      <dc-virtual-list i18n-label label="Lista de ejemplo" [items]="rows" [key]="rowKey" [itemSize]="44">
        <ng-template dcVirtualListItem let-item>
          <span class="truncate px-3">{{ item.name }}</span>
        </ng-template>
      </dc-virtual-list>

      <dc-virtual-table i18n-label label="Tabla de ejemplo" [columns]="columns" [rows]="rows" [key]="rowKey" [rowHeight]="44" />

      <p>{{ sampleDate }}</p>
    </main>
  `,
})
export class ComponentsPage {
  private readonly dialogs = inject(AppDialogs);
  private readonly errors = inject(ErrorNotifier);

  protected readonly error = signal<string | null>(null);
  protected readonly sampleDate = formatDateTime('2026-01-31T18:05:00Z');
  protected readonly crumbs: readonly Crumb[] = [
    { label: $localize`Archivos`, link: '/' },
    { label: $localize`Fotos` },
  ];
  protected readonly actions: readonly MenuItem[] = [
    { id: 'rename', label: $localize`Renombrar` },
    { id: 'move', label: $localize`Mover`, disabled: true },
  ];
  protected readonly rowKey = (row: Row) => row.name;
  protected readonly rows: readonly Row[] = Array.from({ length: 1000 }, (_, i) => ({
    name: $localize`Elemento ${i + 1}`,
    bytes: (i + 1) * 1536,
  }));
  protected readonly columns: readonly TableColumn<Row>[] = [
    { id: 'name', header: $localize`Nombre`, text: (row) => row.name },
    { id: 'size', header: $localize`Tamaño`, text: (row) => formatBytes(row.bytes) },
  ];

  protected remove(): void {
    void this.dialogs.confirm({
      title: $localize`Borrar el elemento`,
      message: $localize`Se moverá a la papelera.`,
      confirmLabel: $localize`Borrar definitivamente`,
    });
  }

  protected conflict(): void {
    this.errors.notify(new HttpErrorResponse({ status: 409, error: { code: 'name_conflict' } }));
  }

  protected toggleError(): void {
    this.error.update((current) => (current === null ? $localize`Escribe un nombre` : null));
  }
}
