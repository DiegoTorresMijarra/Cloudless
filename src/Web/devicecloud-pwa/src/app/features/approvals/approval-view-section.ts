import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { formatBytes } from '../../shared/ui/format';
import { LongText } from '../../shared/ui/long-text';
import { quoted } from '../../shared/ui/untrusted-text';
import { clean } from './approval-labels';
import { ViewTarget, parseView } from './approval-view';

const ROLES: Readonly<Record<string, string>> = {
  target: $localize`Objetivo`,
  source: $localize`Origen`,
  destination: $localize`Destino de la operación`,
};

const KINDS: Readonly<Record<string, string>> = {
  file: $localize`Archivo`,
  folder: $localize`Carpeta`,
};

/** Permissions that hand out access: highlighted (mcp.md section 5.5). */
const HIGHLIGHTED = new Set(['share', 'admin']);

/** What exactly would be done. Every text is someone else's: sanitised and shown by interpolation. */
@Component({
  selector: 'app-approval-view',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [LongText],
  template: `
    @let v = parsed();
    @if (v.targets.length) {
      <h2 i18n class="mt-4">Sobre qué actúa</h2>
      <ul>
        @for (target of v.targets; track $index) {
          <li><app-long-text i18n-label label="Sobre qué actúa" [value]="describe(target)" /></li>
        }
      </ul>
    }
    @if (v.principal; as principal) {
      <h2 i18n class="mt-4">A quién</h2>
      <p class="break-words">
        <strong>{{ quote(principal.name ?? '') }}</strong> ({{ text(principal.type) }})
        @if (!principal.exists) {
          <span i18n class="dc-status">no existe</span>
        } @else if (principal.displayName) {
          {{ text(principal.displayName) }}
        }
      </p>
    }
    @if (v.permissions; as permissions) {
      <h2 i18n class="mt-4">Permisos</h2>
      @if (permissions.allow?.length) {
        <p>
          <span i18n>Permite:</span>
          @for (permission of permissions.allow; track $index) {
            @if (highlighted(permission)) {
              <strong class="dc-badge ms-1" data-highlight>{{ text(permission) }}</strong>
            } @else {
              <span class="ms-1">{{ text(permission) }}</span>
            }
          }
        </p>
      }
      @if (permissions.deny?.length) {
        <p>
          <span i18n>Deniega:</span>
          @for (permission of permissions.deny; track $index) {
            <span class="ms-1">{{ text(permission) }}</span>
          }
        </p>
      }
    }
    @if (v.content; as content) {
      <h2 i18n class="mt-4">Contenido que se escribirá</h2>
      @if (content.size !== undefined && content.size !== null) {
        <p><span i18n>Tamaño:</span> {{ bytes(content.size) }}</p>
      }
      @if (content.sha256) {
        <p i18n class="break-all">SHA-256: {{ text(content.sha256) }}</p>
      }
      @if (content.preview !== undefined && content.preview !== null) {
        <p i18n class="dc-hint">Fragmento (los saltos de línea se muestran como espacios):</p>
        <app-long-text class="font-mono text-sm" i18n-label label="Fragmento del contenido" [value]="text(content.preview)" />
        @if (content.previewTruncated) {
          <p i18n class="dc-hint">Es solo el principio del contenido.</p>
        }
      }
    }
    @if (v.newReaders.length) {
      <h2 i18n class="mt-4">Podrán leerlo además</h2>
      <ul>
        @for (reader of v.newReaders; track $index) {
          <li class="break-words">{{ text(reader.userName) }} {{ text(reader.displayName) }}</li>
        }
      </ul>
    }
    @if (v.details.length) {
      <h2 i18n class="mt-4">Detalles</h2>
      <dl>
        @for (detail of v.details; track $index) {
          <dt class="font-semibold">{{ text(detail.label) }}</dt>
          <dd><app-long-text [label]="text(detail.label)" [value]="text(detail.value)" /></dd>
        }
      </dl>
    }
    @for (warning of v.warnings; track $index) {
      <div class="dc-warning mt-3">
        <app-long-text i18n-label label="Aviso" [value]="text(warning)" />
      </div>
    }
    @if (v.rest; as rest) {
      <div class="dc-warning mt-3" data-testid="unexplained">
        <p i18n>Esta solicitud trae datos que esta versión no sabe explicar. Revísalos antes de decidir:</p>
        <app-long-text class="font-mono text-sm" i18n-label label="Datos sin explicar" [value]="text(rest)" />
      </div>
    }
  `,
})
export class ApprovalViewSection {
  readonly view = input.required<unknown>();
  protected readonly parsed = computed(() => parseView(this.view()));
  /** What is approved is shown whole, however long. */
  protected readonly text = (value: string | null | undefined) => clean(value, Infinity);
  protected readonly quote = quoted;
  protected readonly bytes = formatBytes;

  protected highlighted(permission: string): boolean {
    return HIGHLIGHTED.has(permission);
  }

  protected describe(target: ViewTarget): string {
    const parts: string[] = [];
    if (target.role) parts.push(`${Object.hasOwn(ROLES, target.role) ? ROLES[target.role] : clean(target.role, Infinity)}:`);
    if (target.kind) parts.push(Object.hasOwn(KINDS, target.kind) ? KINDS[target.kind] : clean(target.kind, Infinity));
    if (target.name) parts.push(quoted(target.name));
    if (target.path) parts.push(`— ${clean(target.path, Infinity)}`);
    if (target.fileCount !== undefined && target.fileCount !== null) parts.push($localize`(Archivos: ${target.fileCount}:count:)`);
    if (target.sizeBytes !== undefined && target.sizeBytes !== null) parts.push(`(${formatBytes(target.sizeBytes)})`);
    return parts.join(' ');
  }
}
