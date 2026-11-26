# Tests E2E

Playwright (TypeScript, Node 22, Chromium) contra la PWA y el servidor completo en contenedores (ADR-0017, issue 0014).

## Qué levanta el stack

`stack.sh up` usa `deploy/docker-compose.yml` (servidor + PostgreSQL + motor de Blobs con el perfil `rustfs`) más `docker-compose.e2e.yml`:
un contenedor `nginx:alpine` que sirve la salida de `ng build`. Es la **alternativa de pruebas** de la nota del issue 0014 (Q30):
cuando el issue 0035 (E1) haga que el Host sirva la PWA, el servicio `pwa` y `nginx.conf` se eliminan y `E2E_PWA_URL` apunta al Host.

## Uso

```bash
cd tests/E2E
npm ci
npx playwright install chromium          # en CI: --with-deps
npm run stack:up                         # compila la PWA y la imagen del servidor; espera a la salud
npx playwright test                      # humo + plantillas; falla de inmediato si un servicio no responde
npm run test:unit                        # tests de los helpers de la suite (no necesitan stack)
npm run stack:down                       # baja contenedores, redes y volúmenes del proyecto devicecloud-e2e
```

Variables (todas opcionales): `E2E_SERVER_URL` (def. `http://127.0.0.1:8080`), `E2E_PWA_URL` (`http://127.0.0.1:4200`),
`E2E_READY_TIMEOUT_MS` (120000), `E2E_SKIP_PWA_BUILD=1`, `EXTRA_CA_DIR` (build de la imagen tras un proxy TLS),
`E2E_CHROMIUM_PATH` (solo en local: usar un Chromium ya instalado).

## Convenciones

- Nombres de `describe`/`test` en español; identificadores y código en inglés.
- Importa `test` y `expect` de `support/fixtures.ts`: añade la fixture automática `freshData` (llama a `support/data.ts`, hoy vacía
  porque la base arranca vacía; cada épica la amplía) y `consoleErrors`. El contexto del navegador es nuevo en cada test.
- Traza, captura y vídeo solo cuando el test falla (`retain-on-failure` / `only-on-failure`); en CI se suben como artefacto
  `e2e-playwright-report`.
- El global setup (`support/global-setup.ts`) espera a `/health` del servidor y a la PWA; si alguno no responde en el tiempo límite
  aborta antes de ejecutar ningún test nombrando el servicio.
- La plantilla `specs/ruta-protegida.spec.ts` está en `test.fixme` hasta E1 (0035).
- CI: job `e2e`, solo en `push` a la rama por defecto y en `workflow_dispatch`.
