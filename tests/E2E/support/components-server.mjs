// Builds the PWA with the sample page of shared/ui (configuration `e2e`, absent from the image) and serves it
// with the production Content Security Policy of docs/modules/pwa.md section 12. No backend is involved.
import { execSync } from 'node:child_process';
import { createReadStream, existsSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, resolve } from 'node:path';

const pwa = resolve(import.meta.dirname, '../../../src/Web/devicecloud-pwa');
const root = join(pwa, 'dist-e2e/browser');
const port = Number(process.argv[2] ?? 4300);

if (!existsSync(join(pwa, 'node_modules'))) execSync('npm ci', { cwd: pwa, stdio: 'inherit' });
execSync('npx ng build --configuration production,e2e', { cwd: pwa, stdio: 'inherit' });

const csp =
  "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; " +
  "media-src 'self'; connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'self'; " +
  "form-action 'self'; frame-ancestors 'none'; require-trusted-types-for 'script'; " +
  'trusted-types angular angular#bundler devicecloud-sw';
const types = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript',
  '.css': 'text/css',
  '.json': 'application/json',
  '.webmanifest': 'application/manifest+json',
  '.ico': 'image/x-icon',
  '.png': 'image/png',
  '.svg': 'image/svg+xml',
};

createServer((request, response) => {
  const path = join(root, new URL(request.url, 'http://x').pathname);
  const file = path.startsWith(root) && existsSync(path) && statSync(path).isFile() ? path : join(root, 'index.html');
  response.writeHead(200, {
    'Content-Type': types[extname(file)] ?? 'application/octet-stream',
    'Content-Security-Policy': csp,
  });
  createReadStream(file).pipe(response);
}).listen(port, '127.0.0.1');
