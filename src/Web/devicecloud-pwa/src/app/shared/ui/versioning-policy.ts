import { PathSegment } from '../api/node-api';
import { SpaceVersioning } from '../api/space-api';
import { ConfirmData } from './app-dialogs';

export interface PolicyText {
  readonly enabled: boolean;
  readonly maxVersions: string;
  readonly maxAgeDays: string;
}

export const MAX_VERSIONS = 1000;
export const MAX_DAYS = 3650;

export function parseLimit(_text: string): number | null | undefined {
  return undefined;
}

export function outOfRange(_text: string, _max: number): boolean {
  return false;
}

export function readPolicy(_form: PolicyText): SpaceVersioning | undefined {
  return undefined;
}

export function originText(_nodeId: string, _inheritedFrom: string | null, _own: boolean, _path: readonly PathSegment[]): string {
  return '';
}

export function shrinkConfirmation(_affectedVersions: number): ConfirmData {
  return { title: '', message: '', confirmLabel: '' };
}
