import { PathSegment } from '../api/node-api';
import { SpaceVersioning } from '../api/space-api';
import { ConfirmData } from './app-dialogs';

/** A versioning policy as typed in the form. An empty limit means no limit. */
export interface PolicyText {
  readonly enabled: boolean;
  readonly maxVersions: string;
  readonly maxAgeDays: string;
}

/** Ranges of ADR-0021; the API does not send them, it only refuses with `invalid_policy` / `invalid_trash_days`. */
export const MAX_VERSIONS = 1000;
export const MAX_DAYS = 3650;

/** Null: left empty. Undefined: not a whole number. */
export function parseLimit(text: string): number | null | undefined {
  const value = text.trim();
  if (value === '') return null;
  return /^\d{1,9}$/.test(value) ? Number(value) : undefined;
}

export function outOfRange(text: string, max: number): boolean {
  const value = parseLimit(text);
  return value === undefined || (value !== null && (value < 1 || value > max));
}

/** Undefined when a field cannot be read. The ranges are the server's to refuse. */
export function readPolicy(form: PolicyText): SpaceVersioning | undefined {
  const maxVersions = parseLimit(form.maxVersions);
  const maxAgeDays = parseLimit(form.maxAgeDays);
  if (maxVersions === undefined || maxAgeDays === undefined) return undefined;
  return { enabled: form.enabled, maxVersions, maxAgeDays };
}

export function policyText(policy: SpaceVersioning): PolicyText {
  return { enabled: policy.enabled, maxVersions: String(policy.maxVersions ?? ''), maxAgeDays: String(policy.maxAgeDays ?? '') };
}

export function describePolicy({ enabled, maxVersions, maxAgeDays }: SpaceVersioning): string {
  if (!enabled) return $localize`Sin versionado: cada subida reemplaza a la anterior`;
  const versions =
    maxVersions === null
      ? $localize`Sin límite de Versiones`
      : maxVersions === 1
        ? $localize`1 Versión`
        : $localize`${maxVersions}:count: Versiones`;
  const days =
    maxAgeDays === null ? $localize`sin límite de días` : maxAgeDays === 1 ? $localize`1 día` : $localize`${maxAgeDays}:count: días`;
  return `${versions} · ${days}`;
}

/** `inheritedFrom` null means the Space, unless part of the path is hidden: the API does not tell them apart. */
export function originText(nodeId: string, inheritedFrom: string | null, own: boolean, path: readonly PathSegment[]): string {
  if (own || inheritedFrom === nodeId) return $localize`Propia de esta carpeta`;
  if (inheritedFrom === null) {
    return path.some((segment) => segment.hidden)
      ? $localize`Heredada del Espacio o de una carpeta superior que no puedes ver`
      : $localize`Heredada del Espacio`;
  }
  const source = path.find((segment) => !segment.hidden && segment.id === inheritedFrom);
  return source && !source.hidden ? $localize`Heredada de «${source.name}:name:»` : $localize`Heredada de una carpeta superior`;
}

export function shrinkConfirmation(affectedVersions: number): ConfirmData {
  return {
    title: $localize`Se conservará menos historial`,
    message:
      affectedVersions === 0
        ? $localize`Ahora no se elimina ninguna Versión, pero desde ahora se conservará menos historial`
        : affectedVersions === 1
        ? $localize`Se eliminará 1 Versión en la próxima pasada`
        : $localize`Se eliminarán ${affectedVersions}:count: Versiones en la próxima pasada`,
    confirmLabel: $localize`Guardar`,
  };
}
