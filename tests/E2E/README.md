# Tests E2E

Playwright (TypeScript, Node 22, Chromium) contra la PWA y el servidor completo en contenedores (ADR-0017, issue 0014).

## Qué levanta el stack

`stack.sh up` usa `deploy/docker-compose.yml` (servidor + PostgreSQL + motor de Blobs con el perfil `rustfs`) más `docker-compose.e2e.yml`:
un contenedor `nginx:alpine` que sirve la salida de `ng build`. Este contenedor es la **alternativa de pruebas** de la nota del issue 0014 (Q30).
Desde 0035, nginx también reenvía `/api`, `/connect`, `/uploads` y `/.well-known` al servidor, así que la PWA y el servidor
comparten origen. `stack.sh` fija `PUBLIC_URL=http://127.0.0.1:4200`, de modo que el *issuer* y las URI de redirección del cliente PWA
coincidan con ese origen. Cuando el Host sirva la PWA (pendiente en el servidor), se eliminan el servicio `pwa` y `nginx.conf`, y
`E2E_PWA_URL` pasa a apuntar al Host.

## Uso

```bash
cd tests/E2E
npm ci
npx playwright install chromium          # en CI: --with-deps
bash ./stack.sh up                       # o npm run stack:up; compila la PWA y la imagen del servidor; espera a la salud
npx playwright test                      # proyecto «setup» (primer arranque) y después «chromium»
npm run test:unit                        # tests de los helpers de la suite (no necesitan stack)
bash ./stack.sh down                     # baja contenedores, redes y volúmenes del proyecto devicecloud-e2e
```

Variables (todas opcionales):

- `E2E_SERVER_URL`: por defecto `http://127.0.0.1:8080`.
- `E2E_PWA_URL`: por defecto `http://127.0.0.1:4200`.
- `E2E_READY_TIMEOUT_MS`: por defecto 120000.
- `E2E_SKIP_PWA_BUILD=1`: no compila la PWA.
- `EXTRA_CA_DIR`: para compilar la imagen detrás de un proxy TLS.
- `E2E_CHROMIUM_PATH`: solo en local, para usar un Chromium ya instalado.
- `E2E_VIDEO=off`: desactiva el vídeo, que necesita ffmpeg.
- `E2E_SUPERADMIN_USER` y `E2E_SUPERADMIN_PASSWORD`: el superadmin que crea y usa la suite.
- `E2E_SERVER_CONTAINER`: el contenedor del que se lee el código de instalación.

## Convenciones

- Los nombres de `describe` y `test` van en español; los identificadores y el código, en inglés.
- Importa `test` y `expect` de `support/fixtures.ts`. Añade dos fixtures:
  - `freshData`: es automática y llama a `support/data.ts`, hoy vacía porque la base arranca vacía; cada épica la amplía.
  - `consoleErrors`.
- El contexto del navegador es nuevo en cada test.
- La traza, la captura y el vídeo solo se guardan cuando el test falla (`retain-on-failure` / `only-on-failure`). En CI se suben como el artefacto `e2e-playwright-report`.
- El global setup (`support/global-setup.ts`) espera a `/health` del servidor y a la PWA. Si alguno no responde en el tiempo límite, aborta antes de ejecutar ningún test y nombra el servicio.
- CI: job `e2e`, solo en `push` a la rama por defecto y en `workflow_dispatch`.

### Identidad (E1, 0035)

- **`specs/primer-arranque.setup.ts`** (proyecto `setup`, del que depende `chromium`):
  - Completa el asistente de primer arranque con el código de instalación, que lee de `docker logs`, y crea el superadmin de `support/identity.ts`.
  - Solo se ejecuta contra un stack recién levantado. Si el primer arranque ya está hecho, se salta con el motivo.
  - Para repetirlo: `bash ./stack.sh down` y después `up`.
- **`support/identity.ts`**: crea usuarios e invitaciones por la API con un access token del superadmin, obtenido con Authorization Code + PKCE desde Node.
  - Las contraseñas no pueden contener el nombre de usuario, porque la política del servidor las rechaza.
  - El servidor del stack E2E sube `Identity__RateLimitPerMinute` a 1000.
- **`page.route` no ve las peticiones que reenvía el *service worker***. Si un test intercepta llamadas a la API, usa `test.use({ serviceWorkers: 'block' })`.
- **`specs/csp.spec.ts`** comprueba tres cosas:
  - `index.html` no lleva scripts *inline*.
  - Cada documento de la PWA, incluido el *fallback* de las rutas de la SPA, lleva la CSP de `pwa.md` §12. nginx la sirve en `location /`, igual que deberá hacerlo el Host.
  - Con esa CSP, la PWA carga en `/auth/callback` y registra el *service worker* mediante la política `devicecloud-sw`.
- **`specs/accesibilidad.spec.ts`** pasa axe (`@axe-core/playwright`, WCAG 2.1 A y AA) por setup, login, invitación, cuenta y administración, en tema claro y oscuro (`colorScheme`). Falla si hay alguna infracción `serious` o `critical`.
  - El helper está en `support/axe.ts`.
  - El asistente de primer arranque se comprueba sustituyendo la respuesta de `GET /api/setup/status`.

## Trampas

- `stack.sh` no tiene permiso de ejecución: lánzalo con `bash ./stack.sh`.
- nginx monta `dist` como volumen. Tras un `ng build` hecho a mano, ejecuta `docker restart devicecloud-e2e-pwa-1`.
- Los contenedores no sobreviven a un reinicio de la máquina si el certificado de `EXTRA_CA_DIR` era temporal. Haz `down` y después `up`.
