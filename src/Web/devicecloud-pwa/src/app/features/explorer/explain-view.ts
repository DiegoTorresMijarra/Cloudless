import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { describeError } from '../../core/http/error-messages';
import { toApiError } from '../../core/http/api-error';
import { AclApi, NodeAcl, PermissionExplanation } from '../../shared/api/acl-api';
import { DirectoryPrincipal } from '../../shared/api/directory-api';
import { NodeApi } from '../../shared/api/node-api';
import { actionList, ACTION_LABELS, REASON_LABELS } from './acl-text';
import { PrincipalPicker } from './principal-picker';

interface Result {
  readonly who: string;
  readonly explanation: PermissionExplanation;
  /** Name of the folder that decides; null when no folder decides. */
  readonly decidingName: string | null;
  readonly cutName: string | null;
}

/** «¿Por qué?»: what a person or a group can do on the Node and why (`authorization.md` 10.1). Names only, never ids. */
@Component({
  selector: 'app-explain-view',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [PrincipalPicker],
  template: `
    <app-principal-picker (picked)="explain($event)" />
    @if (error(); as message) {
      <p class="dc-alert mt-2" role="alert">{{ message }}</p>
    }
    <div aria-live="polite">
      @if (result(); as r) {
        <div class="mt-3" data-testid="explanation">
          <h3 class="break-words" i18n>Permisos efectivos de {{ r.who }}</h3>
          <ul class="mt-2 flex flex-col gap-1">
            @for (item of r.explanation.actions; track item.action) {
              <li data-testid="explain-action" [attr.data-action]="item.action">
                <span class="font-semibold">{{ labels[item.action] }}: </span>
                @if (item.allowed) {
                  <ng-container i18n>permitido</ng-container>
                } @else {
                  <ng-container i18n>no permitido</ng-container>
                }
                ({{ reasons[item.reason] }})
              </li>
            }
          </ul>
          @if (r.decidingName) {
            <p class="mt-2 break-words" i18n>Decide: {{ r.decidingName }}</p>
          }
          @if (r.explanation.decidedBy === 'individual') {
            <p i18n>Se aplica su ACE individual.</p>
          } @else if (r.explanation.decidedBy === 'groups') {
            <p i18n>Se aplican las ACEs de sus grupos.</p>
          }
          @if (r.explanation.decidingEntries.length) {
            <ul class="dc-hint">
              @for (entry of r.explanation.decidingEntries; track entry.principal.id) {
                <li class="break-words">
                  {{ entry.principal.name ?? unknown }}
                  @if (entry.allow.length) {
                    <ng-container i18n>· permite {{ list(entry.allow) }}</ng-container>
                  }
                  @if (entry.deny.length) {
                    <ng-container i18n>· deniega {{ list(entry.deny) }}</ng-container>
                  }
                </li>
              }
            </ul>
          }
          @if (r.cutName) {
            <p class="mt-2 break-words" i18n>La herencia está cortada en {{ r.cutName }}.</p>
          }
        </div>
      }
    </div>
  `,
})
export class ExplainView {
  readonly nodeId = input.required<string>();
  readonly nodeName = input.required<string>();
  readonly acl = input<NodeAcl | null>(null);

  private readonly api = inject(AclApi);
  private readonly nodes = inject(NodeApi);
  protected readonly labels = ACTION_LABELS;
  protected readonly reasons = REASON_LABELS;
  protected readonly list = actionList;
  protected readonly unknown = $localize`Nombre desconocido`;
  protected readonly result = signal<Result | null>(null);
  protected readonly error = signal<string | null>(null);
  private latest = 0;

  protected async explain(principal: DirectoryPrincipal): Promise<void> {
    const request = ++this.latest;
    this.result.set(null);
    this.error.set(null);
    try {
      const explanation = await firstValueFrom(this.api.explain(this.nodeId(), principal.type, principal.id));
      const decides = explanation.decidedBy !== null || explanation.decidingNodeId !== null;
      const decidingName = decides ? await this.folderName(explanation.decidingNodeId) : null;
      const cutName = explanation.inheritanceCut ? await this.folderName(explanation.inheritanceCutAt) : null;
      if (request === this.latest) this.result.set({ who: principal.displayName ?? principal.name, explanation, decidingName, cutName });
    } catch (error) {
      if (request === this.latest) this.error.set(describeError(toApiError(error)).text);
    }
  }

  private async folderName(id: string | null): Promise<string> {
    const hidden = $localize`una carpeta que no puedes ver`;
    if (id === null) return hidden;
    if (id === this.nodeId()) return this.nodeName();
    const known = this.acl()?.inherited.find((i) => i.nodeId === id)?.name;
    if (known) return known;
    try {
      return (await firstValueFrom(this.nodes.get(id))).name;
    } catch {
      return hidden;
    }
  }
}
