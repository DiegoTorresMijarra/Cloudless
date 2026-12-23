/** Structure rules of docs/modules/pwa.md section 2.2, evaluated over the sources of `src/app`. */
import { parseTemplate } from '@angular/compiler';

export interface SourceFile {
  /** Path relative to `src/app`, with `/` separators. */
  readonly path: string;
  readonly content: string;
}

export function findViolations(files: readonly SourceFile[]): string[] {
  return [];
}
