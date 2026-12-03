# Prompt de arranque — Implementación local de E9 Notificaciones

Prompt para la sesión de **implementación** de la épica E9 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E9 ([epica-09.md](epica-09.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E9 Notificaciones** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/09-notificaciones/` (0312–0348) siguiendo `docs/modules/notifications.md` y las secciones «Ampliaciones de E9» de `identity.md` (§16), `storage.md` (§15), `ingest.md` (§13), `backup.md` (§18), `approvals.md` (§14), `settings.md` (§14), `pwa.md` (§17) y `app-android.md` (§19): el catálogo de tipos de aviso, el registro de avisos desde los eventos de los módulos, el centro de avisos, los canales y las preferencias, la cola de entregas con reintentos y desactivación, la política de destinos salientes contra el SSRF con la lista permitida, los webhooks ntfy y JSON firmado con HMAC, Web Push con VAPID, el canal Android con su *feed*, las pantallas de la PWA y del APK, y las pruebas de contrato, de seguridad y E2E. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. el mecanismo de eventos de 0048, `IAuditLog` de 0020 y su agregación de 0089, Settings de 0136–0138, `IsSessionActiveAsync` de 0141, el panel de salud de 0150, los eventos de Backup de 0119–0125, Approvals de 0271–0274 y 0305, la política `DeviceSession` de 0108, y el tick, el puente y las notificaciones del plugin de 0241, 0246 y 0250). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Preguntas abiertas Q119–Q126**: compruébalas por id en `docs/research/05-preguntas-resueltas.md` (resueltas) o en `docs/research/04-handoff-especificador.md` (abiertas). Si alguna sigue abierta, implementa la propuesta aplicada (es la conservadora) y dilo en el PR; si el usuario la resolvió de otra forma, sigue su resolución. Las de más efecto son **Q119** (Web Push con `Lib.Net.Http.WebPush`, resuelta, en 0333) y **Q121** (solo `https`, en 0314). Q120 y Q126 ya las resolvió el usuario (U3 y U2, 2026-11-14).
3. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E9: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/notifications.md` entero; de los demás módulos, estas secciones (las ampliaciones de E9): `identity.md` §16; `storage.md` §15; `backup.md` §18; `ingest.md` §13; `settings.md` §14; `pwa.md` §17; `app-android.md` §19; `approvals.md` §14; ADR-0002, ADR-0017, ADR-0018, ADR-0020, ADR-0022, ADR-0025, ADR-0027, ADR-0029, ADR-0033, **ADR-0038** y **ADR-0039**; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de otras épicas de los que dependen. Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
4. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e9.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E9 (cada fase añade a lo de las anteriores):

| Fase de E9 | Issues de E9 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, persistencia y política de destinos** | 0312–0315 | Spike 0001 (proyecto `tests/Contracts`). E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0045 y 0048–0050. E4: 0104–0107. E5: 0136–0138 |
| **B. Registro de avisos, centro de avisos y reconciliación** (eventos de Approvals, Backup, Identity, Storage e Ingest; avisos del sistema; API del centro de avisos; reconciliación periódica; tope y resumen) | 0316–0324, **0335**, **0346** y **0347** | Lo anterior + **spikes 0003 y 0004 (S2, a través de E8)** y 0005. E0: 0012 y 0014. E1: 0027, 0032, 0034, 0035, 0037, 0040 y 0135. E2: 0046, 0051–0066 y 0068. E3: 0074–0079, 0083–0086, 0092 y 0094. E4: 0100–0103, 0108–0125 y 0127. E5: 0139 y 0150. E6: 0182. E8: 0259, 0269–0274 y 0305 |
| **C. Canales y envío** (API de canales y preferencias, despachador, suite de contrato, conexiones protegidas, webhooks, VAPID, Web Push) | 0325–0333 | Lo anterior + E0: 0099 (regla de paquetes por proyecto para `Lib.Net.Http.WebPush`, Q119) y 0011 (redacción de `url.full` que prueba 0328; auditoría de coherencia, 2026-11-24, I2). E5: 0141 |
| **D. PWA** (centro de avisos, Web Push, preferencias y canales, pantallas del superadmin) | 0336–0339 | Lo anterior + E5: 0152, 0153 y 0167 |
| **E. Android** (canal y *feed*, consulta del plugin, «Avisos en este móvil») | **0334**, 0340 y 0341 | Lo anterior + E3: 0087. E4: 0126. E5: 0143 (que exige antes 0178, como en E5), 0145–0148, 0154, 0155 y 0169–0171. E6: 0179–0181, 0183–0185 y **0217** (0334 amplía su tabla de rutas). E7: 0221–0242, 0244, 0246, 0249 y 0250 |
| **F. Verificación** (seguridad de los destinos y del contenido, E2E, auditoría, emulador) | 0342–0345 y **0348** | Lo anterior + E3: 0089 y 0090. E7: 0245, 0247, 0248, **0251, 0252** y 0254 (0254 los declara desde la auditoría de coherencia del 2026-11-24). E0: 0013. E6: 0186–0201, 0203 y 0207–0209 (por 0252, que reutiliza la release de los paquetes del agente) |

Ningún issue depende de otro de una fase posterior, todas las dependencias declaradas tienen número menor y no hay ciclos (comprobado con el mismo script). 0335 (fase B) y 0334 (fase E) tienen número menor que otros issues de su fase anterior o posterior, y 0346–0348 (revisión independiente del PR #20) mayor, pero sus dependencias encajan: **excepción de orden documentada**: 0322 (disco casi lleno) depende de **0323** (fallos de mantenimiento), que tiene número mayor porque su escenario de fallo publica `StorageMaintenanceFailed`; se implementa **0323 antes que 0322**. Lo de arriba es el **mínimo**; si E1–E8 están completas, no hace falta comprobar issue a issue. Los prerrequisitos de E8 (0259, 0269–0274 y 0305) y los spikes 0003 y 0004 entran en la fase B **solo por 0317** (avisos de aprobaciones); de 0317 dependen también 0346 (reconciliación) y 0348 (seguridad del contenido), y ningún otro issue de E9 (comprobado con el script).

### Qué depende de spikes

- **S2** (0003, 0004): solo 0317, a través de E8 (0274 y 0305), y con él 0346 y 0348. Si E8 no está implementada, se puede hacer el resto de E9 dejando esos tres para el final.
- **S3** (0006): no. La fase E usa el tick y las notificaciones de E7 con sus cifras provisionales; el ajuste 0258 no afecta.
- **S1** (0001): solo el proyecto `tests/Contracts` para la suite de 0327.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0314 antes que 0315, 0328, 0329 y 0332: toda validación de destinos sale de la misma política.
- 0326 antes que 0327 y que cualquier adaptador; 0327 antes que 0328, 0330 y 0333 (los adaptadores heredan la suite).
- 0328 antes que 0330 y 0333: ningún adaptador hace HTTP sin la conexión protegida.
- 0319 antes que 0320; 0322 y 0323 antes que 0324.

**PRs**: si E1–E8 están completas, las fases A–F van en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E9 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt, y además el paso 2 de «Antes de escribir código» (Q119–Q126) y la subsección «Qué depende de spikes» de «Prerrequisitos y orden por fases».

### Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0020, ADR-0025, ADR-0038 y ADR-0039)

- Monolito modular hexagonal: los manejadores solo llaman a `RecordNotice`; ningún módulo referencia `Notifications.Contracts`; el adaptador `DeviceCloud.Adapters.Notifications.Http` solo implementa puertos de Notifications.
- Ningún aviso lleva nombres de ficheros, rutas, `clientPath`, nombres de Jobs, texto de una IA ni datos de otro usuario; ninguno permite actuar desde el mensaje; los enlaces son rutas de una lista cerrada sin tokens.
- Toda conexión saliente pasa por la política de destinos con la IP validada en cada intento, sin proxy ni redirecciones.
- URLs de webhooks, temas y tokens de ntfy, secretos HMAC, claves VAPID y *endpoints* push nunca van a logs, auditoría ni respuestas (salvo el secreto, una vez).
- Configurar canales exige Sesión `Pwa` y solo los propios; el *feed* de Android solo con la Sesión `Device` de su Dispositivo.
- Vocabulario del glosario (Aviso, Canal de avisos, Centro de avisos, Espacio, Dispositivo, Job, Ejecución…). Código, identificadores y commits en inglés; documentación y textos en español.
- Toda decisión que tomes y no esté en la documentación va al PR en «Decisiones tomadas por el agente».

### Límites

- **No edites ningún ADR.** Si discrepas, añade una fila a la tabla de preguntas abiertas del handoff (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que el H1 sigue intacto y que la tabla es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI sin preguntarme. E9 solo aprueba `Lib.Net.Http.WebPush` (Q119, resuelta) en `DeviceCloud.Adapters.Notifications.Http`; Angular ya trae `@angular/service-worker`).
- No implementes nada de E10 en adelante.

### Cómo ejecutar build y tests en local

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release            # reglas de Notifications y del adaptador HTTP (0313, 0328)
dotnet test tests/Integration -c Release                   # cola, despachador, reconciliación, feed, seguridad (0326, 0334, 0342, 0346, 0348)
dotnet test tests/Contracts -c Release                     # suite de INotificationChannel (0327, 0330, 0333)

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0343
cd android && ./gradlew test connectedDebugAndroidTest                            # 0340, 0345 (emulador)
```

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado. En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos.
- `docs/modules/notifications.md` y las secciones de E9 al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E8 siguen en verde; 0342 y 0348 (seguridad), 0343 (E2E) y 0345 (emulador) en verde.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E9

| Pregunta | Qué hacer al implementar (si sigue abierta) |
|---|---|
| Q119 (biblioteca de Web Push) | **Resuelta**: `Lib.Net.Http.WebPush` con el `HttpClient` del adaptador; vectores de RFC 8291 en la suite (0333) |
| Q120 (credencial del *feed* de Android) | **Resuelta** (U3, 2026-11-14): *feed* con la Sesión `Device` limitado a su canal, que amplía las rutas de U1 de E6 (0334, 0340, 0341; ADR-0039 `Aceptado`) |
| Q121 (`http` en la lista permitida, **resuelta** sin cambios) | Solo `https` (0314) |
| Q122 (servicios push admitidos, **resuelta** sin cambios) | Lista cerrada de hosts en configuración (0332) |
| Q123 (avisos al admin gestor, **resuelta** sin cambios) | No recibe avisos de sus asignados (0316) |
| Q124 (Web Push ligado a la Sesión, **resuelta** sin cambios) | Suscripción borrada al terminar la Sesión (0332, 0337) |
| Q125 (Gotify, **resuelta** sin cambios) | Sin plantilla (0330) |
| Q126 (nombres en webhooks) | **Resuelta** (U2, 2026-11-14): «Ocultar nombres» activado por defecto en los webhooks a destinos públicos (0329, 0338) |

Decisiones del usuario de la revisión independiente del PR #20 (2026-11-14), ya en los issues:
- **U1**: reconciliación periódica (0346, con el cambio de «como mucho una vez» en notifications.md §7.1).
- **U2**: nombres ocultos por defecto hacia destinos públicos (0329, 0338).
- **U3**: *feed* de Android con la Sesión `Device` y `403 session_kind_not_allowed` en el resto (0325, 0334, 0335; nota en 0217).
- **U4**: la lista permitida excluye los servicios del despliegue (0314, 0328).

Hallazgos técnicos ya aplicados en los issues:
- **B1**: sin reutilizar conexiones (0328, 0330).
- **N2**: rangos (0314).
- **N3** y **N4**: desactivación y reparto (0326).
- **N5**: `NoticeSource` (0313, 0316).
- **N6**: enlace de Web Push (0333, 0336).
- **N7**: avisos de seguridad tras revocar la Sesión (0326).
- **N8** y **N9**: firma y ntfy (0330).
- **N11**: conector inyectable (0328).
- **N12**: 0347 y 0348.
- **N13**: renovación de la suscripción (0332, 0337).
- **N14**: entregas del sistema al cambiar de rol (0320).

Si al implementar ves un problema, pregúntame antes de desviarte.
