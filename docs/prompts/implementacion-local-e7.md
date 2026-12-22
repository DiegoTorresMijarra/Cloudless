# Prompt de arranque — Implementación local de E7 App Android

Prompt para la sesión de **implementación** de la épica E7 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E7 ([epica-07.md](epica-07.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E7 App Android** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/07-app-android/` (0221–0258) siguiendo `docs/modules/app-android.md`, `protocolo-backup.md` §9 y las secciones «Ampliaciones de E7» de `identity.md` (§14), `backup.md` (§16) y `pwa.md` (§15): en el servidor, la app en la versión del agente y en el catálogo, la incidencia `client_source_access_lost`, el cliente OAuth `devicecloud-android` y CORS para el origen de la app; en el cliente, el proyecto Android con Capacitor 8, el motor Kotlin (`:engine`) y el plugin `devicecloud-backup` (orígenes SAF, MediaStore y acceso a todos los archivos con salvaguardas, índice SQLite, tus, pauta con WorkManager, segundo plano por tramos con `dataSync` y UIDT, credencial en el Android Keystore), la concha (PWA empaquetada, CSP, puente limitado, inicio de sesión en una Activity propia con un WebView aislado y sin puente, [ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)), las pantallas del móvil, las notificaciones y la actualización del APK; y la publicación del APK firmado. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde (0257 es manual y la ejecuta el usuario).

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. los DTOs y el filtro de versión de 0108, `GET /api/backup/device/jobs` de 0110, el endpoint tus y su suite de contrato de 0115–0117, la gracia de las Sesiones `Device` de 0034, `force-relink` de 0135, el `write` sobre el `File` existente de 0145, la subida interactiva de 0147, la validación de rutas de 0148, la base de la PWA de 0152–0153, la pantalla de Jobs de 0169, la versión del agente y el catálogo de 0180–0181, `unlink` de 0182, la API cerrada a las Sesiones `Device` de 0217, la release de 0209 y la página de instalación de 0210). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E7: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/app-android.md` entero; `agente-pc.md` §3, §4, §5, §7, §12 y §13 (las reglas de E6 que la app reutiliza y que app-android.md cita); `protocolo-backup.md` entero (es el contrato); de los demás módulos, estas secciones (las ampliaciones de E7 y las que citan sus issues): `identity.md` §6.4, §6.5, §6.6, §14; `backup.md` §16; `pwa.md` §15; `agente-pc.md` §19; `cliente-dotnet.md` §2, §3, §5; ADR-0002, ADR-0008, ADR-0010, ADR-0012, ADR-0013, ADR-0017, ADR-0018, ADR-0031, ADR-0032, **ADR-0033** y **ADR-0034**; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E1–E6 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md` (Q105–Q107 y las que se abran después); y, si ya existe, `docs/research/07-spike-s3-android.md` (resultado de 0006). Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue). Al encargar un issue que hable con el servidor (protocolo, cliente o API del Dispositivo), añade al encargo las secciones de `protocolo-backup.md` que use.
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e7.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose). La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E7 (cada fase añade a lo de las anteriores):

| Fase de E7 | Issues de E7 | Necesita implementado antes |
|---|---|---|
| **A. Servidor** (la app en la versión del agente y en el catálogo, `client_source_access_lost`, cliente OAuth `devicecloud-android` y cuenta dueña al vincular, CORS también en los tickets de contenido) | 0221–0223 | Spikes 0001 (proyecto `tests/Contracts`) y 0005 (versión de `tusdotnet`). E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0046, 0048–0066 y 0068. E3: 0074–0079, 0083–0086, 0092 y 0094. E4: 0100–0127. E5: 0136–0139, 0141, 0145–0147 y 0150. E6: 0180 y 0181 |
| **B. Base del proyecto Android y del motor** (Capacitor, módulos, DTOs, canal HTTP, puertos, credencial, sesión, clientes del protocolo y tus, estado SQLite y concesión única) | 0224–0232 | Lo anterior + E0: 0012 y 0014. E1: 0027, 0034, 0035, 0037 y 0135. E5: 0152. E6: 0179 y 0182 |
| **C. Adaptadores de plataforma** (SAF con árboles y documentos, MediaStore, rutas directas, condiciones, notificaciones) | 0233–0236 | Lo anterior |
| **D. Motor, pauta y mecánica del segundo plano** (tramos, `dataSync`, UIDT, reanudación) — **no espera a S3** | 0237–0243 | Lo anterior |
| **E. Concha, puente y pantallas** (PWA empaquetada, CSP, inicio de sesión en un WebView aislado, puente, vinculación, selector de orígenes, estado, notificaciones) | 0244–0250 | Lo anterior + E3: 0087. E5: 0143, 0148, 0153–0155 y 0169–0171 (0143 exige antes 0178, que E5 implementa en su fase B aunque no figure en `depende_de`) |
| **F. Actualización y publicación del APK** | 0251–0253 | Lo anterior + E0: 0013. E6: 0183–0201, 0203 y 0207–0210 (por 0209, la release de los paquetes del agente, que reutiliza 0252) |
| **G. Verificación en el emulador** | 0254–0256 | Lo anterior + E6: 0217 |
| **H. Ajuste con S3 y móvil real** — **espera a S3** | **0258**, después 0257 | Lo anterior + **spike 0006** (medición en el móvil real, la ejecuta el usuario; su resultado en `docs/research/07-spike-s3-android.md`). 0257 la ejecuta el usuario en su móvil **después** de 0258 aunque no lo declare: 0258 se creó en la revisión del PR #16 con un número mayor y la numeración solo admite dependencias a números menores (**excepción de orden documentada**) |

Ningún issue depende de otro de una fase posterior, todas las dependencias declaradas tienen número menor y no hay ciclos (comprobado con el mismo script). La hoja de ruta pone E6 entera antes de E7: lo de arriba es el **mínimo**; si E6 está completa, no hace falta comprobar issue a issue. **No hacen falta** para E7: los spikes S2, S4 y S5 (0002–0004, 0007–0010), 0047 (adaptador S3 de producción), E0 0011, 0015 y 0099, E1 0032, 0036, 0038–0040 y 0073, E2 0067, 0069 y 0071, E3 0080–0082, 0088–0091, 0093 y 0095–0098, E4 0128–0134, E5 0140, 0142, 0144, 0149, 0151, 0156–0168 y 0172–0178 (salvo 0178 como prerrequisito de 0143), y E6 0202, 0204–0206, 0211–0216 y 0218–0220.

### Qué espera a S3

El usuario decidió especificar E7 ya, con cifras provisionales. Tras la revisión del PR #16 (B4), **solo esperan a la medición 0006 el ajuste 0258 y la lista de comprobación 0257** (fase H); las fases A–G, incluida la mecánica del segundo plano (0242) y las pruebas en el emulador (0254–0256), se implementan antes. Mientras no esté 0006:
- Implementa A–G con las **propuestas locales** de app-android.md §15 (`SliceMaxDuration` 8 min, `MaxParallelUploads` 2, `UploadChunkMaxBytes` 8 MiB, `TokenRequestTimeout` 4 s…): son ajustes de `EngineSettings`, así que cambiarlas después no toca la lógica.
- Cuando 0006 esté hecha, haz 0258: lee `docs/research/07-spike-s3-android.md`; si la medición desaconseja la estrategia de tramos, `dataSync` y UIDT de app-android.md §7, **para** y abre una pregunta en el handoff (no cambies ADR-0010 ni ADR-0033 por tu cuenta).
- 0257 (lista de comprobación en el móvil real) la ejecuto yo con la app de E7 después de 0258; ajusta las cifras con su resultado en un PR aparte si hace falta.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- **A antes que nada**: 0225 genera las muestras JSON del protocolo con los campos de 0221; 0222 y 0223 hacen falta para que la PWA del APK inicie sesión y llame a la API (0244, 0245).
- 0224 fija la lista de dependencias permitidas (Q105): una dependencia nueva hace fallar la CI hasta que yo la apruebe.
- 0232 incluye la concesión de una sola Ejecución (`RunGate`), que la revisión del PR #16 (B4) adelantó desde 0243 para que exista antes de la pauta (0241) y de la mecánica (0242).
- 0227 antes que los adaptadores (0228, 0232–0236): las suites de contrato se escriben contra los dobles y después los adaptadores reales las heredan (Robolectric donde basta; el emulador para SAF, MediaStore, Keystore y el instalador).
- 0229 depende de la gracia de 0034: si el refresco con respuesta perdida no funciona contra el servidor real, el fallo es de 0034 y se corrige allí, en el mismo PR y diciéndolo.
- 0237 → 0238 → 0239 → 0240: escaneo, salvaguardas de borrados, plan y subidas. Las salvaguardas de 0238 son la parte con más riesgo de pérdida de datos: sus tablas de casos van primero.
- 0244 antes que cualquier pantalla del APK: CSP, puente limitado y exclusión de las copias de seguridad. 0246 añade las confirmaciones nativas: ninguna pantalla llama a `link`, `unlink` ni `configureServer` sin ellas.
- 0252 necesita los secretos de firma (clave de Android y de minisign) en GitHub Actions; si no están, el *job* falla a propósito y me lo dices.
- 0254–0256 necesitan el *job* de emulador con KVM en la CI; hazlos en cuanto estén sus dependencias.

**PRs**: si E1–E6 están completos, las fases A–G van en una rama y un PR; la fase H (0258 y 0257), en otro cuando esté 0006. Si no, un PR por fase, cada uno solo con issues de E7 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt, y además la subsección «Qué espera a S3» de «Prerrequisitos y orden por fases».

### Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0010, ADR-0033 y ADR-0034)

- Servidor: monolito modular hexagonal; los adaptadores de entrada solo llaman a casos de uso; CORS solo para `Network:Cors:AppOrigins` y solo en las rutas con `Authorization` o los tickets de contenido (nunca en las de la cookie de autorización).
- App: `:engine` sin Android ni Capacitor; los adaptadores no importan Capacitor ni `WebView`; el puente nunca devuelve ni acepta tokens; solo atiende al marco principal de `https://localhost` (sin puente heredado, `allowNavigation` vacío, sin `iframe`, marco principal limitado a `https://localhost/`, `CapacitorHttp` y `CapacitorCookies` desactivados y el plugin `WebView` sustituido); lo sensible (`configureServer`, confirmar `link` con la cuenta dueña, `unlink`, instalar) exige confirmación nativa. El inicio de sesión va en `AuthActivity`, en otro proceso y sin puente.
- Un borrado solo se envía si la comprobación final da `Missing` con la regla B2 (sonda nueva con la misma identidad, permiso y carpeta padre listada); si no, `Unknown` y no se envía.
- La credencial del Dispositivo solo en el plugin, cifrada con el Keystore, en `noBackupFilesDir`, y el refresh rotado se persiste **antes** de usar el token nuevo, en un contexto no cancelable.
- Un origen sin línea base, con el permiso perdido o parcial, en un volumen ausente, con la versión de MediaStore cambiada o vacío de forma sospechosa **nunca** produce borrados (app-android.md §4.5).
- Una sola Ejecución a la vez (concesión en SQLite y `Mutex`); solo el dueño refresca la credencial.
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Origen, Pauta, Índice local, Dispositivo…). Código, identificadores y commits en inglés; documentación y textos de la app y de la PWA en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza el documento del módulo afectado en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición, nunca con `sed`, y comprueba después que el H1 sigue intacto y que la tabla es contigua y sin duplicados.
- No cambies el stack ni añadas dependencias Gradle, npm, herramientas ni acciones de CI que no estén en los ADRs, en las preguntas resueltas o en la lista de Q105 (resuelta) sin preguntarme antes. Usa solo las de [app-android.md §2.5](../modules/app-android.md#25-dependencias-q105).
- Q105, Q106 y Q107 están resueltas (PR #17) tal como estaban aplicadas: impleméntalas así. Las decisiones del usuario de la revisión del PR #16 (U1–U4, 2026-11-10) ya están en los issues: inicio de sesión en un WebView aislado (ADR-0034), `keep` propuesto para «Cámara y galería», ficheros sueltos y `org.json:json` con `kotlinx-coroutines-core` en `:engine`.
- No implementes nada de E8 en adelante: ni Web Push, ni la consulta periódica de avisos del servidor (E9), ni restauración desde la app, ni autoactualización silenciosa, ni Google Play.

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 y npm, Docker en marcha (Testcontainers y la imagen del servidor), JDK 21, el SDK de Android con `platform-tools`, `build-tools`, `platforms;android-36` y las imágenes del emulador de las API 36 y 29 (con KVM o aceleración del sistema), y un móvil Android 15 o posterior para 0257.

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release                            # incluye la generación de las muestras de 0225
dotnet test tests/Architecture.Tests -c Release
dotnet test tests/Integration -c Release                     # CORS, cliente OAuth, catálogo con APK

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build && npx ng build --configuration android && npx cap sync android
cd android && ./gradlew check                                # JVM, Robolectric, lista de dependencias y reglas
./gradlew assembleDebug
./gradlew connectedDebugAndroidTest                          # con un emulador arrancado: contrato e integración (0228, 0233–0236, 0251, 0254–0256)

cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0253 y las pantallas en modo navegador con axe
```

- Las pruebas instrumentadas necesitan el servidor en contenedor alcanzable desde el emulador en `10.0.2.2` con la CA de pruebas de `debug-overrides`.
- Antes de cada push: build, unitarios, arquitectura y los tests filtrados a lo que toques. Las suites completas las pasa la CI (`.github/workflows/ci.yml`, con `workflow_dispatch` al cerrar cada fase y antes de fusionar; skill `pm`, §2). Los *jobs* `android` y `android-e2e` se añaden a la CI cuando existan.

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos». En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde (.NET y las reglas de 0224); build sin avisos; `./gradlew check` en verde; APK de depuración y de publicación (sin firmar en los PR) construidos.
- `docs/modules/app-android.md`, `protocolo-backup.md` §9 y las secciones de E7 de los módulos al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E6 siguen en verde; 0254 (E2E en el emulador), 0255 (fallos) y 0256 (seguridad) en verde; 0257 ejecutado por mí con sus resultados en `docs/research/07-spike-s3-android.md` y las cifras ajustadas.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E7

Las decisiones del usuario de E7 (2026-11-10) ya están en los issues. Estas preguntas se abrieron al especificar E7, con la propuesta conservadora aplicada de forma provisional:

| Pregunta | Qué hacer al implementar |
|---|---|
| Q105 (dependencias de la app) | Solo Capacitor 8, WorkManager, OkHttp, `androidx.webkit`, `kotlinx-coroutines-core` y `org.json:json` (`compileOnly`) en `:engine` (estas dos, decisión del usuario U4) y, en tests, JUnit, Robolectric, AndroidX Test, UI Automator y `mockwebserver`; lista de dependencias permitidas en la CI (0224) |
| Q106 (origen de la PWA en el APK) | **Resuelta**: inicio de sesión con U1 (ADR-0034: Activity propia con WebView aislado, 0222, 0245) y origen confirmado en el PR #17: PWA empaquetada en `https://localhost` y CORS solo para ese origen, con `Authorization` o ticket de contenido (0223, 0244) |
| Q107 (CA del usuario) | `network_security_config` con CA del sistema y del usuario, sin texto en claro ni excepciones TLS (0226, 0244) |

Si al implementar ves un problema, pregúntame antes de desviarte.
