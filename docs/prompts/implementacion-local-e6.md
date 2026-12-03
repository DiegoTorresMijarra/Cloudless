# Prompt de arranque — Implementación local de E6 Agente PC

Prompt para la sesión de **implementación** de la épica E6 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E6 ([epica-06.md](epica-06.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E6 Agente PC** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/06-agente-pc/` (0179–0220; 0217–0220 salen de la revisión del PR #14 y van en la fase que indica la tabla) siguiendo `docs/modules/agente-pc.md`, `docs/modules/cliente-dotnet.md`, `protocolo-backup.md` §8 y las secciones «Ampliaciones de E6» de `backup.md` (§15), `identity.md` (§13), `storage.md` (§13) y `pwa.md` (§14): en el servidor, el límite de subida por Dispositivo, la versión del agente, el catálogo y la descarga de paquetes, la desvinculación desde el agente y los endpoints de restauración; en el cliente, `DeviceCloud.Client` y el agente PC como proceso del usuario (motor de backup, salvaguardas de borrados, pauta, credencial, CLI, restauración, avisos de versión); los instaladores (MSI por usuario, `.deb`, `tar.gz`) y su publicación; y las dos pantallas de la PWA. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. los DTOs de `Shared/DeviceCloud.Contracts` y el filtro de versión de 0108, `GET /api/backup/device/jobs` de 0110, el endpoint tus y el cliente tus de pruebas de 0115–0117, `IBackupQueries` y `GET /api/backup/devices/{id}/status` de 0127, la gracia de las Sesiones `Device` de 0034, `POST /api/devices/{id}/force-relink` de 0135, el filtrado por `read` de 0139, el `write` sobre el `File` existente de 0145, la pantalla de Jobs de 0169, el Dockerfile de 0012 y el *workflow* de release de 0013). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E6: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/agente-pc.md` y `cliente-dotnet.md` enteros; `protocolo-backup.md` entero (es el contrato); de los demás módulos, estas secciones (las ampliaciones de E6 y las que citan sus issues): `identity.md` §6.5, §6.6, §13; `storage.md` §13; `authorization.md` §15; `backup.md` §2.2, §2.4, §2.6, §6, §14.3, §15; `ingest.md` §7.1; `pwa.md` §14; ADR-0002, ADR-0008, ADR-0012, ADR-0013, ADR-0017, ADR-0018, ADR-0026, ADR-0031 y ADR-0032; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E1–E5 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md` (Q94–Q104 y las que se abran después). Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue). Al encargar un issue que hable con el servidor (protocolo, cliente o API del Dispositivo), añade al encargo las secciones de `protocolo-backup.md` que use.
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e6.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose). La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E6 (cada fase añade a lo de las anteriores):

| Fase de E6 | Issues de E6 | Necesita implementado antes |
|---|---|---|
| **A. Servidor** (límite de subida, versión del agente, catálogo de paquetes, desvincular, restauración, API REST cerrada a las Sesiones `Device`) | 0179–0185 y 0217 | Spikes 0001 (proyecto `tests/Contracts`) y 0005 (versión de `tusdotnet`). E0: 0012 y 0014. E1: 0016–0031, 0033–0035, 0037 y 0135. E2: 0041–0046, 0048–0066 y 0068. E3: 0074–0079, 0083–0086, 0092 y 0094. E4: 0100–0127. E5: 0139 y 0150 |
| **B. Base del agente y `DeviceCloud.Client`** | 0186–0192 | Lo anterior |
| **C. Adaptadores de plataforma** (Linux y Windows) | 0193–0195 | Lo anterior |
| **D. Motor de backup y proceso en segundo plano** | 0196–0202 | Lo anterior + E5: 0145 (`write` sobre el `File` existente, D5, que cambia el resultado de las subidas del backup) |
| **E. CLI, restauración, avisos de versión, condiciones y papelera de Linux y log a ficheros** | 0203–0206, 0218 y 0219 | Lo anterior |
| **F. Instaladores, release, PWA y `unlink`** | 0207–0211 y 0220 | Lo anterior + E0: 0013 (pipeline de release). E3: 0087. E5: 0143, 0148, 0152–0155 y 0169 (0143 exige antes 0178, que E5 implementa en su fase B aunque no figure en `depende_de`) |
| **G. Verificación** | 0212–0216 | Lo anterior + E3: 0089 y 0090 (auditoría completa y su consulta) |

Ningún issue depende de otro de una fase posterior, todas las dependencias declaradas tienen número menor y no hay ciclos (comprobado con el mismo script). La hoja de ruta pone E5 entera antes de E6: lo de arriba es el **mínimo**; si E5 está completa, no hace falta comprobar issue a issue. **No hacen falta** para E6: los spikes S2, S4 y S5 y la medición 0006 (0002–0004, 0006–0010), 0047 (adaptador S3 de producción), E0 0011, 0015 y 0099, E1 0032, 0036, 0038–0040 y 0073, E2 0067, 0069 y 0071, E3 0080–0082, 0088, 0091, 0093 y 0095–0098, E4 0128–0134, y de E5 todo lo que no aparece en la tabla.

### Prerrequisito humano (lo hace el usuario, no el agente)

- **Clave minisign** (U3, Q98): el usuario genera el par con `minisign -G`, guarda la clave privada **fuera del repositorio** (secreto cifrado de GitHub Actions) y entrega la **clave pública**. Sin ella, la fase F no se puede cerrar con la clave real: 0209 publica la clave pública en `docs/`, en `install.sh`, en `devicecloud-agent version` y en `Agent:SigningPublicKey`, y 0252 (E7) firma también el APK con ella. El agente puede dejar todo listo con una clave de pruebas generada en la CI, que se sustituye al llegar la real, pero **no inventa ni genera la clave definitiva**. Pídela antes de empezar la fase F.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- **A antes que nada**: el agente consume los endpoints nuevos (0189 depende de 0179, 0181 y 0185). 0180 → 0181: el catálogo calcula `updateAvailable` con la versión que guarda 0180.
- 0186 quita del agente `Microsoft.Extensions.Hosting.WindowsServices` (ADR-0031 sustituye a ADR-0011): el agente no es un servicio del sistema.
- 0188 depende de la gracia de 0034: si el refresco con respuesta perdida no funciona contra el servidor real, el fallo es de 0034 y se corrige allí, en el mismo PR y diciéndolo.
- 0191 antes que los adaptadores (0193–0195): las suites de contrato se escriben contra los fakes y después los adaptadores reales las heredan.
- 0196 → 0197 → 0198 → 0199: escaneo, salvaguardas de borrados, plan y subidas. Las salvaguardas de 0197 son la parte con más riesgo de pérdida de datos: sus tablas de casos van primero.
- 0201 compone todo; 0202 (observador) va después y nunca cambia qué se borra.
- 0207 decide si basta `conhost.exe --headless` o hace falta `devicecloud-agentw` (agente-pc.md §2.1) y lo anota en el PR. 0195 y 0207 aplican Q96 (confirmada) si Windows no deja crear la tarea sin administrador.
- 0212–0216 son de tests: hazlos en cuanto estén sus dependencias, no al final de todo. 0213 necesita un job `windows-latest` en la CI; 0212, la imagen del servidor de 0012.
- **Issues de la revisión del PR #14** (0217–0220): tienen números mayores pero se implementan en su fase. 0217 (fase A) **cambia contratos de E2 y E3** por decisión del usuario U1: actualiza en el mismo PR los escenarios de 0049, 0053, 0086 y 0139 que usaban una Sesión `Device` contra `/api/nodes/*` (llevan una nota de cambio) y dilo en la descripción. 0218 (condiciones y papelera de Linux) y 0219 (log a ficheros) van en la fase E; hasta entonces, la composición de Linux usa `Unknown`, `NotAvailable` y el log de consola. 0220 (`unlink` y el borrado de datos de los instaladores) va en la fase F, después de 0207 y 0208. El arranque con `systemd --user` de Linux está en 0208.
- **Decisiones del usuario de la revisión** (2026-11-09): U1 (API REST cerrada a las Sesiones `Device`, 0217), U2 (`restore --include-trash` en solo lectura, 0183–0185, 0204, 0205), U3 (firma minisign de los paquetes, 0207–0210) y U4 (reconciliación del índice cada 7 días y al cambiar el destino o el nombre de un origen, 0198).

**PRs**: si E1–E5 están completos, toda E6 va en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E6 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt.

### Reglas que aplican (de `CLAUDE.md`, ADR-0002 y ADR-0031)

- Servidor: monolito modular hexagonal; los adaptadores de entrada (`DeviceCloud.Api`) solo llaman a casos de uso (también el filtro de versión que anota el `426`, 0180); los módulos se comunican por `Contracts` o eventos en proceso tras el commit (Q36); Backup comprueba el `DeviceRoot` **antes** de pedir a Storage la lectura (ADR-0032).
- Agente: `Agent.Pc.Core` sin referencias a plataforma, SQLite, DPAPI ni APIs de Windows; los adaptadores de cada plataforma no se referencian entre sí; `DeviceCloud.Client` solo referencia `DeviceCloud.Contracts` y ningún paquete fuera de .NET; nada del agente referencia código de servidor (tests de arquitectura de 0186).
- Solo el **propietario del estado** (el proceso con el bloqueo de instancia) habla con el servidor y refresca la credencial; el refresh rotado se persiste **antes** de usar el token nuevo.
- Un origen sin línea base, cambiado, no montado, en red o vacío de forma sospechosa **nunca** produce borrados (agente-pc.md §4.7).
- La restauración nunca escribe fuera de la carpeta destino ni a través de enlaces, y nunca sobrescribe sin `--overwrite`.
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Origen, Pauta, Índice local, Dispositivo…). Código, identificadores y commits en inglés; documentación, textos del CLI y de la PWA en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza el documento del módulo afectado en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición, nunca con `sed`, y comprueba después que el H1 sigue intacto y que la tabla es contigua y sin duplicados.
- No cambies el stack ni añadas dependencias NuGet, npm ni herramientas que no estén en los ADRs o en las preguntas resueltas sin preguntarme antes. Aprobadas en Q94 (resuelta el 2026-11-09, [agente-pc.md §2.5](../modules/agente-pc.md#25-dependencias-aprobadas-q94)): `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData`, `System.CommandLine` (CLI, solo en `DeviceCloud.Agent.Pc`), `Microsoft.Extensions.FileSystemGlobbing` (filtros, solo en `Agent.Pc.Core` detrás de `JobFilterMatcher`) y WiX Toolset (versión fijada tras revisar su licencia); el log a ficheros sigue siendo propio y sin Serilog; el cliente tus es propio (Q95, confirmada). `dpkg-deb`, `shellcheck` y `minisign` (U3) son herramientas del runner y del usuario, no dependencias del código. El agente no verifica firmas él mismo (no hay Ed25519 en .NET sin una dependencia nueva).
- Las preguntas Q94–Q104 están **todas resueltas** (Q98 y Q103 en la revisión del PR #14; las demás el 2026-11-09 en el PR #15): impleméntalas como dicen los issues.
- No implementes nada de E7 en adelante: ni la app Android, ni el export a disco (E10), ni la lectura de iCloud, ni autoactualización, ni winget ni `.rpm`. La firma minisign de los paquetes sí (U3, 0209).

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 y npm, Docker en marcha (Testcontainers y la imagen del servidor). En Linux, `dpkg-deb`, `shellcheck` y una sesión con `systemd --user` para probar la unidad; en Windows, WiX (la herramienta local que fije 0207) y un usuario estándar para probar el MSI sin elevación.

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release
dotnet test tests/Contracts -c Release                       # incluye las suites de los puertos de plataforma del agente
dotnet test tests/Integration -c Release                     # servidor en proceso + PostgreSQL de Testcontainers; agente en Linux
dotnet publish src/Agents/DeviceCloud.Agent.Pc -c Release -r linux-x64 --self-contained
dotnet test tests/Agent.E2E -c Release                       # 0212: imagen del servidor (Dockerfile de 0012) + agente publicado

# En Windows (o en el job windows-latest de la CI):
dotnet test tests/Contracts -c Release --filter Category=Windows
dotnet test tests/Agent.Windows -c Release                   # 0213: servidor falso, MSI en silencio

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0210 y 0211 con axe
```

- Los tests que tocan `systemd --user`, la tarea programada o el MSI se marcan con su categoría y se omiten donde no se pueden ejecutar; la CI los ejecuta en su runner.
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`), más el job de Windows y el E2E del agente cuando existan.

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos». En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`) en Linux y en Windows; publicación autocontenida de `win-x64` y `linux-x64`.
- Migraciones del esquema `backup` (ajustes del Dispositivo y versión del agente) incluidas y probadas con Testcontainers; migraciones del estado local del agente probadas con SQLite real.
- `docs/modules/agente-pc.md`, `cliente-dotnet.md`, `protocolo-backup.md` §8 y las secciones de E6 de los módulos al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E5 siguen en verde; 0212 (E2E en Linux), 0213 (Windows), 0214 (fallos), 0215 (seguridad) y 0216 (auditoría) en verde; el tamaño real de la imagen con los paquetes (Q99) está en el PR.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E6

Las decisiones del usuario de E6 (2026-11-09) ya están en los issues. Todas las preguntas que se abrieron al especificar E6 están resueltas: Q98 y Q103 en la revisión del PR #14 (U3 y U2) y las demás el 2026-11-09 en el PR #15. Solo **Q94** y **Q100** cambian lo que se había aplicado; las fases y las dependencias entre issues no cambian (Q100 cambia 0148 y 0169, que ya eran prerrequisitos de la fase F):

| Pregunta | Qué hacer al implementar |
|---|---|
| ~~Q94~~ (dependencias del agente), **resuelta: cambia** | `Microsoft.Data.Sqlite` (0192), `ProtectedData` (0195), `System.CommandLine` para el CLI (0203, y las órdenes de 0205 y 0220), `Microsoft.Extensions.FileSystemGlobbing` detrás de `JobFilterMatcher`, con la comparación propia para `?` y los casos de agente-pc.md §4.3 (0196), y WiX como herramienta (0207); log a ficheros propio sin Serilog (0219); `minisign` es una herramienta; lista de paquetes por proyecto en los tests de arquitectura (0186) |
| ~~Q95~~ (cliente tus), **resuelta: confirmada** | Cliente propio en `DeviceCloud.Client`, probado con `TusServerContract` (0190) |
| ~~Q96~~ (tarea programada sin administrador), **resuelta: confirmada** | Intentar la tarea; si Windows la deniega, clave `Run` de `HKCU` y aviso en `status`; nunca se pide administrador (0195, 0207, 0213) |
| ~~Q97~~ (descarga con sesión), **resuelta: confirmada** | Catálogo, paquetes y firmas solo con Sesión `Pwa` o `Device`; la autenticidad la da la firma minisign (U3), no la sesión (0181, 0208, 0210) |
| ~~Q98~~ (firma), **resuelta** (U3) | Firma minisign de MSI, `.deb` y `tar.gz`; clave privada del usuario fuera del repositorio; clave pública en la PWA, la documentación, `install.sh` y `devicecloud-agent version`; Authenticode opcional (0207–0210) |
| ~~Q99~~ (paquetes en la imagen), **resuelta: confirmada** | Dentro de la imagen, en `/app/agent-packages` (0181, 0209) |
| ~~Q100~~ (unidades de red), **resuelta: cambia** | El servidor rechaza las rutas UNC al crear o editar un Job (`400 invalid_client_path` con `reason: "network_path_not_supported"`) y la PWA lo explica: lo implementa **E5** en 0148 y 0169, que son prerrequisito de la fase F; si ya están implementados sin esta regla, para y dímelo. El agente sigue omitiendo letras y montajes de red (y, por defensa, una ruta UNC ya guardada) con `client_source_unsupported` (0194, 0197, 0213) |
| ~~Q101~~ (`unlink`), **resuelta: confirmada** | `POST /api/devices/me/unlink`: `relink_required` por defecto, `--revoke` revoca, `--local-only` solo borra lo local (0182, 0220) |
| ~~Q102~~ (fecha de lo restaurado), **resuelta: confirmada** | Conserva la `SourceMTime` de la Versión y queda `Confirmed` en el índice si su hash es el de la Versión restaurada (N12) (0204) |
| ~~Q103~~ (papelera), **resuelta** (U2) | `restore --include-trash` lista y descarga en solo lectura la papelera de sus `DeviceRoot` (0183–0185, 0204, 0205) |
| ~~Q104~~ (selector de carpetas), **resuelta: confirmada** | Sin selector; `status` dice si cada origen existe |

Si al implementar ves un problema, pregúntame antes de desviarte.
