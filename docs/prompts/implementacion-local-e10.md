# Prompt de arranque — Implementación local de E10 Export a disco externo

Prompt para la sesión de **implementación** de la épica E10 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E10 ([epica-10.md](epica-10.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E10 Export a disco externo** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/10-export-disco/` (0349–0398) siguiendo `docs/modules/replication.md` y las secciones «Ampliaciones de E10» de `storage.md` (§16), `identity.md` (§17), `authorization.md` (§17), `ingest.md` (§14), `backup.md` (§19), `notifications.md` (§17), `approvals.md` (§15), `mcp.md` (§14), `settings.md` (§15), `pwa.md` (§18), `agente-pc.md` (§20), `cliente-dotnet.md` (§8) y `protocolo-backup.md` (§10): el módulo Replication con su puerto de Destinos, la biblioteca del formato de disco v1, la detección de discos en el servidor, el export incremental con papelera del disco, el volcado sin secretos, la verificación, la reconstrucción del servidor, el export en el PC con el agente, las tools MCP y `configure_replication`, los avisos, el panel de salud, las pantallas de la PWA y las pruebas de seguridad, de Windows y de extremo a extremo. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde (0397 es manual).

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. `IStorageRestoreReads` de 0183, la evaluación en lote de 0094, la reautenticación de 0303, la persistencia de Notifications de 0313 y de Approvals de 0270, el Dockerfile de 0012, la política `DeviceSession` y la tabla de rutas de 0217, `DeviceCloud.Client` de 0187–0190, los adaptadores de plataforma de 0193–0195, el CLI de 0203, el adaptador MCP de 0264 y el hueco de `configure_replication` de 0291, el panel de salud de 0150 y 0168). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Q127 y Q128 están resueltas** (revisión del PR #22): las contraseñas no viajan en el volcado (U1: 0359, 0372, 0373) y MCP sigue las reglas de E8, con Destinos del servidor de alcance parcial para las credenciales de un superadmin y nunca el servidor completo (U2: 0384, 0385). Comprueba en `docs/research/04-handoff-especificador.md` si hay preguntas nuevas.
3. **Spike S4**: comprueba si 0007 y 0008 tienen resultado. 0360 necesita el mecanismo de 0007 para sus tests; la identidad del disco dentro del contenedor y el procedimiento real salen de 0008. Mientras 0008 no dé el UUID (por ejemplo, montando `/dev/disk/by-uuid` en solo lectura), implementa la **identidad de reserva** (tipo y tamaño) como riesgo residual documentado y deja **desactivado el disparo «al conectar»** de los Destinos del servidor sin `fsUuid` (decisión del usuario U3; 0360, 0361, 0366, 0389).
4. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E10: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/replication.md` §1–§17 (la réplica a S3 de E11 está en `replication-s3.md` y no hace falta leerla); de los demás módulos, estas secciones (las ampliaciones de E10 y las que citan sus issues): `identity.md` §17; `storage.md` §16; `authorization.md` §17; `backup.md` §14.2, §19; `ingest.md` §14; `protocolo-backup.md` §10; `settings.md` §15; `pwa.md` §18; `agente-pc.md` §20; `cliente-dotnet.md` §3, §8; `mcp.md` §8, §14; `approvals.md` §15; `notifications.md` §17; ADR-0002, ADR-0004, ADR-0005, ADR-0014, ADR-0015, ADR-0017, **ADR-0019**, ADR-0024, ADR-0025, ADR-0031, ADR-0032, ADR-0035, ADR-0036, ADR-0037, ADR-0038, **ADR-0040**, **ADR-0041** y **ADR-0042**; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de otras épicas de los que dependen. Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
5. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e10.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E10 (cada fase añade a lo de las anteriores):

| Fase de E10 | Issues de E10 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, puerto y formato del disco** | 0349–0355 | Spike 0001 (proyecto `tests/Contracts`). E0: 0099 (paquetes por proyecto, para `Microsoft.Data.Sqlite` en la biblioteca) |
| **B. Ampliaciones de Storage, Authorization e Identity y catálogo de secretos** | 0356–0359 | Lo anterior + E0: 0011. E1: 0016–0031 y 0033. E2: 0041–0046 y 0048–0066. E3: 0074–0079, 0083–0086, 0089, 0092 y 0094. E4: 0106 y 0107 (tablas del catálogo de 0359; auditoría de coherencia, 2026-11-24, I1). E5: 0136 y 0139. E6: 0183. E8: 0269, 0270 y 0303. E9: 0312 y 0313 |
| **C. Export en el servidor** | 0360–0369 | Lo anterior + **spike 0007** (nube). E0: 0012. E4: 0104–0107. E5: 0136–0138 |
| **D. Reconstrucción** | 0370–0373 y **0398** | Lo anterior + E1: **0040** (0372 depende de él, el modo de línea de órdenes del Host; auditoría de coherencia, 2026-11-24) |
| **E. Export en el PC** | 0374–0383 | Lo anterior + spike 0005. E0: 0014. E1: 0034, 0035, 0037 y 0135. E2: 0068. E4: 0100–0103 y 0108–0127. E5: 0145 y 0150. E6: 0179–0201, 0203 y **0217** (0374 amplía su tabla de rutas) |
| **F. MCP, aprobaciones, avisos y salud** | 0384–0388 | Lo anterior + **spikes 0003 y 0004 (S2, a través de E8)**. E1: 0032. E3: 0080, 0088 y 0089. E8: 0259, 0261, 0262, 0264–0268, 0271–0275, 0280, 0287–0291, 0300, 0304 y 0305. E9: 0316–0320, 0322–0324 y 0346 (0346 depende de 0324, que depende de 0322 y 0323; E4: 0124 y 0127 y E5: 0150 ya están por la fase E) |
| **G. PWA** | 0389–0391 | Lo anterior + E5: 0152, 0153 y 0168. E8: 0292 y 0306. E9: 0314, 0325, 0329, 0335, 0336 y 0338 |
| **H. Verificación** | 0392–0397 | Lo anterior + **spike 0008** (local, solo para 0397). E3: 0090. E6: 0202, 0204–0207, 0212 y 0213 |

Ninguna dependencia declarada apunta a una fase posterior, todas tienen número menor y no hay ciclos (comprobado con el mismo script). **Excepción de orden**: 0398 (sale de dividir 0372 en la revisión del PR #22, sin renumerar) se implementa **antes** que 0373, que lo necesita aunque no pueda declararlo por tener número menor. **Segunda excepción de orden**: 0396 (cobertura de auditoría de E10, número menor) depende de **0398** (audita cada paso de reinicio), así que se implementa después de él, en la fase H como las demás pruebas. Lo de arriba es el **mínimo**; si E1–E9 están completas, no hace falta comprobar issue a issue.

### Qué depende de spikes

- **S4**: 0360 depende de **0007** (se ejecuta en la nube) y, a través de ella, todo lo de las fases C–H. Solo **0397** espera a **0008** (USB real en el portátil, lo ejecuto yo). La identidad del disco en el contenedor de 0360 se revisa con el resultado de 0008.
- **S2** (0003, 0004): solo la fase F en adelante, a través de E8 (0264 y las operaciones aprobables). Si E8 no está, se puede hacer todo lo demás dejando 0384, 0385, 0387 y las fases G y H que dependen de ellos para el final.
- **S3** (0005): solo a través de E4 (versión de `tusdotnet`); no cambia nada de E10.
- **S1** (0001): el proyecto `tests/Contracts` para la suite de 0351.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0351 antes que cualquier adaptador: todos heredan `ReplicationTargetContract`.
- 0352 → 0353 → 0354 antes de que nadie escriba en un disco (servidor o agente).
- 0359 antes que 0363: ningún volcado sin el catálogo de exclusiones y su test.
- 0365 antes que 0370: no hay reconstrucción sin un volcado confirmado coherente.
- 0372 → 0398 → 0373: los pasos de reinicio completos antes de la prueba de extremo a extremo.
- 0367 antes que 0377: el contenido del PC usa el mismo limitador de la instancia.
- 0357 antes que 0375 y 0376: ninguna lectura del PC sin la evaluación como el usuario sin bases.

**PRs**: si E1–E9 están completas, las fases A–H van en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E10 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt, y además los pasos 2 (Q127 y Q128) y 3 (spike S4) de «Antes de escribir código» y la subsección «Qué depende de spikes» de «Prerrequisitos y orden por fases».

### Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0019, ADR-0025, ADR-0040, ADR-0041 y ADR-0042)

- Monolito modular hexagonal: el motor del export vive en `Replication.Application` y solo usa puertos y fachadas `Contracts`; `IStorageExportReads`, `IStorageDisasterRecovery`, `AuthorizeAsUserAsync` e `IAuthorizationExportReads` solo los referencia Replication (tests de arquitectura).
- La biblioteca `DeviceCloud.Export.LocalDisk` no referencia código de servidor ni del agente; `Agent.Pc.Core` no la referencia (la usa `Agent.Pc.Export`).
- Nunca se escribe fuera de `DeviceCloud-Export/`, nunca se siguen enlaces, nunca se escribe en un directorio de `MountRoot` que no sea un punto de montaje, nunca se reutiliza un manifiesto de otro `targetId`.
- Tras restaurar, todos los Destinos quedan `Disabled(server_restored)`; la restauración es reanudable.
- En el disco no queda ningún secreto: catálogo de exclusiones con su test, sin ACL en los Destinos del PC, marcador y kit sin secretos.
- El export del PC lee solo el inventario de su Ejecución, filtrado por `read`/`history` como el usuario sin bases y reautorizado en cada descarga. La API REST sigue cerrada a la Sesión `Device`.
- Las bases del superadmin solo en Sesión `Pwa`; los admins no tienen permiso especial de export; el volcado pide la contraseña (`export_dump`).
- Vocabulario del glosario (Destino de export, Marcador, Perfil de export, Ejecución de export, Inventario, Manifiesto del export, Papelera del disco, Volcado, Espacio, Nodo, Versión, Blob…). Código, identificadores y commits en inglés; documentación y textos en español.
- Toda decisión que tomes y no esté en la documentación va al PR en «Decisiones tomadas por el agente».

### Límites

- **No edites ningún ADR.** Si discrepas, añade una fila a la tabla de preguntas abiertas del handoff (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que la tabla es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI sin preguntarme. E10 solo usa `Microsoft.Data.Sqlite` (ya aprobada en Q94) en la biblioteca del formato y el **cliente de PostgreSQL** (`pg_dump`, `pg_restore`) de la misma versión mayor que la imagen `postgres` en la imagen del servidor.
- No implementes nada de E11 (S3, cifrado, UI genérica de Destinos).

### Cómo ejecutar build y tests en local

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release            # reglas de Replication, biblioteca y agente (0350, 0352, 0379)
dotnet test tests/Contracts -c Release                     # ReplicationTargetContract e IExportFileSystem (0351, 0355, 0380)
dotnet test tests/Integration -c Release                   # inventario, volcado, catálogo de secretos, protocolo, seguridad (0359, 0362, 0363, 0376, 0392)
dotnet test tests/Agent.E2E -c Release                     # export en el PC (0394)
dotnet test tests/E2E.Recovery -c Release                  # reconstrucción del servidor (0373)

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0395
```

Los tests que montan sistemas de ficheros (`tmpfs`, imágenes de bucle) necesitan privilegios: si el entorno no los da, se omiten con `Skip` explícito, nunca en verde silencioso.

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado. En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos.
- `docs/modules/replication.md` y las secciones de E10 al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E9 siguen en verde; 0373 (reconstrucción), 0392 (seguridad), 0393 (Windows), 0394 y 0395 (E2E) en verde; 0397 queda para que la ejecute yo con el disco USB.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E10

| Pregunta | Qué hacer al implementar (si sigue abierta) |
|---|---|
| Q127 (hashes de contraseña en el volcado) | **Resuelta** (U1): excluir `UserCredential` entera (0359); tras restaurar, `identity recover` e Invitaciones `PasswordReset` (0372, 0373) |
| Q128 (MCP y Destinos del servidor) | **Resuelta** (U2): reglas de E8; Destinos del servidor de alcance parcial para credenciales de un superadmin, nunca el servidor completo; `configure_replication` también para el servidor (0384, 0385) |
| S4 sin UUID (U3) | Identidad de reserva como riesgo residual y sin «al conectar» en los Destinos del servidor sin `fsUuid` (0360, 0366) |
| Q28, Q29, Q45 (resueltas antes de E10) | Aplicadas en ADR-0042 (volcado sin claves), ADR-0040 (puerto) y sin `IBlobHoldProvider` (storage.md §16.1) |

Si al implementar ves un problema, pregúntame antes de desviarte.
