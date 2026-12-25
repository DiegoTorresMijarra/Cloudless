/** Structure rules of docs/modules/pwa.md section 2.2, evaluated over the sources of `src/app`. */
import { parseTemplate } from '@angular/compiler';

export interface SourceFile {
  /** Path relative to `src/app`, with `/` separators. */
  readonly path: string;
  readonly content: string;
}

export function findViolations(files: readonly SourceFile[]): string[] {
  return files.flatMap((file) => [...codeRules(file), ...templateRules(file)].map((rule) => `${file.path}: ${rule}`));
}

/** `features/<name>` of a path relative to `src/app`, or null (files right under `features/` are not a feature). */
const featureOf = (path: string) => /^features\/([^/]+)\//.exec(path)?.[1] ?? null;

function resolve(from: string, specifier: string): string {
  const parts = from.split('/').slice(0, -1);
  for (const part of specifier.split('/')) {
    if (part === '..') parts.pop();
    else if (part !== '.') parts.push(part);
  }
  return parts.join('/');
}

function codeRules({ path, content }: SourceFile): string[] {
  const found: string[] = [];
  if (/\.innerHTML\s*\+?=(?!=)/.test(content)) found.push('writes innerHTML');
  if (content.includes('bypassSecurityTrust')) found.push('uses bypassSecurityTrust*');
  if (path !== 'core/upload/tus-js-client-uploader.ts' && /(?:\bfrom\s*|\bimport\s*\(\s*)'tus-js-client'/.test(content) && !path.endsWith('.spec.ts'))
    found.push('imports tus-js-client (only core/upload/tus-js-client-uploader.ts may, ADR-0030)');
  // Static, lazy, side-effect imports and re-exports, with either quote (app-android.md §2.2).
  if (!path.startsWith('shared/native/') && /(?:\bfrom\s*|\bimport\s*\(?\s*)['"]@capacitor\//.test(content))
    found.push('imports @capacitor/* (only shared/native may, app-android.md §2.2)');
  const inFeature = path.startsWith('features/');
  const usesHttpClient = /import\s*(type\s*)?\{[^}]*\bHttpClient\b[^}]*\}\s*from\s*'@angular\/common\/http'/.test(content);
  if (usesHttpClient && !path.startsWith('shared/api/') && (inFeature || content.includes('@Component(')))
    found.push('imports HttpClient (only shared/api may call it)');
  const feature = featureOf(path);
  if (feature !== null) {
    for (const [, specifier] of content.matchAll(/(?:\bfrom\s*|\bimport\s*\(\s*)'(\.[^']*)'/g)) {
      const other = featureOf(resolve(path, specifier));
      if (other !== null && other !== feature) found.push(`imports the feature "${other}" (${specifier})`);
    }
  }
  return found;
}

function templatesOf({ path, content }: SourceFile): string[] {
  if (path.endsWith('.html')) return [content];
  return [...content.matchAll(/\btemplate:\s*`((?:\\.|[^`\\])*)`/g)].map((match) => match[1].replace(/\\(.)/g, '$1'));
}

const translatableAttributes = new Set(['title', 'aria-label', 'aria-description', 'placeholder', 'alt', 'label', 'hint']);
const hasLetters = (value: string) => /\p{L}{2,}/u.test(value);
/** A quoted string in a template expression that reads like interface text. */
const literalText = /'(?:[A-ZÁÉÍÓÚ¿¡«][a-záéíóúñ]+[^']*|[^']*\p{Ll}{2,} \p{Ll}{2,}[^']*)'/u;

function templateRules(file: SourceFile): string[] {
  const found: string[] = [];
  for (const template of templatesOf(file)) {
    if (/\[(attr\.)?innerHTML\]|\bbind-innerHTML|\sinnerHTML=/i.test(template)) found.push('binds innerHTML in a template');
    for (const expression of template.matchAll(/\{\{(.*?)\}\}|\[[\w.-]+\]="([^"]*)"/gs)) {
      const literal = literalText.exec(expression[1] ?? expression[2]);
      if (literal && !isIdList(literal[0])) found.push(`has the literal text ${literal[0]} in a binding (use $localize)`);
    }
    const { nodes, errors } = parseTemplate(template, file.path);
    if (errors?.length) found.push(`template does not parse: ${errors[0].msg}`);
    walk(nodes, false, found);
  }
  return found;
}

/** `aria-describedby` and class lists such as `'name-hint name-error'` are not interface text. */
const isIdList = (quoted: string) => quoted.slice(1, -1).split(' ').every((word) => word === '' || word.includes('-'));

const mediaElements = new Set(['img', 'video', 'audio']);

/* eslint-disable @typescript-eslint/no-explicit-any */
/** The Android app loads content from another origin and has no `iframe` (app-android.md section 3.1). */
function mediaRules(node: any, found: string[]): void {
  if (node.name === 'iframe') found.push('has an iframe (the Android app has none, app-android.md §3.1)');
  if (mediaElements.has(node.name) && !node.attributes.some((a: any) => a.name === 'crossorigin' && a.value === 'anonymous'))
    found.push(`<${node.name}> without crossorigin="anonymous"`);
}
function walk(nodes: readonly any[], translated: boolean, found: string[]): void {
  for (const node of nodes) {
    const inside = translated || !!node.i18n?.nodes;
    // Text and bound text: only the literal parts of the value count.
    const text: unknown = node.value?.ast?.strings?.join(' ') ?? (typeof node.value === 'string' && !node.name ? node.value : null);
    if (!inside && typeof text === 'string' && hasLetters(text))
      found.push(`text "${text.trim()}" without i18n`);
    mediaRules(node, found);
    for (const attribute of node.attributes ?? []) {
      if (translatableAttributes.has(attribute.name) && !attribute.i18n && hasLetters(attribute.value))
        found.push(`attribute ${attribute.name}="${attribute.value}" without i18n-${attribute.name}`);
    }
    for (const children of [node.children, node.branches, node.cases, node.groups, node.empty && [node.empty]]) {
      if (Array.isArray(children)) walk(children, inside, found);
    }
    for (const block of [node.placeholder, node.loading, node.error]) {
      if (block?.children) walk(block.children, inside, found);
    }
  }
}
