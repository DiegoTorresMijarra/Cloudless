# Prompt de arranque — Implementación local de E8 MCP

Prompt para la sesión de **implementación** de la épica E8 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E8 ([epica-08.md](epica-08.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E8 MCP** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/08-mcp/` (0259–0311; 0300–0302 salen de la revisión independiente del PR #18 y 0303–0311, de las resoluciones de Q108–Q118 del PR #19 y de su revisión independiente) siguiendo `docs/modules/mcp.md`, `docs/modules/approvals.md` y las secciones «Ampliaciones de E8» de `identity.md` (§15), `authorization.md` (§16), `storage.md` (§14), `backup.md` (§17), `settings.md` (§13) y `pwa.md` (§16): la concesión de cliente con su alcance, el consentimiento con selección de carpetas y acciones, el scope `dc.mcp` con indicadores de recurso y audiencia, el filtro de alcance de las Sesiones `OAuthClient`, el adaptador MCP sin estado con su catálogo anotado, su autenticación, sus límites, su auditoría y sus respuestas comunes, el módulo Approvals, las tools de consulta, de operación, destructivas (MRTR o aprobación) y solo por aprobación, la bandeja de aprobaciones, el consentimiento y las conexiones de IA en la PWA, y las pruebas de contrato MCP, de seguridad y E2E. Además, por las resoluciones del 2026-11-11: los clientes OAuth confidenciales (Q118), el rechazo del superadmin como freno de emergencia (Q113), la reautenticación para aprobar operaciones sensibles (Q117, ADR-0037), las aprobaciones como tareas MCP (Q114), `read_text` por tramos (Q116) y el EXIF con `MetadataExtractor` (Q108). Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde (0299 es manual y la ejecuta el usuario).

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. OpenIddict y el `CurrentPrincipal` de 0022, los Tokens de 0030, los clientes OAuth de 0032, `ITokenScopeValidator` de 0088, la auditoría ampliada de 0089 y su consulta de 0090, la suite de `IAuthorizationService` de 0092, la regla del `404` de 0139, la búsqueda de 0140, los tickets y el detector de tipos de 0141, los conflictos y D5 de 0145, los ajustes de negocio de 0136–0138, los Jobs de 0109–0110 y 0127, y la PWA base de 0152–0155). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Comprueba S2**: los spikes 0003 y 0004 tienen que estar hechos y su resultado en `docs/research/06-spike-s2-mcp.md` (versión del SDK, registro de clientes sin DCR, soporte real de MRTR, `resource` en los clientes reales, Tasks). Si no lo están, **para**: casi toda E8 depende de ellos (todo salvo 0269, 0270, 0303 y 0311). Si su conclusión contradice lo especificado (por ejemplo, otro mecanismo de registro de clientes, o que el SDK no sirve los metadatos por petición), **para** y abre una pregunta en el handoff; no cambies ADR-0009, ADR-0035 ni ADR-0036 por tu cuenta.
3. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E8: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/mcp.md` y `docs/modules/approvals.md` enteros; de los demás módulos, estas secciones (las ampliaciones de E8 y las que citan sus issues): `identity.md` §6.1, §6.5, §6.6, §6.7, §6.8, §15; `storage.md` §6.9, §12.2, §12.3, §12.4, §12.5, §12.6, §14; `authorization.md` §5, §16; `backup.md` §5.1, §17; `settings.md` §2, §13; `pwa.md` §16; ADR-0002, ADR-0007, ADR-0008, ADR-0009, ADR-0017, ADR-0018, ADR-0023, ADR-0024, ADR-0025, ADR-0029, **ADR-0035**, **ADR-0036** y **ADR-0037**; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E0–E5 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md` (Q108–Q118, ya resueltas, y las que se abran después); y `docs/research/06-spike-s2-mcp.md`. Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
4. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e8.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose). La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E8 (cada fase añade a lo de las anteriores):

| Fase de E8 | Issues de E8 | Necesita implementado antes |
|---|---|---|
| **A. Concesión y OAuth para MCP** (concesión de cliente, consentimiento con alcance, `dc.mcp` con `resource` y audiencia, filtro en Authorization, API de conexiones, clientes confidenciales) | 0259–0263 y **0308** | **Spikes 0003 y 0004 (S2)** y 0001 (proyecto `tests/Contracts`). E0: 0011 (logs estructurados y su filtro de secretos, para los secretos `dc_cs_` de 0308 y `dc_rp_` de 0303). E1: 0016–0026 y 0028–0033. E2: 0041–0045 y 0048–0054. E3: 0074–0079, 0083–0086, 0088 y 0092 |
| **B. Adaptador MCP base** (SDK sin estado, catálogo anotado, `Mcp:Enabled`, autenticación y metadatos de recurso protegido, límites, auditoría y respuestas comunes) | 0264–0268 | Lo anterior + E2: 0046 y 0055–0066. E3: 0089 y 0094. E4: 0104–0107. E5: 0136–0139 |
| **C. Approvals** (dominio, persistencia, solicitar, aprobar, revalidar y ejecutar con el principal del dueño, consultar, caducar, rechazo del superadmin) | 0269–0272, **0300**, 0273–0274 y **0305** | Lo anterior (0269 y 0270 no dependen de nada y se pueden adelantar) |
| **D. Tools de consulta** (navegación, búsqueda, `read_text` por tramos, `get_metadata`, EXIF, backup) | 0275–0280 | Lo anterior + spike 0005 (versión de `tusdotnet`, por E4). E0: 0099 (reglas de paquetes, para la regla por proyecto de `MetadataExtractor` de 0279). E4: 0100, 0101, 0103, 0108–0119 y 0127. E5: 0140 y 0141 |
| **E. Operación directa** (`create_folder`, `restore_from_trash`, `run_backup_job`) | 0281–0282 | Lo anterior |
| **F. Confirmación y escritura** (tokens de confirmación MRTR, destructivas en dos capas, `write_file` y `restore_version` con expulsión de Versiones, `get_approval` y `cancel_approval`, `move_node` con destino más compartido) | 0283–0286 y **0302** | Lo anterior + E5: 0145 |
| **G. Solo con aprobación, reautenticación y tareas** (`set_acl`, `issue_token`, `manage_user`, Jobs y cancelación de Ejecuciones, hueco de `configure_replication`, pruebas de reautenticación y su exigencia al aprobar, aprobaciones como tareas MCP) | 0287–0291, **0303**, **0311**, **0304** y **0307** | Lo anterior + E1: 0027. E3: 0080 |
| **H. PWA** (bandeja de aprobaciones, consentimiento con alcance, conexiones de IA, aprobación fuera de banda en los Tokens de IA, contraseña al aprobar y rechazos del superadmin, clientes confidenciales y rotación de su secreto) | 0292–0294, **0301**, **0306**, **0309** y **0310** | Lo anterior + E0: 0012 y 0014. E1: 0035, 0037 y 0038. E2: 0068. E3: 0087. E5: 0143 y 0152–0155 (0143 exige antes 0178, que E5 implementa en su fase B aunque no figure en `depende_de`) |
| **I. Verificación** (contrato MCP, seguridad, E2E, cobertura de auditoría) | 0295–0298 | Lo anterior + E3: 0090 |
| **J. Clientes reales** — **local, usuario** | 0299 | Lo anterior. La ejecuto yo con dos clientes MCP reales |

Ningún issue depende de otro de una fase posterior, todas las dependencias declaradas tienen número menor y no hay ciclos (comprobado con el mismo script, también tras la revisión del PR #18 y tras las resoluciones de Q108–Q118 del PR #19, que solo añaden a los prerrequisitos E0 0099, en la fase D, y E0 0011, en la fase A, por la revisión del PR #19, N6). **Excepciones de orden**: 0300 sale de dividir 0272 en la revisión y tiene número mayor; se implementa justo después de 0272 y antes que 0273, y lo necesitan 0284–0299 aunque no lo declaren (solo se admiten dependencias a números menores). Del mismo modo, 0303–0311 se implementan en sus fases (A, C, G y H) aunque tengan número mayor que 0295–0299, y **0299 se ejecuta después de todos ellos**. 0310 y 0311 salen de dividir 0308 y 0303 y van después de ellos, sin otra excepción. La hoja de ruta pone E1–E7 antes de E8: lo de arriba es el **mínimo**; si E1–E5 están completas, no hace falta comprobar issue a issue. **No hacen falta** para E8: los spikes 0002 y 0006–0010, E0 0013 y 0015, E1 0034, 0036, 0039, 0040, 0073 y 0135, E2 0047, 0067, 0069 y 0071, E3 0081, 0082, 0091, 0093 y 0095–0098, E4 0102, 0120–0126 y 0128–0134, E5 0142, 0144, 0146–0151 y 0156–0178 (salvo 0178 como prerrequisito de 0143), y E6 y E7 enteras.

### Qué depende de S2

- **S2**: todo E8 salvo 0269, 0270, **0303 y 0311** (su cierre no incluye a los spikes; comprobado con el script, auditoría de coherencia del 2026-11-24) depende de los spikes 0003 o 0004, directa o transitivamente (0264, 0283, 0299 y **0307** de forma directa; 0259, 0261 y 0308 a través de 0032, que seguía condicionado a S2). Implementa con la versión del SDK y el mecanismo de registro que fije `docs/research/06-spike-s2-mcp.md`. Si un cliente real no soporta MRTR, no cambia nada: las destructivas van por aprobación (mcp.md §5.3).
- **Tasks** (0307): según la especificación 2026-07-28 (SEP-2663) decide el servidor, petición a petición: solo hay tarea si la petición declara la extensión en `_meta["io.modelcontextprotocol/clientCapabilities"].extensions` y la tool acaba en solicitud; mecanismo `CallToolWithAlternateHandler` con *handlers* propios de `tasks/*` (no `WithTasks`). La API exacta en la versión fijada y qué clientes declaran la extensión salen de S2; si S2 contradice mcp.md §5.7, **para** y pregunta.
- **Q108** está resuelta: `MetadataExtractor` aprobada solo en `Storage.Infrastructure`; 0279 se hace en la fase D como cualquier otro issue.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- **A antes que B**: la autenticación de `/mcp` (0265) necesita la audiencia (0261) y el filtro de alcance (0262).
- 0264 fija el catálogo completo (29 tools) con sus anotaciones y una instantánea; cada issue de tools sustituye su esqueleto. Si al implementar una tool cambias su esquema, actualiza la instantánea en el mismo PR y dilo.
- 0268 antes que cualquier tool: el traductor de la regla del `404`, `DisplayText.Sanitize` y el envoltorio de datos no confiables los usan todas.
- 0272 (aprobar) y 0300 (revalidar y ejecutar) antes que las operaciones aprobables (0284, 0285, 0287–0290, 0302). Las operaciones se registran en cada módulo; Approvals no referencia ningún módulo para ejecutarlas. 0287–0290 no usan MRTR y no dependen de 0283–0284 (aunque, como todo E8, sí de S2 a través del registro de clientes de 0032), así que se pueden hacer antes que la fase F si hace falta.
- 0283 antes que 0284, 0285 y 0302: ninguna tool destructiva ejecuta sin confirmación ni aprobación. Las pruebas de MRTR usan Tokens con `requireOutOfBandApproval = false`, porque por defecto los Tokens de IA van siempre por aprobación (U3).
- 0291 al final de las operaciones de G (antes que 0303, 0311, 0304 y 0307): falla si una tool sensible tiene camino de ejecución directa. 0303 antes que 0311 y 0304; 0304 amplía el test de catálogo con la lista cerrada de `RequiresReauthentication` (incluidos `backup.create_job` y `backup.update_job`, D1).
- 0305 al final de C (rechazo del superadmin); 0306 tras 0292, 0309 tras 0308 y 0038, y 0310 tras 0309.
- Limpieza de secretos en los logs (N6, decisión del agente): 0303 y 0308 declaran **0011** como prerrequisito (logs estructurados y su filtro de secretos, sin dependencias); no dependen de 0039, porque cada uno trae su propio test de que la prueba `dc_rp_` y el secreto `dc_cs_` no llegan a los logs.

**PRs**: si E1–E5 y S2 están completos, las fases A–I van en una rama y un PR; 0299, en otro cuando lo haya ejecutado yo. Si no, un PR por fase, cada uno solo con issues de E8 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt, y además el paso 2 de «Antes de escribir código» (S2) y la subsección «Qué depende de S2» de «Prerrequisitos y orden por fases».

### Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0009, ADR-0024, ADR-0025, ADR-0035, ADR-0036 y ADR-0037)

- Monolito modular hexagonal: el adaptador MCP solo llama a casos de uso; ninguna tool usa `DbContext`, repositorios ni `IBlobStore`; ningún módulo referencia el SDK de MCP.
- `/mcp` solo acepta Tokens `dc_ai_` y access tokens de Sesiones `OAuthClient` con la audiencia del recurso MCP; nunca tokens de la PWA ni de Dispositivos, ni reenvía tokens a otros servicios.
- Las credenciales de IA nunca usan las bases `Superadmin` ni `AdminAssignment`; las acciones sensibles nunca se ejecutan directamente: solo por aprobación del dueño en su Sesión `Pwa`.
- Toda llamada MCP se audita; el contenido de `write_file`, los secretos emitidos (también los de los clientes confidenciales), los enlaces de Invitación, las contraseñas y las pruebas de reautenticación nunca van a la auditoría, a los logs ni a la IA.
- Aprobar una operación sensible exige una prueba de reautenticación que solo emite Identity; Approvals nunca recibe la contraseña (ADR-0037).
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Concesión de cliente, Solicitud de aprobación, Token de confirmación…). Código, identificadores y commits en inglés; documentación y textos de la PWA y de las tools en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza el documento del módulo afectado en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición, nunca con `sed`, y comprueba después que el H1 sigue intacto y que la tabla es contigua y sin duplicados.
- No cambies el stack ni añadas dependencias NuGet, npm, herramientas ni acciones de CI que no estén en los ADRs o en las preguntas resueltas sin preguntarme antes. Las de E8: `ModelContextProtocol.AspNetCore` (ADR-0009, versión de S2), el paquete de la extensión Tasks del mismo SDK si S2 lo confirma (0307), y `MetadataExtractor` (Q108, con su dependencia `XmpCore`) solo en `Storage.Infrastructure`.
- Q108–Q118 están resueltas (PR #19); impleméntalas como dicen los issues (tabla de abajo).
- No implementes nada de E9 en adelante: ni Web Push ni webhooks de las aprobaciones, ni la tool `configure_replication` (E10/E11).

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 y npm, y Docker en marcha (Testcontainers y la imagen del servidor). Para 0299, dos clientes MCP reales instalados.

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release            # reglas del adaptador MCP y de Approvals (0264, 0270, 0291)
dotnet test tests/Integration -c Release                   # autenticación, límites, auditoría, Approvals, seguridad (0296)
dotnet test tests/Contracts -c Release                     # contrato MCP con el cliente del SDK (0295)

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # bandeja, consentimiento y conexiones (0297)
```

- Antes de cada push: build, unitarios, arquitectura y los tests filtrados a lo que toques. Las suites completas las pasa la CI (`.github/workflows/ci.yml`, con `workflow_dispatch` al cerrar cada fase y antes de fusionar; skill `pm`, §2).

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos». En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos.
- `docs/modules/mcp.md`, `approvals.md` y las secciones de E8 de los módulos al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E5 siguen en verde; 0295 (contrato MCP), 0296 (seguridad) y 0297 (E2E) en verde; 0299 ejecutado por mí con sus resultados en `docs/research/06-spike-s2-mcp.md`.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E8

Las decisiones del usuario de E8 (2026-11-11) ya están en los issues. Estas preguntas se abrieron al especificar E8 y el usuario las resolvió el 2026-11-11 (PR #19):

| Pregunta | Qué hacer al implementar |
|---|---|
| Q108 (biblioteca de EXIF) | **Resuelta**: `MetadataExtractor` solo en `Storage.Infrastructure` (0279), con la regla por proyecto en los tests de arquitectura; el adaptador nulo de 0278 queda para los tests |
| Q109 (Ejecuciones y borrados masivos) | **Resuelta** (confirmada): cancelar Ejecuciones solo por aprobación (0290); los borrados masivos no se exponen (0280) |
| Q110 (`move_node` entre Espacios) | **Resuelta** (confirmada): solo dentro del mismo Espacio (`cross_space_move_not_allowed`, 0281, 0302) |
| Q111 (`manage_user`) | **Resuelta** (confirmada): `create` (rol `user`), `deactivate`, `reactivate`, `unlock` y `update_profile` (0289) |
| Q112 (API keys en `/mcp`) | **Resuelta** (U1): solo Tokens `dc_ai_` en `/mcp` (0265) y la API REST rechaza los `dc_ai_` (0261) |
| Q113 (superadmin y solicitudes ajenas) | **Resuelta**: las ve y puede **rechazarlas** como freno de emergencia, nunca aprobarlas; auditado y con aviso al dueño (0305, 0306) |
| Q114 (Tasks) | **Resuelta**: si la petición declara Tasks en su `_meta`, las aprobaciones se devuelven como tareas cuyo estado es la solicitud (0307, a revisar con S2); si no, `approval_required` y `get_approval` (0286) |
| Q115 (concesión también con `dc.api`) | **Resuelta** (U6): toda Sesión `OAuthClient` de terceros con concesión; las de E1 sin concesión se revocan en la migración (0259, 0260) |
| Q116 (`read_text` de más de 1 MiB) | **Resuelta**: por tramos con `offset` y `length`, cortes en límite de carácter, presupuesto por hora (0277) |
| Q117 (reautenticación al aprobar) | **Resuelta** (ADR-0037, mecanismo confirmado por el usuario, D2): prueba de reautenticación con la contraseña para aprobar `set_acl`, `issue_token`, `manage_user` y crear o editar Jobs (D1) (0303, 0304, 0306, 0311) |
| Q118 (clientes confidenciales para el conector de claude.ai) | **Resuelta**: clientes confidenciales con secreto mostrado una vez, guardado como hash, PKCE, solo `authorization_code` con consentimiento (0308, 0309) y rotación sin solape decidida por el usuario, D3 (0310); el conector se comprueba con S2 y en 0299 |

Decisiones del usuario de la revisión independiente del PR #18 (2026-11-11), ya en los issues: **U1** Token de IA solo en `/mcp` (0261, 0265); **U2** confirmación si `write_file` o `restore_version` expulsan Versiones (0285); **U3** «exigir aprobación fuera de banda», por defecto en los Tokens de IA (0259, 0260, 0263, 0284, 0293, 0294, 0301); **U4** `write_file` prohibido en un `DeviceRoot` (0285); **U5** `move_node` hacia un destino más compartido con confirmación (0302); **U6** concesión con alcance también con `dc.api` (0259, 0260).

Si al implementar ves un problema, pregúntame antes de desviarte.
