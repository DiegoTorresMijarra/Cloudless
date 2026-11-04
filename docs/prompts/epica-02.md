# Prompt de arranque — Épica E2 Almacenamiento

Registro de cómo se especificó la épica E2. Se lanzó en una sesión cloud sobre la rama de trabajo, con la Fase 0 (PR #1) y E1 (PR #2) ya integradas en `master`. Las decisiones del usuario se dieron por adelantado en el propio prompt, así que la sesión no se detuvo a preguntar: las dudas restantes se registraron como preguntas abiertas (Q36–Q48).

---

Usa el agente `especificador`.

Vamos a especificar **solo la épica E2 Almacenamiento** de `docs/research/04-handoff-especificador.md`. Es una sesión de especificación: documentación e issues, sin código de negocio.

**Preparación de la rama**: fusionar `origin/master` en la rama de trabajo sin reescribir historia (sin `force push` ni `reset`) y abrir un PR nuevo hacia `master` cuyo diff solo contenga E2.

**Orden de lectura**
1. `CLAUDE.md`, `docs/README.md` y `docs/roadmap.md`.
2. `docs/research/00` a `04` (en especial 03 §3, §4, §5 y §7) y el glosario.
3. ADRs, en especial 0002, 0004, 0005, 0006, 0007, 0012, 0013, 0014, 0017 y 0019.
4. `docs/templates/issue.md`, `issues/README.md`, `docs/modules/identity.md` (modelo de documento de módulo) y los issues existentes (spikes 0001–0010, E0 0011–0015, E1 0016–0040; E2 empieza en 0041). Preguntas abiertas Q1–Q35, en especial Q8, Q9, Q18, Q24 y Q27.

**Objetivo**
1. `docs/modules/storage.md`: responsabilidades y límites, modelo de datos (Space, Node, NodeClosure, FileVersion, Blob, Thumbnail, UserQuota, UsageCounter, política de versionado y retención con su herencia, papelera), puertos coherentes con ADR-0005, casos de uso con errores y permisos, flujos (alta de Espacio, crear/mover/renombrar, alta de Versión, conflictos, papelera, retención, GC mark and sweep, cuotas, miniaturas), API REST, eventos y auditoría, estrategia de tests (propiedades del GC y contrato de `IBlobStore`).
2. Issues `issues/02-almacenamiento/NNNN-titulo-en-kebab.md` desde 0041 con la plantilla: Gherkin con errores y permisos denegados, ADRs, dependencias (incluidos S1 y E1/E0), tamaño S o M, tests por capa. Incluye: dominio y persistencia con `NodeClosure`, normalización de nombres, Versiones y conflictos, política de versionado con override por carpeta, papelera, GC, cuotas, Espacio personal y `DeviceRoot` automáticos, API, spike pequeño de HEIC y miniaturas asíncronas, adaptadores de `IBlobStore` solo si E2 los necesita (S3 tras S1), reacción a `DeviceLinked` y `UserDeactivated`, borrado definitivo y reasignación de propiedad, auditoría, tests de contrato y de propiedades. Sin pantallas (el explorador es de E5).
3. Este prompt como registro.
4. Preguntas abiertas nuevas en `04-handoff-especificador.md` (desde Q36); `docs/README.md`, `issues/README.md` y `docs/roadmap.md` actualizados.
5. Commit aparte `docs:` con los no bloqueantes pendientes de la revisión de E1 (sin cambiar decisiones).

**Decisiones del usuario para E2** (no se vuelven a preguntar)
- Nombres: `NormalizedName` = NFC + comparación insensible a mayúsculas; se conserva el original; unicidad (ParentId, NormalizedName) entre Nodos activos.
- Conflictos: es un backup, no una sincronización. Versiones distintas de varios Dispositivos se guardan todas; la actual es la de mayor `SourceMTime` (desempate por `UploadedAt`). Sin fusión ni copias de conflicto.
- Cuota: tamaño lógico; cuentan todas las Versiones y la papelera; aviso al 80 %, bloqueo al 100 %; por Espacio y por usuario; retención y papelera liberan cuota.
- Mover/renombrar: atómicos, solo metadatos y `NodeClosure`; fallan si colisiona el nombre. Mover entre Espacios fuera de E2 (pregunta abierta).
- Versión actual: nunca se purga por retención (10 versiones o 90 días solo para las anteriores; papelera de 30 días); el usuario puede borrar versiones anteriores concretas con confirmación y auditoría; las Versiones de Nodos en papelera se purgan al vaciarla.
- Versionado configurable por Espacio con override por carpeta heredado (mismo mecanismo que la ACL). Sin versionado, la nueva Versión reemplaza a la actual. Q7 queda matizada.
- GC: mark and sweep que recalcula referencias desde `FileVersion`, marca huérfanos con fecha y los borra tras la gracia (7 días, configurable). Test de propiedades con subidas concurrentes.
- Miniaturas: solo imágenes; WebP 256 px (S) y 1024 px (M); trabajo asíncrono; icono genérico si falla. HEIC en un spike pequeño.
- Espacios: los crea el admin o el superadmin con propietario; Espacio personal por usuario; `DeviceRoot` automático al vincular un Dispositivo o crear un Job, bajo el destino indicado.
- E2 especifica el borrado definitivo y la reasignación de propiedad de usuarios desactivados y reacciona a `DeviceLinked` y `UserDeactivated`. Dispositivos según la propuesta de Q18; Q24 y Q27 como dependencias abiertas.

**No hagas**: código de negocio, issues de otras épicas (tampoco E3), cambios en los ADRs. Vocabulario del glosario (nunca "bucket" para referirse a un Espacio). Si discrepas de un ADR, pregunta abierta.

**Al terminar**: verificación con scripts propios (enlaces y anclas, secciones y tamaños de los issues, dependencias sin ciclos, escenarios con artefactos de sus dependencias, tabla del backlog, `docs/adr` sin cambios), commits Conventional Commits agrupados por tema, PR hacia `master` con Resumen, Verificación, Ficheros creados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso (E3, sin especificar). Sin merge.
