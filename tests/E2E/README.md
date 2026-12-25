# Tests E2E

Playwright (TypeScript, Node 22, Chromium) contra la PWA y el servidor completo en contenedores (ADR-0017, issue 0014).

## Qué levanta el stack

`stack.sh up` usa `deploy/docker-compose.yml` (servidor + PostgreSQL + motor de Blobs con el perfil `rustfs`) más `docker-compose.e2e.yml`,
que solo ajusta el entorno del servidor.

Desde 0035 (Q30), la imagen del servidor compila la PWA y el Host la sirve en el mismo origen que la API: `/api`, `/connect`,
`/uploads` y `/.well-known` los atiende el servidor, y el resto de rutas GET son ficheros del build o el *fallback* a `index.html`.
El contenedor nginx de 0014 ya no existe. `stack.sh` fija `PUBLIC_URL=http://127.0.0.1:8080` (el puerto publicado del Host), de modo
que el *issuer* y las URI de redirección del cliente PWA coincidan con ese origen.

## Uso

```bash
cd tests/E2E
npm ci
npx playwright install chromium          # en CI: --with-deps
bash ./stack.sh up                       # o npm run stack:up; compila la imagen del servidor (con la PWA); espera a la salud
npx playwright test                      # proyecto «setup» (primer arranque) y después «chromium»
npm run test:unit                        # tests de los helpers de la suite (no necesitan stack)
bash ./stack.sh down                     # baja contenedores, redes y volúmenes del proyecto devicecloud-e2e
```

Variables (todas opcionales):

- `E2E_SERVER_URL`: por defecto `http://127.0.0.1:8080`.
- `E2E_PWA_URL`: por defecto, el valor de `E2E_SERVER_URL` (el Host sirve la PWA).
- `E2E_READY_TIMEOUT_MS`: por defecto 120000.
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
  - Cada documento de la PWA, incluido el *fallback* de las rutas de la SPA, lleva la CSP de `pwa.md` §12, que sirve el Host.
  - Con esa CSP, la PWA carga en `/auth/callback` y registra el *service worker* mediante la política `devicecloud-sw`.
- **`specs/accesibilidad.spec.ts`** pasa axe (`@axe-core/playwright`, WCAG 2.1 A y AA) por setup, login, invitación, cuenta y administración, en tema claro y oscuro (`colorScheme`). Falla si hay alguna infracción `serious` o `critical`.
  - El helper está en `support/axe.ts`.
  - El asistente de primer arranque se comprueba sustituyendo la respuesta de `GET /api/setup/status`.

### Base de la interfaz (E5, 0152)

- `expectNoA11yViolations(page, nombre)` de `support/axe.ts` falla con cualquier infracción `serious` o `critical` (WCAG 2.1 A y AA). El tema se elige con `test.use({ colorScheme })`.
- Proyectos: `chromium` (escritorio) ejecuta toda la suite; `mobile` (Pixel 7) solo los tests cuyo título o `describe` lleva `@mobile`.
- `support/components-server.mjs` (lo arranca `webServer` en el puerto 4300) compila la PWA con la configuración `production,e2e`, que añade `/dev/components`, y la sirve con la CSP de producción. La imagen del servidor no incluye esa página.
- `specs/navegacion.spec.ts` (0153) comprueba el menú por rol, el guard y la banda «Sin conexión» (`context.setOffline`); sus tests `@mobile` corren además con la barra inferior.

### Explorador (E5, 0154)

- `support/nodes.ts` prepara datos por API: `api`, `createFolder`, `childId`, `setAce`, `trashAndPurge`, `waitForThumbnail` y `jpeg(page, color)` (un JPEG real dibujado en el navegador, sin binarios en el repositorio).
- `support/uploads.ts`: `uploadFiles(bearer, parentNodeId, [{ path, content }], concurrency)` registra el lote en `POST /api/uploads/interactive` y sube cada fichero por tus; respeta `Retry-After`. Con `concurrency` 4 no supera los límites por usuario de PATCH simultáneos.
- El entorno sube `Ingest__InteractiveTusRequestsPerMinute` a 60000 (por defecto 600) para preparar la carpeta de 2000 ficheros.

## App Android (sin stack)

`npm run test:native` sirve el build `android` de la PWA en `https://localhost` con un puente nativo simulado y un servidor
simulado, OpenID Connect incluido (0244; 0245: entrar, cancelar, cerrar sesión). CI lo ejecuta en el job `frontend`. La app se sirve con la CSP de `ContentSecurityPolicy.kt`, y cualquier violación, excepción o error de consola hace fallar el test. Antes: `npx ng build --configuration android` en `src/Web/devicecloud-pwa`. Sin ese build, los tests se saltan.
No sustituye a la prueba en un móvil: ni el WebView de Android ni el plugin Kotlin intervienen.

## Trampas

- `stack.sh` no tiene permiso de ejecución: lánzalo con `bash ./stack.sh`.
- La PWA va dentro de la imagen del servidor: tras cambiar la PWA, vuelve a ejecutar `bash ./stack.sh up` para reconstruir la imagen.
- Los contenedores no sobreviven a un reinicio de la máquina si el certificado de `EXTRA_CA_DIR` era temporal. Haz `down` y después `up`.
- El certificado del anillo de Data Protection se genera en `tests/E2E/.secrets/` (ignorado por git) y se conserva mientras exista la pila, para que un contenedor reiniciado lo encuentre; `down` lo borra junto con los volúmenes. No lo borres a mano con la pila levantada: el anillo del volumen está cifrado con él.

## App Android (issue 0254)

Recorrido de la app en un emulador contra la pila, con TLS. Antes, la APK de depuración (`ng build --configuration android`, `cap sync android`, `./gradlew assembleDebug`) y `npm ci` aquí.

```bash
bash android/run.sh up
../../src/Web/devicecloud-pwa/android/emulator-tests.sh --exec -- bash "$PWD/android/run.sh" test copy   # KVM y ANDROID_HOME
bash android/run.sh down
```

Los escenarios borran las fotos y los documentos del emulador: solo aceptan un serie `emulator-*`.
