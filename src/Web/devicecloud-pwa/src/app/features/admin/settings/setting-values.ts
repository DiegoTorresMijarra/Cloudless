import { SettingKind, ValueSchema } from '../../../shared/api/settings-api';

/** What the controls of a value hold while it is edited. `none` is the «Sin límite» of a nullable value. */
export interface Draft {
  readonly none: boolean;
  readonly text: string;
  readonly unit: string;
  readonly checked: boolean;
}

export type Parsed = { readonly ok: true; readonly value: unknown } | { readonly ok: false; readonly error: string };

export function toDraft(_kind: SettingKind, _value: unknown): Draft {
  return { none: false, text: '', unit: '', checked: false };
}

export function parseDraft(_kind: SettingKind, _schema: ValueSchema, _draft: Draft, _original: unknown): Parsed {
  return { ok: false, error: '' };
}

export function formatValue(_kind: SettingKind, _value: unknown): string {
  return '';
}
