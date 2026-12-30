/**
 * The `view` of an approval request (issue 0292): what exactly would be done, as the server resolved it. Every section
 * is optional. Whatever does not fit is kept in `rest`, so that it is shown as it came: nothing is ever hidden.
 */
export interface ViewTarget {
  readonly role?: string;
  readonly kind?: string;
  readonly name?: string;
  readonly path?: string;
  readonly fileCount?: number;
  readonly sizeBytes?: number;
}

export interface ViewPrincipal {
  readonly type: string;
  readonly name: string;
  readonly displayName?: string | null;
  readonly exists: boolean;
}

export interface ViewPermissions {
  readonly allow?: readonly string[];
  readonly deny?: readonly string[];
}

export interface ViewContent {
  readonly size?: number;
  readonly sha256?: string;
  readonly preview?: string;
  readonly previewTruncated?: boolean;
}

export interface ViewReader {
  readonly userName: string;
  readonly displayName?: string;
}

export interface ViewDetail {
  readonly label: string;
  readonly value: string;
}

export interface ApprovalView {
  readonly targets: readonly ViewTarget[];
  readonly principal: ViewPrincipal | null;
  readonly permissions: ViewPermissions | null;
  readonly content: ViewContent | null;
  readonly newReaders: readonly ViewReader[];
  readonly details: readonly ViewDetail[];
  readonly warnings: readonly string[];
  /** JSON of what this version does not know how to explain; null when there is nothing. */
  readonly rest: string | null;
}

type Check = (value: unknown) => boolean;

const isText: Check = (v) => typeof v === 'string';
const isNumber: Check = (v) => typeof v === 'number' && Number.isFinite(v);
const isFlag: Check = (v) => typeof v === 'boolean';
const texts: Check = (v) => Array.isArray(v) && v.every(isText);
const optional =
  (check: Check): Check =>
  (v) =>
    v === undefined || v === null || check(v);
const record = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);

/** An object with these fields, all well typed, and no other. */
const shape =
  (fields: Record<string, Check>): Check =>
  (v) =>
    record(v) && Object.keys(v).every((key) => Object.hasOwn(fields, key)) && Object.entries(fields).every(([key, check]) => check(v[key]));

const listOf =
  (check: Check): Check =>
  (v) =>
    Array.isArray(v) && v.every(check);

const SECTIONS: Record<string, Check> = {
  targets: listOf(
    shape({ role: optional(isText), kind: optional(isText), name: optional(isText), path: optional(isText), fileCount: optional(isNumber), sizeBytes: optional(isNumber) }),
  ),
  principal: shape({ type: isText, name: isText, displayName: optional(isText), exists: isFlag }),
  permissions: shape({ allow: optional(texts), deny: optional(texts) }),
  content: shape({ size: optional(isNumber), sha256: optional(isText), preview: optional(isText), previewTruncated: optional(isFlag) }),
  newReaders: listOf(shape({ userName: isText, displayName: optional(isText) })),
  details: listOf(shape({ label: isText, value: isText })),
  warnings: texts,
};

export function parseView(view: unknown): ApprovalView {
  const known: Record<string, unknown> = {};
  const rest: [string, unknown][] = [];
  if (record(view)) {
    for (const [key, value] of Object.entries(view)) {
      if (value === null) continue;
      if (Object.hasOwn(SECTIONS, key) && SECTIONS[key](value)) known[key] = value;
      else rest.push([key, value]);
    }
  } else if (view !== null && view !== undefined) {
    rest.push(['view', view]);
  }
  return {
    targets: (known['targets'] as ViewTarget[]) ?? [],
    principal: (known['principal'] as ViewPrincipal) ?? null,
    permissions: (known['permissions'] as ViewPermissions) ?? null,
    content: (known['content'] as ViewContent) ?? null,
    newReaders: (known['newReaders'] as ViewReader[]) ?? [],
    details: (known['details'] as ViewDetail[]) ?? [],
    warnings: (known['warnings'] as string[]) ?? [],
    rest: rest.length ? JSON.stringify(Object.fromEntries(rest), null, 1) : null,
  };
}
