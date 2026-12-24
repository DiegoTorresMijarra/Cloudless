import { findViolations, SourceFile } from '../testing/structure-rules';

async function sources(): Promise<SourceFile[]> {
  // Variable specifier: the unit-test bundle targets the browser, the tests run on Node.
  const name = 'node:fs';
  const fs = await import(/* @vite-ignore */ name);
  const root = 'src/app';
  return (fs.readdirSync(root, { recursive: true }) as string[])
    .map((path) => path.replaceAll('\\', '/'))
    .filter((path) => /\.(ts|html)$/.test(path) && !path.endsWith('.spec.ts') && !path.endsWith('form-testing.ts'))
    .map((path) => ({ path, content: fs.readFileSync(`${root}/${path}`, 'utf8') as string }));
}

const component = (template: string, imports = '') =>
  `import { Component } from '@angular/core';\n${imports}\n@Component({ selector: 'x', template: \`${template}\` })\nexport class X {}`;

describe('structure rules (pwa.md section 2.2)', () => {
  it('holds for every source under src/app', async () => {
    const files = await sources();
    expect(files.length).toBeGreaterThan(30);
    expect(findViolations(files)).toEqual([]);
  });

  it.each([
    ['[innerHTML]', 'features/a/x.ts', component('<div [innerHTML]="html"></div>'), 'innerHTML'],
    ['[innerHTML] in an HTML file', 'features/a/x.html', '<div [innerHTML]="html"></div>', 'innerHTML'],
    ['innerHTML assignment', 'shared/ui/x.ts', 'export const f = (e: Element, v: string) => (e.innerHTML = v);', 'innerHTML'],
    ['tus-js-client outside the adapter', 'core/upload/upload-queue.ts', "import { Upload } from 'tus-js-client';", 'tus-js-client'],
    ['a lazy tus-js-client outside the adapter', 'features/a/x.ts', "export const f = () => import('tus-js-client');", 'tus-js-client'],
    ['bypassSecurityTrust', 'core/x.ts', 'export const f = (s: any, v: string) => s.bypassSecurityTrustHtml(v);', 'bypassSecurityTrust'],
    ['HttpClient in a component', 'shared/ui/x.ts', component('<p></p>', "import { HttpClient } from '@angular/common/http';"), 'HttpClient'],
    ['HttpClient in a feature', 'features/a/x.service.ts', "import { HttpClient } from '@angular/common/http';", 'HttpClient'],
    ['a feature importing another', 'features/admin/users/x.ts', "import { Y } from '../../devices/y';", 'devices'],
    ['a lazy import of another feature', 'features/a/x.ts', "export const f = () => import('../b/y');", 'feature'],
    ['untranslated text', 'features/a/x.ts', component('<p>Hola mundo</p>'), 'i18n'],
    ['untranslated text in a block', 'features/a/x.ts', component('@if (a) { <p>Hola</p> }'), 'i18n'],
    ['untranslated attribute', 'features/a/x.ts', component('<button aria-label="Cerrar"></button>'), 'i18n'],
    ['literal text in a binding', 'features/a/x.ts', component("<p i18n>{{ busy ? 'Guardando cambios' : '' }}</p>"), 'literal'],
    ['Capacitor outside shared/native', 'features/a/x.ts', "import { Capacitor } from '@capacitor/core';", '@capacitor'],
    ['a lazy Capacitor import outside shared/native', 'core/x.ts', "export const f = () => import('@capacitor/core');", '@capacitor'],
    ['a side-effect Capacitor import', 'shared/ui/x.ts', "import '@capacitor/android';", '@capacitor'],
    ['a Capacitor re-export', 'shared/api/x.ts', 'export * from "@capacitor/core";', '@capacitor'],
    ['an image without crossorigin', 'features/a/x.ts', component('<img [src]="url" alt="" />'), 'crossorigin'],
    ['a video without crossorigin', 'features/a/x.ts', component('@if (a) { <video [src]="url"></video> }'), 'crossorigin'],
    ['an audio with another crossorigin', 'features/a/x.ts', component('<audio crossorigin="use-credentials" [src]="url"></audio>'), 'crossorigin'],
    ['an iframe', 'features/a/x.ts', component('<iframe [src]="url" title="x" i18n-title></iframe>'), 'iframe'],
    ['an iframe in a block', 'shared/ui/x.ts', component('@if (a) { <iframe></iframe> }'), 'iframe'],
  ])('detects %s', (_, path, content, expected) => {
    expect(findViolations([{ path, content }]).join('\n')).toContain(expected);
  });

  it('lets media with crossorigin="anonymous" through', () => {
    const template = '<img crossorigin="anonymous" alt="" /><video crossorigin="anonymous"></video><audio crossorigin="anonymous"></audio>';
    expect(findViolations([{ path: 'features/a/x.ts', content: component(template) }])).toEqual([]);
  });

  it('lets shared/native import Capacitor', () => {
    expect(
      findViolations([{ path: 'shared/native/x.ts', content: "import { registerPlugin } from '@capacitor/core';" }]),
    ).toEqual([]);
  });

  it('accepts translated text, shared imports and HttpClient in shared/api', () => {
    expect(
      findViolations([
        {
          path: 'features/a/x.ts',
          content: component(
            '<p i18n>Hola {{ name }}</p><button i18n-aria-label aria-label="Cerrar">×</button>',
            "import { Y } from '../../shared/ui/y';\nimport { Z } from './z';",
          ),
        },
        { path: 'shared/api/x.ts', content: "import { HttpClient } from '@angular/common/http';" },
      ]),
    ).toEqual([]);
  });
});
