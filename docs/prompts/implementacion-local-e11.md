# Prompt de arranque — Implementación local de E11 Réplica

Prompt para la sesión de **implementación** de la épica E11 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E11 ([epica-11.md](epica-11.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E11 Réplica** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/11-replica/` (0399–0447, y 0449–0450, añadidos al resolver Q133) siguiendo `docs/modules/replication-s3.md` y las secciones «Ampliaciones de E11» de `storage.md` (§17), `identity.md` (§18), `notifications.md` (§18), `mcp.md` (§15), `approvals.md` (§16), `pwa.md` (§19), `settings.md` (§16) y `backup.md` (§20). Eso incluye:
- la réplica **cifrada** a S3, con la clave maestra y el kit de recuperación;
- el adaptador S3 genérico y su suite de contrato contra el motor local;
- el estado de réplica en el servidor, los vínculos con pauta, el manifiesto cifrado, la papelera remota y Object Lock;
- la retención en el GC;
- la reconciliación y el relevo;
- la restauración de Nodos y la reconstrucción desde la réplica;
- la política de destinos salientes compartida;
- MCP, los avisos, el panel de salud y la UI genérica de Destinos;
- las pruebas de seguridad, costes y extremo a extremo.

Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos. Por ejemplo:
   - el puerto `IReplicationTarget` y su suite (0351), el inventario en una instantánea (0362), el volcado (0363), la reconstrucción y sus pasos de reinicio (0370–0373, 0398), los disparos y el limitador del export (0366, 0367), las tools y `configure_replication` de E10 (0384, 0385), los eventos y el panel de salud del export (0386–0388) y sus pantallas (0389–0391);
   - la política de destinos salientes y su conector (0314, 0315, 0328);
   - la reautenticación y `export_dump` (0303, 0358);
   - el GC de Storage (0063, 0064).

   Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Preguntas de E11**: Q129–Q132 están resueltas (revisión del PR #23). **Q133** (proteger el anillo de Data Protection en reposo) también está resuelta: el anillo se cifra con un certificado de la instalación ([ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)). Lo hacen 0022 y 0448 de E1, y E11 añade la fase J (0449, 0450).
3. **Spike S1**: comprueba si 0001 y 0002 tienen resultado. 0001 crea el proyecto `tests/Contracts` (ya lo pedía E10). **0411** (suite del adaptador S3 contra el motor elegido) no se cierra hasta que 0002 decida el motor. Mientras, puedes desarrollar y probar contra cualquiera de los dos perfiles del compose (`seaweedfs`, `rustfs`). Lo que el motor no admita (por ejemplo Object Lock) se omite con `Skip` y su motivo, nunca en verde silencioso.
4. **Sin proveedores reales**: ningún test ni comando de esta sesión se conecta a AWS, Backblaze B2, Wasabi ni Cloudflare R2 (decisión del usuario). Los perfiles quedan documentados sin probar.
5. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden:
   - `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E11: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan;
   - `docs/modules/replication-s3.md` entero; de `docs/modules/replication.md` (núcleo de E10), las secciones a las que enlaza: §1, §3.4, §6, §7.2, §8.1, §9.3, §9.6, §9.8, §11; y de los demás módulos, estas secciones (las ampliaciones de E11 y las que citan sus issues): `identity.md` §18, §19.5, §19.6; `storage.md` §17; `authorization.md` §15.1; `backup.md` §20; `settings.md` §16; `pwa.md` §19; `mcp.md` §8, §15; `approvals.md` §16; `notifications.md` §8.6, §18;
   - ADR-0002, ADR-0004, ADR-0005, **ADR-0014**, **ADR-0015**, ADR-0017, ADR-0024, ADR-0025, ADR-0035, ADR-0036, ADR-0037, ADR-0038, ADR-0040, ADR-0042, **ADR-0043**, **ADR-0044**, **ADR-0045** y **ADR-0046**;
   - la plantilla `docs/templates/issue.md`;
   - los issues de la fase que vayas a implementar y los de otras épicas de los que dependen.

   Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
6. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e11.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E11 (cada fase añade a lo de las anteriores):

| Fase de E11 | Issues de E11 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, persistencia, puerto y destinos salientes** | 0399–0402 | Spike 0001. E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0045 y 0048–0050. E4: 0104–0107. E5: 0136–0138. E9: 0312–0316 y 0325–0328. E10: 0349–0351 |
| **B. Cifrado y custodia de la clave** | 0403–0406 | Lo anterior + E0: 0011. E1: 0027. E8: 0269, 0270 y 0303. E10: 0358 y 0359 |
| **C. Adaptador S3** | 0407–0411 | Lo anterior + **spike 0002** (solo para 0411) |
| **D. Destinos, vínculos y motor de réplica** | 0412–0423 | Lo anterior + **spike 0007** (S4, a través de 0360 de E10). E0: 0012 y 0099. E2: 0046, 0051–0066 y 0068. E3: 0074–0079, 0083–0086, 0092 y 0094. E5: 0139. E6: 0183. E10: 0352–0357 y 0360–0367 |
| **E. Reconciliación, relevo y baja** | 0424–0427 | Lo anterior + E10: 0370–0372 y 0398 |
| **F. Restauración** | 0428–0431 | Lo anterior + E10: 0369 y 0373 |
| **G. Eventos, avisos, salud y MCP** | 0432–0436 | Lo anterior + **spikes 0003 y 0004 (S2, a través de E8)** y 0005. E0: 0014. E1: 0032, 0034, 0035, 0037, 0040 y 0135. E3: 0080, 0088 y 0089. E4: 0100–0103 y 0108–0127. E5: 0150. E6: 0182, 0184, 0185 y 0217. E8: 0259, 0261, 0262, 0264–0268, 0271–0275, 0280, 0287–0291, 0300, 0304 y 0305. E9: 0317–0320, 0322–0324 y 0346. E10: 0374–0376 y 0384–0388 |
| **H. PWA** | 0437–0442 | Lo anterior + E5: 0152, 0153, 0167 y 0168. E8: 0292 y 0306. E9: 0329, 0331, 0335, 0336, 0338 y 0339. E10: 0389–0391 |
| **I. Verificación** | 0443–0447 | Lo anterior + E3: 0090. E10: 0377 y 0396 |
| **J. Certificado del anillo** (Q133, añadida después) | 0449–0450 | Lo anterior + E1: **0448** (sus dependencias, 0012, 0022 y 0040, ya están en las fases anteriores) |

Comprobado con el mismo script:
- todas las dependencias declaradas tienen número menor y existen;
- no hay ciclos;
- ninguna dependencia apunta a una fase posterior;
- **no hay excepciones de orden**.

Lo de arriba es el **mínimo**. Si E1–E10 están completas, no hace falta comprobar issue a issue.

### Qué depende de spikes

- **S1**: 0001 (proyecto `tests/Contracts`) para la suite ampliada de 0401; **0002** solo para **0411** y para 0445, que reutiliza su suite.
- **S4**: 0007 (en la nube) a través de la detección de discos de E10 (0360), de la que dependen el inventario y el motor (0362). Ningún issue de E11 espera a 0008.
- **S2** (0003, 0004): solo la fase G en adelante, a través de E8. Si E8 no está, se puede hacer todo lo demás dejando 0432–0436 y lo que depende de ellas para el final.
- **S3** (0005): solo a través de E4; no cambia nada de E11.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0402 antes que 0407: ninguna conexión al proveedor sin la política de destinos salientes.
- 0403 → 0405 antes de subir nada: ningún objeto en claro, ni siquiera en tests de integración del motor.
- 0406 antes de cualquier volcado con Destinos S3: los secretos nunca en el volcado.
- 0416 → 0417 → 0418: la papelera remota solo se marca al confirmar; el relevo atómico (0417) antes que cualquier lector del manifiesto.
- 0415 y 0418 antes que 0420: la retención por vínculo necesita el evento ampliado y sube los Blobs directamente a la papelera remota.
- 0424 → 0425 → 0426: reconectar y conectar siempre reconcilian, y la reconexión usa el relevo de 0425.
- 0426 antes que 0430: los pasos de reinicio de los Destinos S3 los necesita la reconstrucción.
- 0434 antes que 0435 y 0436: las superficies de E10 solo para `LocalDisk` antes de añadir las de la réplica.
- 0448 (E1) antes de la fase J. Hasta que exista, los tests usan el certificado efímero de 0022: el anillo va cifrado desde el principio.

**Renumeración** (revisión del PR #23): el tramo 0413–0447 se renumeró al dividir issues; los números de este documento y de `issues/README.md` son los vigentes.

**PRs**: si E1–E10 están completas (con 0448 de E1), las fases A–J van en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E11 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt, y además los pasos 2 (preguntas de E11), 3 (spike S1) y 4 (sin proveedores reales) de «Antes de escribir código» y la subsección «Qué depende de spikes» de «Prerrequisitos y orden por fases».

### Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0025, ADR-0038 y ADR-0043 a ADR-0045)

- **Arquitectura**:
  - el motor de réplica vive en `Replication.Application` y es el de E10;
  - el adaptador S3 solo escribe en su medio (ADR-0040);
  - solo `DeviceCloud.Adapters.Replication.S3` referencia `AWSSDK.S3` dentro de Replication;
  - `DeviceCloud.OutboundHttp` no referencia módulos.
- **Cifrado** (ADR-0043):
  - nada sale al proveedor sin cifrar salvo el marcador;
  - los nombres de Blob son HMAC;
  - nada de cifrado propio fuera de `AesGcmContentCipher`;
  - sin paquetes criptográficos nuevos.
- **Secretos**: la clave maestra, el kit y las credenciales nunca van a logs (tampoco los cuerpos de las peticiones que los llevan), auditoría, avisos, MCP, volcado ni almacenamiento del navegador. El kit se entrega una vez, en la respuesta del alta; la clave nunca se vuelve a mostrar tras confirmarlo. Data Protection con `SetApplicationName` fijo.
- **Permisos**: solo el superadmin en Sesión `Pwa` gestiona Destinos S3 y vínculos. `replica_key` para crear (también conectar), generar un kit nuevo, cambiar la conexión o las credenciales, probar las guardadas contra otra conexión, activar Object Lock, cambiar su modo o alargar la papelera con él, reconectar y borrar lo remoto; `export_dump` para activar el volcado. Las superficies de E10 solo aceptan `LocalDisk`.
- **Restaurar Nodos** (U3): cualquier usuario con `restore` + `read` (Nodos purgados: regla conservadora de replication-s3.md §16); el contenido **siempre** se descarga y descifra de la réplica, nunca se reutiliza por hash.
- **Object Lock** (U1, U2): `GOVERNANCE` por defecto, `COMPLIANCE` avanzado con tope de 90 días; «no disponible en esta versión» hasta que la suite de 0411 pase en verde; sin imágenes de pruebas nuevas.
- **Destinos salientes**: la política de ADR-0038 para todo endpoint S3, solo `https`, con la lista permitida propia de la réplica; nunca los servicios del propio despliegue.
- **Retención**: solo lo purgado antes de replicarse **dentro del alcance de un vínculo**, con topes y 14 días; un Destino deshabilitado no retiene nada; GC en modo seguro si no puede consultar.
- **Restauración y relevo**:
  - tras restaurar, los Destinos S3 quedan `Disabled(server_restored)` y se reconectan con credenciales y kit;
  - la primera Ejecución de cada vínculo es manual;
  - conectar con relevo y reconectar toman el relevo atómico, con confirmación si la réplica va por delante; el modo solo lectura no escribe nada (U5).
- **Vocabulario** del glosario: Destino de réplica, Contenedor del proveedor, Vínculo de réplica, Ejecución de réplica, Estado de réplica, Papelera remota, Retención de Blobs, Clave maestra del Destino, Kit de recuperación de la réplica, Espacio, Nodo, Versión, Blob…
- La palabra inglesa que S3 usa para su contenedor no aparece en la documentación; en el código, solo en las llamadas al SDK.
- **Idioma**: código, identificadores y commits en inglés; documentación y textos en español.
- Toda decisión que tomes y no esté en la documentación va al PR en «Decisiones tomadas por el agente».

### Límites

- **No edites ningún ADR.** Si discrepas, añade una fila a la tabla de preguntas abiertas del handoff (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que la tabla es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI sin preguntarme. E11 solo usa:
  - `AWSSDK.S3`, el de ADR-0005, en el adaptador S3 de la réplica;
  - `System.Security.Cryptography` y `System.IO.Compression` de la plataforma;
  - `QRCoder` (MIT) para el QR del kit, aprobado en Q129; comprueba la licencia y la versión al fijarla.
- No implementes Drive, OneDrive ni Rclone, ni el cifrado del export a disco, ni la rotación de la clave maestra en sitio.
- No ejecutes nada contra proveedores reales.

### Cómo ejecutar build y tests en local

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release                          # cifrado, dominio, pauta y atraso (0399, 0403, 0421)
dotnet test tests/Architecture.Tests -c Release            # SDK, OutboundHttp, IStorageIngestion (0400, 0402, 0429)
dotnet test tests/Contracts -c Release                     # ReplicationTargetContract en memoria y S3 contra el motor local (0401, 0411)
dotnet test tests/Integration -c Release                   # motor, papelera, retenciones y GC, reconciliación, relevo, seguridad, costes (0416–0427, 0443, 0445)
dotnet test tests/E2E.Recovery -c Release                  # reconstrucción desde la réplica (0431)

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0446
```

El motor S3 local se levanta con Testcontainers (imagen del compose). Los tests de Object Lock que el motor no admita se omiten con `Skip` explícito.

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado. En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos.
- `docs/modules/replication-s3.md` y las secciones de E11 al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica:
  - las suites de E1–E10 siguen en verde;
  - 0411 (contrato contra el motor de S1), 0431 (reconstrucción desde la réplica), 0443, 0444 y 0450 (seguridad), 0445 (costes y límites), 0446 (E2E) y 0449 (certificado perdido) en verde.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E11

| Pregunta | Qué hacer al implementar (si sigue abierta) |
|---|---|
| Q129 (biblioteca del QR) | **Resuelta**: `QRCoder` (MIT) solo en `Replication.Infrastructure`, SVG mostrado como imagen (0405, 0438) |
| Q130 (`http` para un S3 de casa) | **Resuelta**: solo `https`, también en la lista permitida de la réplica (0402, 0412) |
| Q131 (`admin` y la réplica) | **Resuelta**: la acción `admin` sobre un Nodo no configura su réplica; solo el superadmin (0412, 0414) |
| Q132 (quién restaura desde la réplica) | **Resuelta** (U3): `restore` + `read`; Nodos purgados con la regla conservadora; contenido siempre desde la réplica (0428, 0429, 0440) |
| Q133 (anillo de Data Protection en reposo) | **Resuelta** (cambia lo aplicado): anillo cifrado con el certificado de la instalación ([ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md); 0022 y 0448 de E1). En E11: 0405 y 0443 ajustados, 0449 (certificado perdido) y 0450 (robo de la base de datos y exclusión del certificado) |
| Q29, Q45 (resueltas) | Aplicadas en ADR-0044: estado de réplica en el servidor y `IBlobHoldProvider` acotado |

Si al implementar ves un problema, pregúntame antes de desviarte.
