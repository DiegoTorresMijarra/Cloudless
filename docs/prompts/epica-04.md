# Prompt de arranque — Épica E4 Ingesta y protocolo de backup

Registro de cómo se especificó la épica E4. La lanzó el orquestador local ([orquestador-local-e4.md](orquestador-local-e4.md)) como subagente `especificador`, en una rama `epica-04` creada desde `origin/master` con la Fase 0, E1, E2, E3 y las resoluciones de preguntas abiertas (PR #8) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-04) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto (Q71–Q81). La revisión adversaria independiente del PR #9 encontró cuatro bloqueantes (B1–B4) y varios no bloqueantes, corregidos en la misma rama; añadió Q82, cambió a la opción conservadora las propuestas de Q72, Q76 y Q78 y dividió el issue 0130 en tres (0130, y los nuevos 0133 y 0134). La implementación la hace el usuario en local con [implementacion-local-e4.md](implementacion-local-e4.md).

---

Usa el agente `especificador`.

Vamos a especificar **solo la épica E4 «Ingesta y protocolo de backup»** (lado servidor) de `docs/research/04-handoff-especificador.md`. Es una sesión de especificación: documentación e issues, sin código de negocio. El usuario no está disponible: todo lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta con su propuesta por defecto (la conservadora). No pidas confirmación; termina el trabajo.

**Rama y Git**: `git fetch origin master` y rama `epica-04` desde `origin/master`. Push normal, nunca `force push` ni `reset` remoto. Commits Conventional Commits en inglés, agrupados por tema, con push tras cada uno. PR hacia `master` con `gh pr create`, cuerpo en español con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` y la tabla de preguntas del handoff (siguiente libre: Q71).
2. ADRs 0002, 0004, 0005, 0006, 0007, 0010, 0011, 0012, 0013, 0017, 0018, 0020, 0021, 0022, 0023 y 0024.
3. Arquitectura §3, §5.1, §6 y §7; glosario.
4. `docs/modules/identity.md`, `storage.md` y `authorization.md` como modelo: `IStorageIngestion`, `IStorageQueries`, `IDeviceRootProvisioning`, `IBlobHoldProvider`, el protocolo `ReserveAsync`/`PutAsync`/`ConfirmAsync` de Blobs y el orden global de bloqueos (storage.md §6.4), las cuotas (§2.6), la regla 3 de Dispositivo con `IDeviceReachContributor`, la Sesión `Device` sin acciones sensibles y la base `AdminAssignment` solo en `Pwa`.
5. Issues 0001, 0002, 0005, 0006, 0012, 0028, 0029, 0034, 0049, 0052, 0054–0056, 0064, 0073 y 0078; la plantilla de issue; `epica-01.md` a `epica-03.md` e `implementacion-local-e3.md` como estilo; `issues/README.md` (siguiente issue libre: 0100).

**Decisiones del usuario para E4** (2026-11-04; se aplican tal cual)

| Tema | Decisión |
|---|---|
| Alcance | Servidor (módulos Backup e Ingest) y DTOs versionados del protocolo en `Shared/DeviceCloud.Contracts` con un documento del protocolo. `DeviceCloud.Client` es de E6. Tests de integración con `HttpClient` y un cliente tus de pruebas. En Shared, solo los DTOs del protocolo de backup que consumen los clientes .NET (Q9) |
| Documentos | `backup.md` e `ingest.md`. Ingest no conoce los Jobs: recibe una entrada de manifiesto autorizada por Backup |
| Planificación | El Job guarda la pauta (intervalo o cron simple, «solo Wi-Fi», «solo cargando») y el agente la ejecuta; el servidor no dispara nada. «Ejecutar ahora» desde la PWA, recogido en la siguiente consulta del agente. El servidor detecta Jobs atrasados y publica un evento |
| Jobs | Crear y editar exige sesión interactiva con `backup.manage` sobre el destino (PWA, también la del APK). La Sesión `Device` solo lee sus Jobs y registra Ejecuciones |
| Destino | Cualquier carpeta con `backup.manage`, incluso de un Espacio compartido; dentro se crea o reutiliza el `DeviceRoot` de ese Dispositivo en ese Espacio. El Dispositivo escribe como él mismo (⊆ permisos del usuario) |
| Rutas | `DeviceRoot/<Origen>/<ruta relativa>`; separador `/`; cada segmento con las reglas de nombres de E2 |
| Manifiesto | Lotes de hasta 1000 entradas con `batchId` (reenviarlo devuelve la misma respuesta); respuesta `unchanged`, `link` o `upload` (con `uploadId` para una entrada) y errores por entrada |
| Plan y cuota | Plan completo + reserva: los lotes solo clasifican; al cerrar el plan, si no cabe entero en la cuota del Espacio y del usuario, `507` con lo que falta antes de transferir nada; si cabe, se reservan los bytes hasta que se crea cada Versión o la Ejecución termina o caduca; después, Versiones de `link` por lotes internos y solo entonces subidas. Amplía el contrato de Storage respetando el orden global de bloqueos |
| tus | La creación lleva el `uploadId`; la ruta, el hash, el tamaño y el `mtime` salen de la entrada autorizada; los metadatos de ADR-0012 solo como comprobación |
| Límites de tus (propuestas locales, a revisar con S3) | 10 GiB por fichero, `PATCH` de 64 MiB, caducidad a las 24 h, 4 subidas simultáneas por Dispositivo, staging en disco local con 5 GiB libres (`503 staging_full`) |
| Hash | Recalculado en el servidor; si no coincide, staging descartado, `hash_mismatch` (tus 460), el agente recalcula y reenvía; tras 3 fallos, omitida como «fichero que cambia» |
| Commit | Versión al completar cada subida (hash → `StoreBlobAsync` → `CommitVersionAsync`); una Ejecución cortada conserva lo subido |
| Ejecuciones | `Planning`, `Uploading`, `Completed`, `CompletedWithErrors`, `Failed`, `Cancelled`, `Abandoned`; una activa por Job (abrir otra devuelve la existente); `Abandoned` sin actividad en 6 h (propuesta local), con reservas liberadas y subidas caducadas |
| Borrados | `propagate` con lista explícita; solo `File` bajo `DeviceRoot/<Origen>`; más de 100 ficheros o más del 20 % del origen (propuesta local) → pendientes de confirmación en la PWA (E5 la pantalla, E4 la API) y el resto sigue |
| Renombrados | No se detectan |
| Casos límite | Sin enlaces simbólicos, permisos ni atributos extendidos; ficheros vacíos admitidos; `SourceMTime` UTC con milisegundos tal cual (fechas futuras marcadas); nombres inválidos o que colisionan al normalizar → error por entrada |
| Abuso (propuestas locales) | Lote ≤ 1000 entradas y 1 MiB; ruta ≤ 1024 caracteres y 64 niveles; plan ≤ 200 000 entradas; 60 peticiones de protocolo por minuto por Dispositivo; 10 Ejecuciones al día por Dispositivo; un Dispositivo revocado o en `relink_required` se corta en la siguiente petición |
| Informe | Contadores y lista de entradas con error (≤ 1000); auditoría por Versión (Q43) más inicio y fin de la Ejecución; eventos `BackupRunCompleted`, `BackupRunFailed`, `BackupJobOverdue`, `MassDeletionPendingConfirmation` |
| Protocolo | `DeviceCloud-Protocol: 1` en cada petición; versión actual y anterior; si no, `426 protocol_unsupported` con la mínima; hash como `sha256:<hex>` |
| Prompt de implementación local | Sí, con prerrequisitos por fases y cierre transitivo calculado con un script |

**Entregables**: `backup.md`, `ingest.md` y el documento del protocolo; issues desde 0100 (S o M, Gherkin con error y permiso denegado, dependencias a números menores y existentes sin ciclos, escenarios ejecutables), incluidos la ampliación de Storage con la reserva de cuota, `IDeviceReachContributor` si sigue haciendo falta, trabajos periódicos (abandono, staging, atrasados), auditoría y un test de propiedades o concurrencia de la reserva frente a commits, caducidad y GC; este prompt e `implementacion-local-e4.md`; preguntas desde Q71; `docs/README.md`, `issues/README.md` y `docs/roadmap.md` al día.

**Restricciones**: sin editar ADRs (`git diff origin/master -- docs/adr` vacío); sin especificar E5 ni posteriores (solo la API que necesitarán); sin código de negocio; vocabulario del glosario (nunca la palabra inglesa del motor S3 para referirse a un Espacio); cifras propias marcadas como decisión o propuesta local; atención a concurrencia, pérdida de datos y escalada de privilegios (reserva frente a commit, caducidad y reintento; lote reenviado frente a plan cerrado; dos Ejecuciones en carrera; subida que termina tras el `Abandoned`; hash frente al GC; borrado propagado frente a subida concurrente; Dispositivo revocado a mitad; escapar del `DeviceRoot` con rutas o `uploadId` ajenos; Sesión `Device` que crea Jobs; denegación de servicio por staging o planes enormes).

**Verificación con scripts propios**: enlaces y anclas; 7 secciones y tamaños; dependencias; escenarios ejecutables; tabla de `issues/README.md`; cierres de fases de `implementacion-local-e4.md`; `docs/adr` sin cambios; ninguna línea añadida con la palabra prohibida; árbol limpio y subido.
