// Writes src/locale/messages.es.xlf, or with --check fails when the committed file is out of date (pwa.md section 10.3).
// Source locations are removed and the units sorted by id, so that the file only changes when a text does.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import ts from 'typescript';

const root = join(import.meta.dirname, '..');
const committed = join(root, 'src/locale/messages.es.xlf');

function normalize(xliff) {
  const unit = /[ \t]*<trans-unit id="([^"]*)"[\s\S]*?<\/trans-unit>\r?\n/g;
  const units = [...xliff.matchAll(unit)]
    .map(([text, id]) => ({ id, text: text.replace(/[ \t]*<context-group purpose="location">[\s\S]*?<\/context-group>\r?\n/g, '') }))
    .sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  if (units.length === 0) throw new Error('No translation units in the extracted file.');
  let next = 0;
  return xliff.replace(unit, () => units[next++].text);
}

/** A sentence of the error catalog without $localize is never extracted, so the file would not miss it. */
function untranslated(file) {
  const source = ts.createSourceFile(file, readFileSync(join(root, file), 'utf8'), ts.ScriptTarget.Latest, true);
  const found = [];
  const visit = (node) => {
    // Inside $localize the text is extracted; only its substitutions are looked into.
    if (ts.isTaggedTemplateExpression(node) && node.tag.getText() === '$localize') {
      if (ts.isTemplateExpression(node.template)) node.template.templateSpans.forEach((span) => visit(span.expression));
      return;
    }
    const literal = ts.isStringLiteralLike(node) || ts.isTemplateHead(node) || ts.isTemplateMiddle(node) || ts.isTemplateTail(node);
    if (literal && /\p{L} +\p{L}/u.test(node.text)) found.push(`${file}:${source.getLineAndCharacterOfPosition(node.getStart()).line + 1}: ${node.text}`);
    ts.forEachChild(node, visit);
  };
  visit(source);
  return found;
}

function extract() {
  const temporary = mkdtempSync(join(root, '.i18n-'));
  try {
    execFileSync(process.execPath, [join(root, 'node_modules/@angular/cli/bin/ng.js'), 'extract-i18n', '--output-path', relative(root, temporary)], {
      cwd: root,
      stdio: ['ignore', 'ignore', 'inherit'],
    });
    return normalize(readFileSync(join(temporary, 'messages.es.xlf'), 'utf8'));
  } finally {
    rmSync(temporary, { recursive: true, force: true });
  }
}

const missing = untranslated('src/app/core/http/error-messages.ts');
if (missing.length > 0) {
  console.error(`Texts of the error catalog without $localize:\n${missing.join('\n')}`);
  process.exit(1);
}

const current = extract();
if (!process.argv.includes('--check')) {
  writeFileSync(committed, current);
} else if (readFileSync(committed, 'utf8') !== current) {
  console.error('src/locale/messages.es.xlf is out of date: run "npm run i18n" and commit the result.');
  process.exitCode = 1;
}
