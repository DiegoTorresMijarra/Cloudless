import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { Button } from '../../shared/ui/button';
import { ConflictStatus, Decision, applyToAll, optionsFor } from './conflicts';

/** The dialog writes into `decisions` and `choice`, so closing it keeps what was already decided. */
export interface ConflictData {
  readonly conflicts: readonly { readonly path: string; readonly status: ConflictStatus }[];
  readonly decisions: Map<number, Decision>;
  /** What "Aplicar a todos los conflictos" left chosen, also for later batches of the same selection. */
  readonly choice: { all: Decision | null };
}

const LABELS: Readonly<Record<Decision, string>> = {
  addVersion: $localize`Nueva Versión`,
  keepBoth: $localize`Mantener ambos`,
  skip: $localize`Omitir`,
};

const REASONS: Readonly<Record<ConflictStatus, string>> = {
  file: $localize`Ya hay un fichero con este nombre.`,
  folder: $localize`Ya hay una carpeta con este nombre.`,
  exists_hidden: $localize`El nombre está ocupado por un elemento que no puedes ver.`,
  blocked: $localize`No se puede subir: una carpeta de la ruta es un fichero.`,
};

/** One name conflict at a time, over the ones of `data` still without a decision. */
@Component({
  selector: 'app-conflict-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <div class="dc-dialog">
      <h2 id="conflict-title" i18n>Ya existe un elemento con ese nombre</h2>
      <div aria-live="polite">
        <p class="dc-hint" i18n>Conflicto {{ index() + 1 }} de {{ data.conflicts.length }}</p>
        <p class="font-semibold break-words">{{ conflict().path }}</p>
        <p>{{ reason() }}</p>
      </div>
      <fieldset class="mt-3">
        <legend i18n>Qué hacer</legend>
        @for (option of options(); track option) {
          <label class="flex min-h-11 items-center gap-2">
            <input type="radio" name="decision" class="size-5" [checked]="chosen() === option" (change)="chosen.set(option)" />
            {{ labels[option] }}
          </label>
        }
      </fieldset>
      <label class="mt-2 flex min-h-11 items-center gap-2">
        <input type="checkbox" class="size-5" [checked]="all()" (change)="all.set(!all())" />
        <ng-container i18n>Aplicar a todos los conflictos</ng-container>
      </label>
      <div class="mt-4 flex flex-wrap justify-end gap-3">
        <button dcButton type="button" (click)="proceed()" i18n>Continuar</button>
        <button dcButton variant="secondary" type="button" (click)="close()" i18n>Cancelar</button>
      </div>
    </div>
  `,
})
export class ConflictDialog {
  protected readonly data = inject<ConflictData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<void>>(DialogRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly labels = LABELS;
  protected readonly index = signal(Math.max(0, this.undecided()));
  protected readonly conflict = computed(() => this.data.conflicts[this.index()]);
  protected readonly options = computed(() => optionsFor(this.conflict().status));
  protected readonly reason = computed(() => REASONS[this.conflict().status]);
  protected readonly chosen = signal(this.options()[0]);
  protected readonly all = signal(false);

  protected proceed(): void {
    const { conflicts, decisions, choice } = this.data;
    decisions.set(this.index(), this.chosen());
    if (this.all()) {
      choice.all = this.chosen();
      applyToAll(conflicts.map((c) => c.status), decisions, choice.all);
      // What is left does not admit that choice: it is asked on its own.
      this.all.set(false);
    }
    const next = this.undecided();
    if (next < 0) return this.close();
    this.index.set(next);
    this.chosen.set(this.options()[0]);
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLInputElement>('input[type="radio"]:checked')?.focus(), {
      injector: this.injector,
    });
  }

  protected close(): void {
    this.ref.close();
  }

  private undecided(): number {
    return this.data.conflicts.findIndex((_, i) => !this.data.decisions.has(i));
  }
}
