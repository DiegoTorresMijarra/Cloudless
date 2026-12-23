// Fails when `ng extract-i18n` gives a file that differs from the committed one (pwa.md section 10.3).
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { join, relative } from 'node:path';

const root = join(import.meta.dirname, '..');
const temporary = mkdtempSync(join(root, '.i18n-check-'));
try {
  execFileSync(process.execPath, [join(root, 'node_modules/@angular/cli/bin/ng.js'), 'extract-i18n', '--output-path', relative(root, temporary)], {
    cwd: root,
    stdio: ['ignore', 'ignore', 'inherit'],
  });
  const read = (directory) => readFileSync(join(directory, 'messages.es.xlf'), 'utf8');
  if (read(temporary) !== read(join(root, 'src/locale'))) {
    console.error('src/locale/messages.es.xlf is out of date: run "npm run i18n" and commit the result.');
    process.exitCode = 1;
  }
} finally {
  rmSync(temporary, { recursive: true, force: true });
}
