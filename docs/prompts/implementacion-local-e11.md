# Prompt de arranque — Implementación local de E11 Réplica

Prompt para la sesión de **implementación** de la épica E11 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E11 ([epica-11.md](epica-11.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E11 Réplica** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/11-replica/` (0399–0441) siguiendo `docs/modules/replication.md` §18 y las secciones «Ampliaciones de E11» de `storage.md` (§17), `identity.md` (§18), `notifications.md` (§18), `mcp.md` (§15), `approvals.md` (§16), `pwa.md` (§19), `settings.md` (§16) y `backup.md` (§20). Eso incluye:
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
2. **Preguntas abiertas de E11** (Q129–Q132): comprueba en `docs/research/04-handoff-especificador.md` si ya están resueltas. Si siguen abiertas, implementa la opción provisional (tabla del final) y avísame.
3. **Spike S1**: comprueba si 0001 y 0002 tienen resultado. 0001 crea el proyecto `tests/Contracts` (ya lo pedía E10). **0411** (suite del adaptador S3 contra el motor elegido) no se cierra hasta que 0002 decida el motor. Mientras, puedes desarrollar y probar contra cualquiera de los dos perfiles del compose (`seaweedfs`, `rustfs`). Lo que el motor no admita (por ejemplo Object Lock) se omite con `Skip` y su motivo, nunca en verde silencioso.
4. **Sin proveedores reales**: ningún test ni comando de esta sesión se conecta a AWS, Backblaze B2, Wasabi ni Cloudflare R2 (decisión del usuario). Los perfiles quedan documentados sin probar.
5. Lee, en este orden:
   - `CLAUDE.md`; `docs/README.md` y `docs/roadmap.md`;
   - `docs/modules/replication.md` entero (E10 y §18) y las secciones de E11 de los demás módulos;
   - ADR-0002, ADR-0004, ADR-0005, **ADR-0014**, **ADR-0015**, ADR-0017, ADR-0024, ADR-0025, ADR-0035, ADR-0036, ADR-0037, ADR-0038, ADR-0040, ADR-0042, **ADR-0043**, **ADR-0044** y **ADR-0045**;
   - la plantilla `docs/templates/issue.md`;
   - los issues de la fase que vayas a implementar y los de otras épicas de los que dependen.
6. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E11 (cada fase añade a lo de las anteriores):

| Fase de E11 | Issues de E11 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, persistencia, puerto y destinos salientes** | 0399–0402 | Spike 0001. E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0045 y 0048–0050. E4: 0104–0107. E5: 0136–0138. E9: 0312–0316 y 0325–0328. E10: 0349–0351 |
| **B. Cifrado y custodia de la clave** | 0403–0406 | Lo anterior + E0: 0011. E1: 0027. E8: 0269, 0270 y 0303. E10: 0358 y 0359 |
| **C. Adaptador S3** | 0407–0411 | Lo anterior + **spike 0002** (solo para 0411) |
| **D. Destinos, vínculos y motor de réplica** | 0412–0421 | Lo anterior + **spike 0007** (S4, a través de 0360 de E10). E0: 0012 y 0099. E2: 0046 y 0051–0066. E3: 0074–0079, 0083–0086, 0092 y 0094. E5: 0139. E6: 0183. E10: 0352–0357 y 0360–0367 |
| **E. Reconciliación, relevo y baja** | 0422–0424 | Lo anterior + E10: 0370–0372 y 0398 |
| **F. Restauración** | 0425–0428 | Lo anterior + E10: 0369 y 0373 |
| **G. Eventos, avisos, salud y MCP** | 0429–0432 | Lo anterior + **spikes 0003 y 0004 (S2, a través de E8)** y 0005. E0: 0014. E1: 0032, 0034, 0035, 0037, 0040 y 0135. E2: 0068. E3: 0080, 0088 y 0089. E4: 0100–0103 y 0108–0127. E5: 0150. E6: 0182, 0184, 0185 y 0217. E8: 0259, 0261, 0262, 0264–0268, 0271–0275, 0280, 0287–0291, 0300, 0304 y 0305. E9: 0317–0320 y 0346. E10: 0374–0376 y 0384–0388 |
| **H. PWA** | 0433–0437 | Lo anterior + E5: 0152, 0153, 0167 y 0168. E8: 0292 y 0306. E9: 0329, 0331, 0335, 0336, 0338 y 0339. E10: 0389–0391 |
| **I. Verificación** | 0438–0441 | Lo anterior + E3: 0090. E10: 0377 y 0396 |

Comprobado con el mismo script:
- todas las dependencias declaradas tienen número menor y existen;
- no hay ciclos;
- ninguna dependencia apunta a una fase posterior;
- **no hay excepciones de orden**.

Lo de arriba es el **mínimo**. Si E1–E10 están completas, no hace falta comprobar issue a issue.

### Qué depende de spikes

- **S1**: 0001 (proyecto `tests/Contracts`) para la suite ampliada de 0401; **0002** solo para **0411** y para 0439, que reutiliza su suite.
- **S4**: 0007 (en la nube) a través de la detección de discos de E10 (0360), de la que dependen el inventario y el motor (0362). Ningún issue de E11 espera a 0008.
- **S2** (0003, 0004): solo la fase G en adelante, a través de E8. Si E8 no está, se puede hacer todo lo demás dejando 0429–0432 y lo que depende de ellas para el final.
- **S3** (0005): solo a través de E4; no cambia nada de E11.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0402 antes que 0407: ninguna conexión al proveedor sin la política de destinos salientes.
- 0403 → 0405 antes de subir nada: ningún objeto en claro, ni siquiera en tests de integración del motor.
- 0406 antes de cualquier volcado con Destinos S3: los secretos nunca en el volcado.
- 0414 → 0415 → 0416: la papelera remota solo se marca al confirmar.
- 0418 después de 0416: la retención sube los Blobs directamente a la papelera remota.
- 0422 → 0423: reconectar y conectar siempre reconcilian.
- 0423 antes que 0427: los pasos de reinicio de los Destinos S3 los necesita la reconstrucción.

**PRs**: si E1–E10 están completas, las fases A–I van en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E11 y con su lista de issues cerrados.

## Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0025, ADR-0038 y ADR-0043 a ADR-0045)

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
- **Secretos**: la clave maestra, el kit y las credenciales nunca van a logs, auditoría, avisos, MCP, volcado ni almacenamiento del navegador. El kit se entrega una vez; la clave nunca se vuelve a mostrar tras confirmarlo.
- **Permisos**: solo el superadmin en Sesión `Pwa` gestiona Destinos S3, vínculos y restauraciones. `replica_key` para crear, ver el kit, regenerar la clave, cambiar la conexión, reconectar y borrar lo remoto; `export_dump` para activar el volcado.
- **Destinos salientes**: la política de ADR-0038 para todo endpoint S3, con la lista permitida propia de la réplica; nunca los servicios del propio despliegue.
- **Retención**: solo lo purgado antes de replicarse, con topes y 14 días; un Destino deshabilitado no retiene nada.
- **Restauración**:
  - tras restaurar, los Destinos S3 quedan `Disabled(server_restored)` y se reconectan con credenciales y kit;
  - la primera Ejecución de cada vínculo es manual;
  - conectar y reconectar toman el relevo.
- **Vocabulario** del glosario: Destino de réplica, Contenedor del proveedor, Vínculo de réplica, Ejecución de réplica, Estado de réplica, Papelera remota, Retención de Blobs, Clave maestra del Destino, Kit de recuperación de la réplica, Espacio, Nodo, Versión, Blob…
- La palabra inglesa que S3 usa para su contenedor no aparece en la documentación; en el código, solo en las llamadas al SDK.
- **Idioma**: código, identificadores y commits en inglés; documentación y textos en español.
- Toda decisión que tomes y no esté en la documentación va al PR en «Decisiones tomadas por el agente».

## Límites

- **No edites ningún ADR.** Si discrepas, añade una fila a la tabla de preguntas abiertas del handoff (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que la tabla es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI sin preguntarme. E11 solo usa:
  - `AWSSDK.S3`, el de ADR-0005, en el adaptador S3 de la réplica;
  - `System.Security.Cryptography` y `System.IO.Compression` de la plataforma;
  - la biblioteca del QR de **Q129** si el usuario la aprueba (provisional: `QRCoder`).
- No implementes Drive, OneDrive ni Rclone, ni el cifrado del export a disco, ni la rotación de la clave maestra en sitio.
- No ejecutes nada contra proveedores reales.

## Cómo ejecutar build y tests en local

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release                          # cifrado, dominio, pauta y atraso (0399, 0403, 0419)
dotnet test tests/Architecture.Tests -c Release            # SDK, OutboundHttp, IStorageIngestion (0400, 0402, 0426)
dotnet test tests/Contracts -c Release                     # ReplicationTargetContract en memoria y S3 contra el motor local (0401, 0411)
dotnet test tests/Integration -c Release                   # motor, papelera, retenciones y GC, reconciliación, relevo, seguridad, costes (0414–0424, 0438, 0439)
dotnet test tests/E2E.Recovery -c Release                  # reconstrucción desde la réplica (0428)

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0440
```

El motor S3 local se levanta con Testcontainers (imagen del compose). Los tests de Object Lock que el motor no admita se omiten con `Skip` explícito.

## Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado. En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura en verde; build sin avisos.
- `docs/modules/replication.md` §18 y las secciones de E11 al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica:
  - las suites de E1–E10 siguen en verde;
  - 0411 (contrato contra el motor de S1), 0428 (reconstrucción desde la réplica), 0438 (seguridad), 0439 (costes y límites) y 0440 (E2E) en verde.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

## Preguntas que afectan a E11

| Pregunta | Qué hacer al implementar (si sigue abierta) |
|---|---|
| Q129 (biblioteca del QR) | `QRCoder` (MIT) solo en `Replication.Infrastructure`, SVG mostrado como imagen (0405, 0434). Si se rechaza, solo texto y avisar |
| Q130 (`http` para un S3 de casa) | Solo `https`, también en la lista permitida de la réplica (0402, 0412) |
| Q131 (`admin` y la réplica) | La acción `admin` sobre un Nodo no configura su réplica: solo el superadmin (0412, 0413) |
| Q132 (quién restaura desde la réplica) | Solo el superadmin en Sesión `Pwa`; el destino con `write` y cuota (0425, 0426, 0436) |
| Q29, Q45 (resueltas) | Aplicadas en ADR-0044: estado de réplica en el servidor y `IBlobHoldProvider` acotado |

Si al implementar ves un problema, pregúntame antes de desviarte.
