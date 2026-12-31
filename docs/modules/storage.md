# Módulo Storage

Épica: **E2 Almacenamiento** (ampliado por E4 en §2.7 y §6.15, y por E5 en §12) · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0004](../adr/0004-versionado-en-dominio-cas.md), [0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md), [0005](../adr/0005-motor-s3-puerto-blobstore.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0014](../adr/0014-cifrado.md), [0017](../adr/0017-estrategia-testing.md), [0019](../adr/0019-export-disco-externo.md) · Issues: [02-almacenamiento](../../issues/README.md#e2-almacenamiento-02-almacenamiento)

> Este documento es el contrato del módulo para la épica E2. Las decisiones que no salen de los ADRs ni de las decisiones del usuario están marcadas como **(decisión local)** y se listan en el PR. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas).

## 1. Responsabilidad y límites

**Storage** es el núcleo: sabe *qué* hay guardado y *dónde* está en el árbol. Gestiona:
- Los **Espacios** (raíces lógicas del árbol, unidad de cuota, política de versionado, papelera y permisos base), incluido el Espacio personal de cada usuario.
- El **árbol de Nodos** (`Folder`, `File`, `DeviceRoot`) con su tabla de clausura `NodeClosure`, los nombres normalizados y las operaciones de crear, mover y renombrar.
- Las **Versiones** (`FileVersion`) de cada `File`, la elección de la Versión actual cuando varios Dispositivos suben versiones distintas y la restauración de versiones anteriores.
- El **índice de Blobs** (CAS, ADR-0004) y el acceso al motor a través del puerto `IBlobStore` (ADR-0005).
- La **política de versionado y retención** por Espacio con override por carpeta, la **papelera** y su caducidad.
- El **GC de Blobs** (mark and sweep con periodo de gracia).
- Las **cuotas** por Espacio y por usuario (`UserQuota`, `UsageCounter`).
- Las **miniaturas** de imágenes, generadas en segundo plano.
- La creación automática del Espacio personal y del `DeviceRoot`, y la reacción a la desactivación de usuarios.
- La **reasignación de la propiedad** de los Espacios de un usuario desactivado. En el MVP no hay borrado definitivo de usuarios: solo se desactivan ([Q42](../research/05-preguntas-resueltas.md#q42)).
- Los trabajos de mantenimiento del almacenamiento (retención, purga de la papelera, GC, recálculo de uso, reconciliación).

**No** hace (y dónde se hace):

| Fuera de Storage | Dónde |
|---|---|
| ACL heredable, grupos, admin delegado (`AdminAssignment`) y evaluación definitiva de `Can(principal, acción, Nodo)` | Authorization, E3. E2 usa una política provisional detrás del mismo puerto (§5.1, [Q37](../research/05-preguntas-resueltas.md#q37)) |
| Sesiones tus, staging, verificación del hash de la subida, manifiestos, Jobs y Ejecuciones | Ingest y Backup, E4. Storage les ofrece la fachada `IStorageIngestion` (§3.3) |
| Explorador, historial de Versiones, papelera y administración de Espacios y cuotas en la PWA | E5 (E2 no tiene pantallas). **Especificado en E5**: [pwa.md](pwa.md); lo que E5 añade al servidor está en §12 |
| Tools MCP sobre el árbol (`delete_node`, `restore_version`…) y confirmación con MRTR | E8 |
| Avisos al usuario (cuota al 80 %, disco lleno) | Notifications, E9 (Storage solo publica `QuotaThresholdReached`) |
| Export a disco externo y réplica | E10 y E11 (consumen eventos y fachadas de Storage) |
| El Dispositivo como principal: credencial y estado (vinculación, revocación, `relink_required`) | Identity, E1. Lo operativo (Jobs, Ejecuciones, última conexión) es de Backup, E4; Storage solo guarda el `DeviceRoot` como Nodo y se comunica con ambos por `Contracts` ([Q18](../research/05-preguntas-resueltas.md#q18), resuelta) |
| Mover Nodos entre Espacios distintos | E5 ([Q38](../research/05-preguntas-resueltas.md#q38), resuelta: se permitirá como movimiento atómico de metadatos; E2 responde `409 cross_space_move_not_supported`). **Especificado en E5**: §12.1 |
| Consulta y retención de la auditoría | Audit, E3 |
| Edición de los ajustes desde la PWA | Settings, con la administración de E5 ([Q17](../research/05-preguntas-resueltas.md#q17), resuelta). **Especificado en E5**: [settings.md](settings.md) y §12.9 |

### Términos del módulo

Se usan los términos del [glosario](../research/01-glosario.md) (Espacio, Nodo, DeviceRoot, Versión, Versión actual, Blob, CAS, Papelera, Política de retención, GC de blobs, Dispositivo). Además, en este módulo:

| Término | Definición |
|---|---|
| **Nodo raíz** | Nodo `Folder` sin padre que representa al Espacio en el árbol. Uno por Espacio; no se puede mover, renombrar ni enviar a la papelera como Nodo (se renombra con el Espacio) **(decisión local)** |
| **Espacio personal** | Espacio de tipo `Personal` que se crea automáticamente para cada usuario. Como mucho uno por usuario |
| **Política de versionado** | Política de retención del glosario ampliada con el interruptor de versionado: `(Enabled, MaxVersions, MaxAgeDays)`. Se define en el Espacio y se puede sobrescribir en una carpeta; la hereda su subárbol |
| **Override de versionado** | Política de versionado fijada en un `Folder` o `DeviceRoot` que sustituye a la heredada para todo su subárbol |
| **Raíz de papelera** | Nodo que el principal envió a la papelera. Sus descendientes van a la papelera con él y se restauran o purgan juntos |
| **Huérfano** | Blob sin ninguna referencia (ni `FileVersion` ni miniatura). El GC lo marca con fecha y lo borra tras el periodo de gracia |
| **Objeto suelto** | Objeto presente en el motor sin fila en el índice de Blobs (p. ej. una subida que falló tras el `PUT`). El GC lo trata como huérfano |

## 2. Modelo de datos

Esquema PostgreSQL `storage` (ADR-0006, un esquema por módulo, migraciones propias). Fechas en UTC (`timestamptz`); identificadores `uuid` v7 generados en la aplicación (mismo criterio que Identity). Los identificadores de usuario y de Dispositivo son `uuid` de Identity **sin clave foránea entre esquemas** (los módulos no comparten tablas) **(decisión local)**.

### 2.1 Agregados y tablas

```
Space(Id, Name, NormalizedName, Kind{Personal|Shared}, OwnerUserId, CreatedByUserId?,
      RootNodeId, QuotaBytes?, VersioningEnabled, MaxVersions?, MaxAgeDays?, TrashDays,
      State{Active|Deleting}, OwnerInactiveSince?, CreatedAt, UpdatedAt, RowVersion)
     -- único NormalizedName; único (OwnerUserId) donde Kind = Personal
     -- CreatedByUserId null en los Espacios personales (los crea el sistema)

Node(Id, SpaceId, ParentId?, Kind{Folder|File|DeviceRoot}, Name, NormalizedName, DeviceId?,
     State{Active|Trashed}, TrashedAt?, TrashedBy?, TrashRootId?, PurgeStartedAt?,
     CreatedAt, UpdatedAt, RowVersion)
     -- único (ParentId, NormalizedName) entre los Active (índice parcial)
     -- único (SpaceId) donde ParentId es null (Nodo raíz)
     -- único (SpaceId, DeviceId) entre los DeviceRoot Active
     -- TrashedBy = principal (tipo + id); TrashRootId = raíz de papelera (el propio Id si es la raíz)
     -- PurgeStartedAt: solo en raíces de papelera cuya purga ha empezado (impide restaurarlas)

NodeClosure(AncestorId, DescendantId, Depth)
     -- incluye (n, n, 0); PK (AncestorId, DescendantId); índice (DescendantId, Depth)

NodeVersioningOverride(NodeId PK, VersioningEnabled, MaxVersions?, MaxAgeDays?, SetAt, SetBy)
     -- solo en Nodos Folder o DeviceRoot

FileVersion(Id, NodeId, BlobHash, Size, SourceMTime, UploadedAt,
            UploadedByType{User|Device|Token}, UploadedById, UploadedByUserId, DeviceId?,
            IsCurrent, SupersededAt?, RestoredFromVersionId?, IdempotencyKey?)
            -- IdempotencyKey: id de la subida que la creó (índice único parcial); nula en las restauraciones y los `link`
DeletedIdempotencyKey(IdempotencyKey, VersionId, NodeId, FileName)
            -- clave de una Versión ya borrada; la rellena un disparador al borrar `file_versions` y no se purga
     -- único (NodeId) donde IsCurrent (índice parcial): como mucho una Versión actual por File

Blob(Hash PK, Size, ReservedAt, StoredAt?, RefCount, State{Pending|Present|Deleting},
     OrphanedAt?, DeletingSince?, EncryptionInfo?)
     -- Pending: reservado antes del PUT al motor; solo un Blob Present se puede referenciar
     -- DeletingSince: se fija en TODA transición a Deleting (sweep, reserva abandonada, objeto suelto);
     --   el GC retoma las filas Deleting estancadas por este campo (§6.9)
     -- EncryptionInfo reservado (ADR-0014), siempre null en E2

Thumbnail(BlobHash, Size{S|M}, ThumbBlobHash, Width, Height, CreatedAt)   -- PK (BlobHash, Size)
ThumbnailTask(BlobHash PK, Status{Pending|Processing|Ready|Failed|Unsupported}, Attempts,
              NextAttemptAt?, LeasedUntil?, LastError?, CreatedAt, UpdatedAt)   -- LeasedUntil: arrendamiento de Processing, también su testigo (§6.10)

UserQuota(UserId PK, QuotaBytes?)                      -- null = sin límite
UsageCounter(ScopeType{Space|User}, ScopeId, UsedBytes, WarnedThreshold?{80|100})   -- PK (ScopeType, ScopeId)

StrayObject(Hash PK, FirstSeenAt)                      -- objetos sueltos detectados por el GC
MaintenanceRun(Id, Kind{Retention|TrashPurge|BlobGc|UsageRecompute|Reconcile|SpaceDeletion},
               StartedAt, FinishedAt?, Status{Running|Succeeded|Failed}, Stats jsonb, ErrorCode?)  -- ErrorCode: código estable si Failed (0060)
```

Correspondencia con la [arquitectura §3](../research/03-arquitectura-propuesta.md#3-modelo-de-datos-núcleo):
- `Space.RetentionPolicy` se materializa como `VersioningEnabled`, `MaxVersions` y `MaxAgeDays` (decisión del usuario: versionado configurable). `TrashDays` se mantiene.
- `FileVersion.UploadedByPrincipal` se desglosa en tipo, id y usuario propietario del principal, porque la cuota de usuario se carga al usuario que sube (arquitectura §5.5b) **(decisión local)**.
- Se añaden `Space.Kind`, `Space.RootNodeId`, `Space.State`, `Space.OwnerInactiveSince`, `Node.TrashRootId`, `FileVersion.SupersededAt` y `FileVersion.RestoredFromVersionId`, `Node.PurgeStartedAt`, `Blob.State`, `Blob.ReservedAt`, `Blob.OrphanedAt`, `NodeVersioningOverride`, `ThumbnailTask`, `StrayObject` y `MaintenanceRun` **(decisión local)**.

### 2.2 Reglas del árbol

| Regla | Dónde se comprueba |
|---|---|
| Cada Espacio tiene exactamente un Nodo raíz (`Folder`, `ParentId` null, `Name` = nombre del Espacio). El Nodo raíz no se mueve, no se renombra como Nodo y no va a la papelera (`root_node_immutable`) | `Space`, `Node` |
| Un `File` no tiene hijos. Un `DeviceRoot` no contiene otro `DeviceRoot` (`device_root_nesting`) **(decisión local)** | `Node` |
| Unicidad de nombre: (`ParentId`, `NormalizedName`) entre Nodos `Active` (`name_conflict`). Un Nodo en la papelera no bloquea el nombre | `Node` + índice parcial |
| Profundidad máxima `MaxNodeDepth` (128 por defecto) para acotar `NodeClosure` (`max_depth_exceeded`) **(decisión local)** | `TreePolicy` |
| Mover: el destino es `Folder` o `DeviceRoot` activo del **mismo Espacio** (entre Espacios, desde 0143, [Q38](../research/05-preguntas-resueltas.md#q38), resuelta), no es el propio Nodo ni un descendiente (`invalid_move`). **Desde E5** el destino puede estar en otro Espacio con las reglas de §12.1 | `TreePolicy` (con los ancestros del destino) |
| Mover y renombrar solo cambian `ParentId`, `Name`/`NormalizedName` y `NodeClosure`; nunca tocan Versiones ni Blobs | `INodeRepository.MoveAsync` |
| Un Nodo `Trashed` no admite hijos nuevos, Versiones nuevas, mover ni renombrar (`node_in_trash`). Se garantiza también con operaciones concurrentes mediante el protocolo de bloqueo de §6.4 | `Node` + bloqueos de fila (§6.4) |
| Las Versiones nuevas no cambian el `Name` del `File` (se conserva el de la primera subida aunque cambien mayúsculas) **(decisión local)** | `Node` |

### 2.3 Nombres y normalización

Decisión del usuario: `NormalizedName` = Unicode **NFC** + comparación **insensible a mayúsculas**, para evitar colisiones al exportar a NTFS/exFAT (ADR-0019). Se conserva el nombre original para mostrar.

- `Name`: tal como llega (sin recortar espacios), validado: 1–255 caracteres UTF-16 tras NFC; distinto de `.` y `..`; sin `/`, sin NUL ni caracteres de control (U+0000–U+001F, U+007F) (`invalid_name`). Los caracteres no válidos en NTFS (`<>:"|?*\`) se admiten: el export los codifica (ADR-0019) **(decisión local)**.
- `NormalizedName = ToUpperInvariant(Normalize(Name, NFC))`. Se usa el mapeo simple de mayúsculas invariante (equivalente a la tabla *upcase* de NTFS), no el *case folding* completo de Unicode: `straße` y `STRASSE` son nombres distintos **(decisión local)**.
- Las comparaciones y la ordenación por nombre son ordinales sobre `NormalizedName`.
- Los nombres de Espacio siguen las mismas reglas y son **únicos en la instancia** (también por el export: `<Espacio>/<árbol>`) (`space_name_taken`) **(decisión local)**.

### 2.4 Versiones y Versión actual

Decisión del usuario: es un backup, no una sincronización. Si dos Dispositivos suben versiones distintas del mismo Nodo se guardan ambas como Versiones; no hay fusión ni copias de conflicto.

- **Clave de orden** de las Versiones de un `File`: (`SourceMTime`, `UploadedAt`, `Id`). La **Versión actual** (`IsCurrent`) es la de clave mayor. Así una subida tardía de una versión más antigua (otro Dispositivo, o un Dispositivo que estuvo desconectado) no desplaza a la más reciente.
- Al añadir una Versión con clave mayor que la actual: la nueva pasa a actual y la anterior recibe `SupersededAt = ahora`. Con clave menor: la nueva nace no actual con `SupersededAt = UploadedAt`. **Desde E5**, las subidas interactivas de la PWA con «nueva Versión» siempre pasan a ser la actual: se guardan con una `SourceMTime` que les da la clave mayor (§12.6, Q89); los backups siguen esta regla sin cambios.
- **Sin cambios**: no se crea Versión (`Unchanged`) si el Blob de la Versión que llega es el de la Versión actual (aunque cambie `SourceMTime`), **ni si ya existe cualquier Versión del `File` con el mismo (`BlobHash`, `SourceMTime`)**. Así un reintento tras perder la respuesta o un manifiesto reenviado no duplica Versiones, no cuenta dos veces para la cuota ni expulsa historial real por retención **(decisión local)**.
- **Restaurar** una Versión anterior crea una Versión nueva con el mismo `BlobHash`, `SourceMTime = ahora` y `RestoredFromVersionId`; pasa a ser la actual y cuenta para la cuota **(decisión local)**. Restaurar la Versión que ya es la actual (mismo Blob) devuelve `version_already_current`.
- La Versión actual **nunca** se purga por retención. Solo desaparece cuando el `File` va a la papelera y la papelera se vacía o caduca.
- El usuario puede **borrar a mano** una Versión anterior concreta, con confirmación y auditoría. La Versión actual no se puede borrar así (`cannot_delete_current_version`).

### 2.5 Política de versionado, retención y herencia

Decisión del usuario: política por Espacio con override por carpeta heredado por su subárbol (mismo mecanismo `NodeClosure` que usará la ACL en E3). Matiza [Q7](../research/05-preguntas-resueltas.md#q7) y queda registrada en [ADR-0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md), que complementa a ADR-0004 ([Q39](../research/05-preguntas-resueltas.md#q39), resuelta).

- `VersioningPolicy(Enabled, MaxVersions?, MaxAgeDays?)`. Por defecto: `Enabled = true`, `MaxVersions = 10`, `MaxAgeDays = 90` (lo que se cumpla antes). Rangos: `MaxVersions` 1–1000, `MaxAgeDays` 1–3650; cualquiera de los dos puede ser null (sin límite por ese criterio) **(rangos y null: decisión local)**.
- **Política efectiva** de un `File`: la del ancestro más cercano (por `NodeClosure`, `Depth` ascendente desde el padre) que tenga `NodeVersioningOverride`; si no hay ninguno, la del Espacio. El override sustituye la política completa, no campo a campo **(decisión local)**.
- **Retención** (solo Versiones no actuales de `File` activos): una Versión no actual se purga si su posición entre las no actuales (orden por clave descendente) es mayor que `MaxVersions` **o** si `SupersededAt <= ahora - MaxAgeDays`. La edad se cuenta desde que dejó de ser actual (`SupersededAt`), no desde la subida (decisión del usuario en [Q40](../research/05-preguntas-resueltas.md#q40), resuelta; [ADR-0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md), aceptado).
- **Nodos en la papelera**: la retención no se les aplica. Sus Versiones se purgan al vaciar la papelera o al caducar, no antes.
- **Versionado desactivado** (`Enabled = false`): la nueva Versión **reemplaza** a la actual en la misma transacción (la fila anterior se borra, se descuenta de la cuota y su Blob queda para el GC tras la gracia). Si la Versión que llega no sería la actual (clave menor), se descarta sin guardarse (`Superseded`) **(decisión local)**. Las Versiones no actuales que ya existieran se purgan en la siguiente pasada de retención. La papelera sigue funcionando al borrar el Nodo.
- **Papelera**: `TrashDays` por Espacio (30 por defecto, 1–3650). No admite override por carpeta **(decisión local)**.
- Endurecer la política (desactivar el versionado o bajar límites) exige confirmación explícita: sin ella, la API responde `409 confirmation_required` con el número de Versiones que se purgarían en la siguiente pasada **(decisión local)**. Lo mismo vale para **mover** un subárbol bajo una carpeta cuya política efectiva es más estricta que la que tenía (§6.4).

### 2.6 Cuotas y uso

Decisión del usuario (y Q3): tamaño **lógico**; cuentan todas las Versiones y la papelera, sin descontar la deduplicación; aviso al 80 %, bloqueo al 100 %; cuotas por Espacio y por usuario; la limpieza por retención y papelera libera cuota.

- Cada `FileVersion` suma `Size` a dos contadores: `UsageCounter(Space, SpaceId)` y `UsageCounter(User, UploadedByUserId)` (el usuario propietario del principal que sube, arquitectura §5.5b).
- `Space.QuotaBytes` y `UserQuota.QuotaBytes` son opcionales (null = sin límite). Al crear un usuario, su `UserQuota` toma `DefaultUserQuotaBytes` (null por defecto). El Espacio personal nace con `QuotaBytes = null`: lo limita la cuota del usuario (decisión del usuario en [Q47](../research/05-preguntas-resueltas.md#q47), resuelta).
- **Comprobación** al crear una Versión (también al restaurar): en la misma transacción, `UsedBytes + Size <= QuotaBytes` para ambos contadores, con una actualización condicional atómica. Si no cabe: `507 quota_exceeded` indicando el ámbito (`space` o `user`) y nada se modifica.
- **Umbrales** (`WarnedThreshold` guarda el último aviso emitido para ese contador) **(decisión local)**:
  - Al cruzar el 80 % con una Versión aceptada se publica `QuotaThresholdReached(…, 80)` y `WarnedThreshold = 80`.
  - El aviso del 100 % se publica una vez, en el primero de estos momentos: una Versión aceptada deja el uso exactamente en la cuota, o se **rechaza** una Versión por `quota_exceeded`. Después, `WarnedThreshold = 100`. En el rechazo, la transacción del alta se deshace entera, así que `WarnedThreshold = 100` se guarda **en una transacción aparte**, posterior, con una actualización condicional (`WHERE WarnedThreshold IS DISTINCT FROM 100`) que garantiza un solo aviso aunque haya rechazos concurrentes; el evento se publica solo si esa actualización cambia la fila.
  - Si el uso baja por debajo del 100 % pero sigue en el 80 % o más, `WarnedThreshold = 80` (se podrá volver a avisar del 100 %); si baja del 80 %, se limpia.
- **Delta neto** en el reemplazo con el versionado desactivado **(decisión local)**:
  - Contador del **Espacio**: un solo cambio con el delta neto (`tamaño nuevo - tamaño reemplazado`). Un reemplazo del mismo tamaño o menor nunca falla por la cuota del Espacio.
  - Contadores de **usuario**: si el autor de la Versión reemplazada (`UploadedByUserId`) es el mismo usuario que sube, un solo cambio con el delta neto. Si es otro, se resta el tamaño reemplazado del contador de su autor y se suma el tamaño nuevo, comprobando la cuota, al del usuario que sube.
- Bajar una cuota por debajo del uso actual está permitido: solo bloquea Versiones nuevas.
- Las miniaturas no cuentan para la cuota.
- Liberan cuota: purga por retención, borrado manual de una Versión, reemplazo sin versionado, vaciado o caducidad de la papelera y eliminación de un Espacio.
- Un trabajo de **recálculo** compara los contadores con la suma real de `FileVersion` y corrige la deriva (auditada).
- Desde E4, la admisión cuenta también lo **reservado** por las Ejecuciones de backup en curso (§2.7).

### 2.7 Reservas de cuota (E4)

> **Ampliado por E4** (issues [0100](../../issues/04-ingesta-backup/0100-modelar-y-persistir-las-reservas-de-cuota.md), [0101](../../issues/04-ingesta-backup/0101-reservar-cuota-y-consumir-la-reserva-al-crear-versiones.md) y [0102](../../issues/04-ingesta-backup/0102-caducar-reservas-de-cuota-y-recalcular-lo-reservado.md)). Decisión del usuario para E4: al cerrar el plan de una Ejecución, Backup reserva en los contadores del Espacio y del usuario lo que hay que subir o enlazar; si no cabe entero, la Ejecución se rechaza antes de transferir nada ([backup.md §2.5](backup.md#25-reserva-de-cuota)).

```
QuotaReservation(Id, HolderKind{BackupRun}, HolderId, SpaceId, UserId, ReservedBytes, RemainingBytes,
                 State{Active|Released}, CreatedAt, ExpiresAt, ReleasedAt?,
                 ReleaseReason?{Completed|Expired|SpaceDeleted|Reconciled})
     -- único (HolderKind, HolderId): como mucho una reserva por titular (idempotencia)
     -- índice (State, ExpiresAt)
UsageCounter(…, ReservedBytes)
     -- ReservedBytes = Σ RemainingBytes de las reservas Active de ese ámbito (invariante; lo comprueba el recálculo)
```

- **Admisión** de cualquier Versión nueva sin reserva (también restaurar): `UsedBytes + ReservedBytes + delta ≤ QuotaBytes` en ambos contadores (antes, sin `ReservedBytes`). Sin cuota (`null`), siempre cabe, pero la reserva se registra igual (la cuota se puede fijar durante la Ejecución) **(decisión local)**.
- **Reservar** (`ReserveQuotaAsync`): en una transacción, bloquea la fila `Space` con `FOR SHARE` (nivel 2 de §6.4) y exige que esté `Active` (si está en `Deleting`: `SpaceDeleting`, `409 space_deleting`), para que ninguna reserva nazca sobre un Espacio cuya eliminación ya empezó y quede fantasma (revisión del PR #9, B4); después bloquea los dos contadores (nivel 5) y, si caben `bytes` en ambos, suma `ReservedBytes` e inserta la reserva (`RemainingBytes = bytes`). Si ya existe una reserva `Active` del mismo titular, la devuelve sin cambiar nada; si existe pero está `Released` (caducada o liberada), devuelve `Released` y **no** crea otra (revisión del PR #9, R8): para el titular eso significa que su Ejecución ya terminó. Si no cabe: `Insufficient` con, por ámbito, `requiredBytes`, `availableBytes = QuotaBytes − UsedBytes − ReservedBytes` y `missingBytes`.
- **Consumir** (en `CommitVersionAsync` con `QuotaReservationId` y `ReservedShareBytes`): tras bloquear los contadores, bloquea la reserva (nivel 5 bis). Si está `Active` y es del mismo Espacio y del mismo usuario que sube, `consumo = min(ReservedShareBytes, RemainingBytes)`: resta `consumo` de `RemainingBytes` y del `ReservedBytes` de ambos contadores y suma el delta real a `UsedBytes`. La parte cubierta **no se vuelve a comprobar** contra la cuota, aunque un admin la haya bajado durante la Ejecución (la reserva es una garantía: decisión del usuario en [Q80](../research/05-preguntas-resueltas.md#q80), resuelta); solo el exceso (`delta − consumo`, si es positivo) se comprueba con la regla de admisión. Si la reserva no está `Active` o no corresponde, se usa la regla normal. Para saber si corresponde, la reserva se **lee sin bloquear** primero: si es de otro Espacio o de otro usuario, ni se bloquea ni se toca (un `QuotaReservationId` ajeno nunca toma un bloqueo `FOR UPDATE` sobre la reserva de otro, revisión del PR #9, N15); solo si coincide se bloquea y se vuelve a comprobar. Con el versionado desactivado, el delta es el neto de §2.6.
- **Prorrogar** (`ExtendQuotaReservationAsync`): mueve `ExpiresAt` hacia delante (nunca hacia atrás); devuelve `QuotaReservationExtendResult`: `Extended`, `Released` (la reserva no está `Active`: no cambia nada) o `NotFound`.
- **Liberar** (`ReleaseQuotaReservationAsync`, idempotente, **por titular** (`HolderKind`, `HolderId`) y no por id, para que un titular que perdió el id tras una caída pueda liberar igualmente: revisión del PR #9, N8): bloquea los contadores y después la reserva; si está `Active`, resta `RemainingBytes` del `ReservedBytes` de ambos contadores y la marca `Released` con su motivo. Sin reserva del titular, no hace nada.
- **Caducar** (0102): `ExpireQuotaReservations` (§6.15) libera las reservas `Active` con `ExpiresAt` vencido (motivo `Expired`).
- **Contador del Espacio ausente**: liberar y caducar toleran que el `UsageCounter(Space)` ya no exista (Espacio eliminado) y descuentan igualmente el del usuario (B4).
- **Umbrales** (80 % y 100 %): solo cuentan `UsedBytes`; reservar no avisa **(decisión local)**.
- **Consultas**: `GET /api/me/storage`, `GET /api/spaces/{id}` y `GET /api/admin/users/{id}/storage` añaden `reservedBytes`.
- **Implementado en 0100** **(decisión local)**: migración `AddQuotaReservations` (columna `usage_counters.ReservedBytes`, tabla `quota_reservations` con índice único `ux_quota_reservations_holder` y checks `ck_quota_reservations_bytes`/`ck_quota_reservations_reserved`, índices `(State, ExpiresAt)` y `SpaceId`), `QuotaReservation` (`TryConsume`, `Release`, `Extend`), `IQuotaReservationRepository` con su adaptador, y la regla de admisión de `TryAddAsync`. `reservedBytes` se devuelve en la raíz de `GET /api/spaces/{id}` y también dentro de `usage`, en cada Espacio de `GET /api/me/storage` y en el total del usuario. Los umbrales siguen contando solo `UsedBytes`.
- **Implementado en 0101** **(decisión local)**: `StorageIngestion` delega en `QuotaReservationUseCases`. Reservar, prorrogar y liberar siguen el orden de §6.4 (Espacio `FOR SHARE`, contadores, reserva); un `StorageBusyException` agotado se devuelve como `Busy`. `ExtendQuotaReservationAsync` devuelve `Extended`, `Released` (reserva no `Active`, sin cambios) o `NotFound` (Gherkin de 0101, decisión del PM). Un motivo o un tipo de titular desconocidos lanzan `ArgumentException`. En `CommitVersionAsync`, `consumo = min(ReservedShareBytes, RemainingBytes)`; por ámbito (Espacio y usuario de la reserva) solo el exceso `max(delta − consumo, 0)` se comprueba como `UsedBytes + ReservedBytes (antes de restar) + exceso ≤ cuota`, lo que mantiene `Used + Reserved` invariable; el `UPDATE` hace `Used = max(0, Used + delta)` y `Reserved = max(0, Reserved − consumo)`. `Unchanged` y `Superseded` no consumen. Puertos nuevos: `ISpaceRepository.LockStateSharedAsync`, `IUsageCounterStore.LockAsync`, `AdjustReservedAsync` y `TryAddAsync(…, consumedReserved)`. Reservar y liberar no escriben auditoría (§7.2 solo documenta la caducidad).

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Storage.Application`)

```csharp
public interface ISpaceRepository
{
    Task<Space?> GetAsync(SpaceId id, CancellationToken ct);
    Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct);   // FOR NO KEY UPDATE, valores frescos; dentro de una transacción (0059)
    Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct);
    Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct);   // NodeName.NormalizedName
    Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct);   // por dueño, estado, OwnerInactive
    Task AddAsync(Space space, Node root, CancellationToken ct);  // Espacio + Nodo raíz + NodeClosure (raíz, raíz, 0)
    Task UpdateAsync(Space space, CancellationToken ct);          // concurrencia optimista por RowVersion
    Task RemoveAsync(SpaceId id, CancellationToken ct);           // solo tras purgar su contenido
}

public interface INodeRepository
{
    Task<Node?> GetAsync(NodeId id, CancellationToken ct);
    Task<Node?> FindActiveChildAsync(NodeId parentId, string normalizedName, CancellationToken ct);   // NodeName.NormalizedName
    Task<Page<NodeListItem>> ListChildrenAsync(NodeId parentId, ChildrenQuery query, CancellationToken ct); // keyset por NormalizedName
    Task<IReadOnlyList<NodeAncestor>> GetAncestorsAsync(NodeId id, CancellationToken ct);  // Depth ascendente, incluye el propio
    // Altura del subárbol (profundidad del descendiente más hondo, 0 si es una hoja) y si contiene un DeviceRoot. Añadido en 0053.
    Task<SubtreeStats> GetSubtreeStatsAsync(NodeId root, CancellationToken ct);   // SubtreeStats(int Height, bool HasDeviceRoot)
    Task<SubtreeTransfer> GetSubtreeTransferAsync(NodeId root, CancellationToken ct);   // SubtreeTransfer(int Nodes, long Bytes, int TrashedNodes, bool PurgeInProgress) (0143)
    Task<bool> IsInSubtreeAsync(NodeId node, IReadOnlyCollection<NodeId> roots, CancellationToken ct);
    Task AddAsync(Node node, CancellationToken ct);               // inserta NodeClosure a partir de la del padre
    Task MoveAsync(NodeId id, NodeId newParentId, NodeName name, CancellationToken ct);   // reescribe NodeClosure del subárbol
    Task RenameAsync(NodeId id, NodeName name, CancellationToken ct);
    Task LockTreeAsync(SpaceId space, CancellationToken ct);      // bloqueo consultivo por Espacio: mover, papelera, restaurar, purgar
    // Protocolo de §6.4: FOR SHARE sobre el padre y comprobación de que sigue Active. Devuelve null si no existe.
    Task<Node?> LockParentForInsertAsync(NodeId parentId, CancellationToken ct);
    Task<Node?> LockForUpdateAsync(NodeId id, CancellationToken ct);       // FOR NO KEY UPDATE de una fila (File en alta de Versión)
    Task LockSubtreeForUpdateAsync(NodeId root, CancellationToken ct);     // FOR UPDATE de todo el subárbol, en orden de Id
    // Bloquea varios Nodos en orden ascendente de Id con su modo (FOR SHARE / FOR UPDATE): orden global de §6.4.
    Task<IReadOnlyList<Node>> LockNodesInOrderAsync(IReadOnlyList<NodeLockRequest> requests, CancellationToken ct);
    Task<int> TrashSubtreeAsync(NodeId root, PrincipalRef by, DateTimeOffset at, CancellationToken ct);
    Task<int> RestoreSubtreeAsync(NodeId trashRoot, NodeId parentId, NodeName name, CancellationToken ct);
    Task<Page<TrashEntry>> ListTrashAsync(SpaceId space, TrashQuery query, CancellationToken ct);
    // Ruta original (nombres bajo la raíz del Espacio) y tamaño (suma de las Versiones del subárbol) de varias raíces de papelera, en tres sentencias sea cual sea su número (0061; sin N+1). El tamaño de una raíz incluye el de las raíces de papelera anidadas bajo ella, que además aparecen como entradas propias
    Task<IReadOnlyDictionary<NodeId, TrashEntryDetails>> DescribeTrashRootsAsync(IReadOnlyCollection<NodeId> roots, CancellationToken ct);
    Task<IReadOnlyList<NodeId>> ListExpiredTrashRootsAsync(DateTimeOffset now, int batch, CancellationToken ct);
    // Borra un lote de Nodos del subárbol de la raíz de papelera (incluidas las raíces de papelera anidadas en él),
    // sus Versiones y su NodeClosure, de las hojas hacia la raíz; devuelve los bytes liberados por contador.
    Task<PurgeResult> PurgeTrashedSubtreeAsync(NodeId trashRoot, int batch, CancellationToken ct);
    Task<Node?> FindDeviceRootAsync(SpaceId space, DeviceId device, CancellationToken ct);
    Task<IReadOnlyList<NodeId>> ListDeviceRootIdsAsync(DeviceId device, CancellationToken ct);
}

public interface IFileVersionRepository
{
    Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct);
    Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct);
    Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct); // una sola consulta; sin entrada para quien no tiene Versión actual
    Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct);
    Task AddAsync(FileVersion version, CancellationToken ct);
    Task UpdateAsync(FileVersion version, CancellationToken ct);
    Task DeleteAsync(FileVersionId id, CancellationToken ct);
    // Implementado en 0060. Una página de a lo sumo `batch` Versiones no actuales de File activos que la política efectiva manda purgar, ordenadas por
    // File y Versión, de los File posteriores a `afterFile` (null: desde el principio). Es una pista sin bloqueos: quien purga bloquea los File y decide otra vez con RetentionEvaluator.
    Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct);
    // Implementado en 0060. DELETE ... WHERE Id: true solo si esta llamada borró la fila (N5 de §6.14: se descuenta solo lo realmente borrado).
    Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct);
    // Implementado en 0053 (lo reutiliza 0059). Cuenta en SQL (ROW_NUMBER por File, mismo resultado que RetentionEvaluator) las Versiones no
    // actuales que `policy` purgaría entre los File activos del subárbol que no cuelgan de un override situado por debajo de la raíz
    // (el override de la propia raíz no excluye nada; el llamador decide qué hacer con él). Los File en la papelera no cuentan.
    Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct);
}

public interface INodeVersioningOverrideRepository
{
    Task<NodeVersioningOverride?> GetAsync(NodeId node, CancellationToken ct);
    Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct);   // ancestro más cercano con override
    Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct);   // idem, con el Nodo de origen (0059)
    Task SetAsync(NodeVersioningOverride value, CancellationToken ct);
    Task RemoveAsync(NodeId node, CancellationToken ct);
}

public interface IBlobIndex
{
    Task<BlobRecord?> GetAsync(BlobHash hash, CancellationToken ct);
    // ANTES del PUT al motor, con la fila bloqueada: sin fila => inserta Pending (Reserved); Pending => renueva ReservedAt
    // (Reserved); Present => AlreadyPresent y limpia OrphanedAt (no hace falta PUT); Deleting => Unavailable.
    Task<BlobReservation> ReserveAsync(BlobHash hash, long size, DateTimeOffset at, CancellationToken ct);
    // DESPUÉS del PUT, con la fila bloqueada: Pending => Present (Confirmed); Present => Confirmed; limpia OrphanedAt;
    // sin fila o Deleting => Unavailable (nunca inserta una fila nueva).
    Task<BlobConfirmation> ConfirmAsync(BlobHash hash, DateTimeOffset at, CancellationToken ct, long? verifiedSize = null); // verifiedSize: tamaño del contenido verificado contra el hash; se escribe
    Task<BlobRecord?> LockAsync(BlobHash hash, CancellationToken ct);       // SELECT … FOR UPDATE en la unidad de trabajo
    Task<IReadOnlyList<BlobRecord>> LockManyAsync(IReadOnlyCollection<BlobHash> hashes, CancellationToken ct); // en orden de hash
    Task AddReferenceAsync(BlobHash hash, CancellationToken ct);            // RefCount++ y OrphanedAt = null
    Task RemoveReferenceAsync(BlobHash hash, CancellationToken ct);         // RefCount-- (el GC no se fía de él)
    Task<long> CountReferencesAsync(BlobHash hash, CancellationToken ct);   // (0063) recalculado en SQL: FileVersion (+ Thumbnail.ThumbBlobHash en 0066); única fuente del recuento
    // (0063) Un lote del mark: bloquea las filas Present del lote en orden de hash, recalcula, marca/desmarca y corrige RefCount (drift).
    Task<MarkBatch> MarkAsync(BlobHash? after, int batchSize, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null);
    IAsyncEnumerable<BlobHash> ListSweepCandidatesAsync(DateTimeOffset orphanedBefore, CancellationToken ct); // (0063)
    // (0063) Bajo bloqueo de la fila: vuelve a contar, y solo pasa a Deleting si sigue marcado, sin referencias y sin retención.
    Task<bool> TryBeginDeleteAsync(BlobHash hash, DateTimeOffset orphanedBefore, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null);
    Task CompleteDeleteAsync(BlobHash hash, CancellationToken ct);          // (0063) borra la fila Deleting (y sus miniaturas desde 0066)
    // (0063) Filas Deleting con DeletingSince <= límite (proceso caído entre la marca y CompleteDeleteAsync), vengan de donde vengan.
    IAsyncEnumerable<BlobHash> ListStalledDeletionsAsync(DateTimeOffset deletingBefore, CancellationToken ct);
    IAsyncEnumerable<BlobHash> ListAbandonedReservationsAsync(DateTimeOffset reservedBefore, CancellationToken ct); // (0063)
    // (0063) Reservas Pending abandonadas (ReservedAt <= límite) => Deleting, bajo bloqueo; nunca hay referencias a un Pending.
    Task<bool> TryBeginDeleteAbandonedAsync(BlobHash hash, DateTimeOffset reservedBefore, DateTimeOffset now, CancellationToken ct);
    // (0063) Objetos del motor sin fila: se anotan (nunca si hay fila, aunque sea Pending) y se reclaman pasada la gracia (§6.4: primero la fila, luego se retira la nota).
    Task<int> RecordStraysAsync(IReadOnlyCollection<BlobHash> hashes, DateTimeOffset now, CancellationToken ct);
    IAsyncEnumerable<BlobHash> ListStrayCandidatesAsync(DateTimeOffset seenBefore, CancellationToken ct);
    Task<bool> TryClaimStrayAsync(BlobHash hash, DateTimeOffset seenBefore, DateTimeOffset now, CancellationToken ct);
}

public interface IUsageCounterStore
{
    Task<UsageSnapshot> GetAsync(UsageScope scope, CancellationToken ct);
    // Atómico: suma si (quota es null o UsedBytes + delta <= quota). Devuelve antes/después o Exceeded.
    Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, CancellationToken ct);
    Task<UsageChange> SubtractAsync(UsageScope scope, long delta, CancellationToken ct);
    // Guarda WarnedThreshold (80|100|null) con UPDATE condicional (WHERE WarnedThreshold IS DISTINCT FROM @t) y devuelve true solo si cambió la fila: el evento de §2.6 se publica solo entonces. (0045: antes DateTimeOffset? at, incoherente con la columna.)
    Task<bool> SetWarnedAsync(UsageScope scope, int? threshold, CancellationToken ct);
    Task<long> RecomputeAsync(UsageScope scope, CancellationToken ct);      // desde FileVersion; devuelve la deriva corregida
    // E4 (0100–0102): TryAddAsync cuenta ReservedBytes en la admisión; RecomputeAsync recalcula también ReservedBytes
    // desde las reservas Active (§2.7).
}

// E4 (0100): reservas de cuota (§2.7). Siempre después de bloquear los contadores (nivel 5 bis de §6.4).
public interface IQuotaReservationRepository
{
    Task<QuotaReservation?> FindByHolderAsync(ReservationHolder holder, CancellationToken ct);
    Task<QuotaReservation?> LockAsync(QuotaReservationId id, CancellationToken ct);         // FOR UPDATE
    Task AddAsync(QuotaReservation reservation, CancellationToken ct);
    Task UpdateAsync(QuotaReservation reservation, CancellationToken ct);
    IAsyncEnumerable<QuotaReservation> ListExpiredAsync(DateTimeOffset now, CancellationToken ct);
    IAsyncEnumerable<QuotaReservation> ListActiveAsync(ReservationHolderKind kind, DateTimeOffset createdBefore, CancellationToken ct);
    IAsyncEnumerable<QuotaReservation> ListActiveBySpaceAsync(SpaceId space, CancellationToken ct);
    Task<QuotaReservation?> GetAsync(QuotaReservationId id, CancellationToken ct);           // lectura sin bloqueo (N15)
    Task<long> SumActiveAsync(UsageScope scope, CancellationToken ct);
}

public interface IUserQuotaRepository
{
    Task<UserQuota?> GetAsync(UserId user, CancellationToken ct);
    Task<UserQuota?> GetForUpdateAsync(UserId user, CancellationToken ct);  // como GetAsync, serializado con los demás escritores del usuario (bloqueo asesor de transacción; también si la fila no existe) hasta el final de la unidad de trabajo
    Task SetAsync(UserQuota quota, CancellationToken ct);
    Task RemoveAsync(UserId user, CancellationToken ct);
}

public interface IThumbnailRepository
{
    Task<bool> EnqueueAsync(BlobHash source, DateTimeOffset now, CancellationToken ct);   // idempotente; solo si el Blob está Present; true si creó la tarea
    // Una sentencia corta, sin transacción abierta después: toma la siguiente tarea vencida (Pending con NextAttemptAt cumplido, o Processing con el
    // arrendamiento caducado) con FOR UPDATE SKIP LOCKED, la pasa a Processing, LeasedUntil = now + lease, Attempts + 1. Null si no hay.
    Task<ThumbnailTask?> ClaimNextAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct);
    // Dentro de la unidad de trabajo y con los Blobs ya bloqueados (§6.4): si el arrendamiento sigue siendo del titular, sustituye las miniaturas y deja la tarea Ready. False (sin escribir) si lo perdió.
    Task<bool> CompleteAsync(BlobHash source, DateTimeOffset lease, IReadOnlyList<Thumbnail> thumbnails, DateTimeOffset now, CancellationToken ct);
    // Termina el intento sin miniaturas: Pending (reintento en nextAttemptAt), Failed o Unsupported. refundAttempt: el intento no cuenta (apagado), Attempts - 1. False si perdió el arrendamiento.
    Task<bool> ReleaseAsync(BlobHash source, DateTimeOffset lease, ThumbnailStatus status, DateTimeOffset? nextAttemptAt, string? error, DateTimeOffset now, CancellationToken ct, bool refundAttempt = false);
    // Borra la tarea del titular del arrendamiento: su origen ya no está Present, no hay nada que hacer. False si perdió el arrendamiento.
    Task<bool> DiscardAsync(BlobHash source, DateTimeOffset lease, CancellationToken ct);
    Task<ThumbnailTask?> GetTaskAsync(BlobHash source, CancellationToken ct);
    Task<Thumbnail?> GetAsync(BlobHash source, ThumbnailSize size, CancellationToken ct);
}

public interface IThumbnailGenerator
{
    ImageFormat? Probe(ReadOnlySpan<byte> header);        // JPEG, PNG, WebP, HEIC (si está activado) o null
    // `source` seekable. Una decodificación produce S y M (spike S6). Los adaptadores no lanzan por una imagen mala: devuelven Failed.
    Task<ThumbnailResult> GenerateAsync(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct);
    // ThumbnailSpec: lados de S y M, MaxSourcePixels y calidad; ThumbnailResult: Ok(lista de GeneratedThumbnail) | Unsupported | Failed(motivo, Permanent)
}

public interface IStorageUnitOfWork
{
    // Una transacción de PostgreSQL. Si falla con 40P01 (interbloqueo) o 40001 (serialización), deshace y vuelve a
    // ejecutar `work` entero, hasta 3 intentos (2 esperas, exponenciales con jitter: ≈50 y ≈200 ms). Cada intento usa
    // un DbContext nuevo (o ChangeTracker.Clear()) para no arrastrar entidades del intento fallido. Si se agotan,
    // lanza StorageBusyException (API: 503 storage_busy con Retry-After; fachadas: resultado Busy reintentable).
    // `work` no debe tener efectos fuera de la transacción (eventos, auditoría e IBlobStore van fuera, tras el commit).
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public interface IMaintenanceLock
{
    // pg_advisory_lock de sesión en una CONEXIÓN DEDICADA, abierta fuera del pool y mantenida mientras dura el trabajo:
    // el reinicio de conexiones del pool (DISCARD ALL) liberaría el bloqueo. null si ya corre.
    Task<IAsyncDisposable?> TryAcquireAsync(MaintenanceKind kind, CancellationToken ct);
}

public interface IStorageSettings { StorageSettingsSnapshot Current { get; } }            // ver §8
public interface IStorageEventPublisher { Task PublishAsync(IStorageEvent @event, CancellationToken ct); }
```

Además: `TimeProvider` para el reloj.

### 3.2 `IBlobStore` (ADR-0005)

Firma exacta de ADR-0005, definida en `DeviceCloud.Storage.Application` por el spike S1 (issue 0001); E2 no la cambia:

```csharp
interface IBlobStore {
  Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct);
  Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct);
  Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct);
  Task DeleteAsync(BlobHash hash, CancellationToken ct);
  IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct); // para auditoría/GC
}
```

- Clave física `blobs/{hash[0..2]}/{hash[2..4]}/{hash}`; un único contenedor del motor S3, `devicecloud-blobs` (arquitectura §3; `S3.Bucket` en la configuración), que no es un Espacio ni lo ve el usuario.
- Semántica de "no encontrado" y de borrado idempotente: la propuesta P1/P2 del issue 0001 (`BlobNotFoundException` en `OpenReadAsync`, `DeleteAsync` idempotente, `ListAsync` sin paginación), que se mantiene hasta que S1 concluya (decisión del usuario en [Q46](../research/05-preguntas-resueltas.md#q46), resuelta con esa condición). Si S1 cambia el puerto, se registra en un ADR nuevo que complemente a ADR-0005 y se ajustan 0046, 0057 y 0063.
- `PutAsync` es idempotente por hash: volver a subir el mismo contenido no es un error.
- Tipos implementados por S1 (issue 0001) (`ByteRange` y `BlobNotFoundException` en `DeviceCloud.Storage.Application`): `BlobHash` (en `DeviceCloud.Storage.Domain`, por decisión del usuario: el issue 0042 necesita un `BlobHash` validado en el dominio; SHA-256 en 64 hexadecimales en minúsculas, `ToObjectKey()` da la clave física), `ByteRange(Offset, Length)` (un rango que pasa del final se recorta al final) y `BlobNotFoundException`. Adaptadores: `FileSystemBlobStore` (referencia) y `S3BlobStore` (perfiles `SeaweedFs` y `RustFs`; `EnsureBucketAsync` es del adaptador, no del puerto). La suite de contrato está en `tests/Contracts` (`IBlobStoreContractTests`).
- **Rangos** (`OpenReadAsync` con `ByteRange`), idénticos en todos los adaptadores y fijados en la suite de contrato: el final se calcula con saturación (`Length = long.MaxValue` significa «hasta el final» y nunca desborda); un rango que pasa del final se recorta; con `Offset >= tamaño` (incluido un Blob de 0 bytes) el resultado es un **flujo vacío**, no una excepción. En S3 la respuesta `416 InvalidRange` se captura y se devuelve `Stream.Null`; ninguna excepción del SDK sale por el puerto en estos casos.
- **Contenedor S3 inexistente o mal configurado** no es «Blob no encontrado»: `OpenReadAsync` solo mapea `NoSuchKey` a `BlobNotFoundException`; un `NoSuchBucket`, o un `404` de `HEAD` (`ExistsAsync`, sin cuerpo) cuando el contenedor no existe (se comprueba una vez y se cachea), lanza `BlobStoreConfigurationException` (del adaptador S3).
- `PutAsync` con un flujo más corto que `size` lanza y no deja el Blob (`ExistsAsync == false`), sea de un solo `PutObject` (≤ 8 MiB) o multiparte (se aborta).
- Las miniaturas se guardan como Blobs en el mismo almacén (CAS), referenciadas por `Thumbnail.ThumbBlobHash`.

### 3.3 Fachadas públicas (`DeviceCloud.Storage.Contracts`)

Según la decisión del usuario en [Q8](../research/05-preguntas-resueltas.md#q8) (resuelta): DTOs, fachadas que otros módulos pueden inyectar y eventos (§7). Sin entidades ni puertos de salida.

```csharp
// Para Ingest y Backup (E4): manifiestos, tus y DeleteMode = propagate.
public interface IStorageIngestion
{
    Task<bool> IsBlobAvailableAsync(string sha256, CancellationToken ct);       // Blob Present; desde E4 el "link" usa IsBlobLinkableAsync (prueba de posesión)
    Task<BlobStoreResult> StoreBlobAsync(string sha256, Stream content, long size, CancellationToken ct); // Stored | AlreadyPresent | Unavailable | Busy (reintentables) | HashMismatch (el contenido no es el SHA-256 declarado; no reintentable); reserva, PUT y confirmación (§6.5). Si el objeto ya existe en el motor, un contenido erróneo devuelve Stored sin daño: el objeto guardado es el que se verificó al guardarlo
    Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct); // Ok | NameConflict | NodeInTrash | Denied | Busy | Invalid(Code): invalid_name, max_depth_exceeded, node_not_found, parent_not_folder, space_deleting (el Espacio se está eliminando; no reintentable). Los consumidores de E4/E5 lo tratan como error por entrada (no abortan el lote)
    Task<CommitVersionResult> CommitVersionAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct);
    // CommitVersionRequest: ParentNodeId, Name, Sha256, Size, SourceMTime, DeviceId?
    // CommitVersionResult: Created(VersionId, NodeId, IsCurrent) | Unchanged | Superseded   (sin QuotaWarning: el aviso viaja solo por el evento QuotaThresholdReached, 0056)
    //                      | QuotaExceeded(Scope) | BlobUnavailable | NameConflict | NodeInTrash | Denied | Busy
    //                      | Invalid(Code): invalid_hash, invalid_size, invalid_name, node_not_found, parent_not_folder, size_mismatch, space_deleting (no reintentable)
    Task<string?> GetCurrentHashAsync(Guid parentNodeId, string name, CancellationToken ct); // implementado en 0055 por padre y nombre
    Task<TrashResult> TrashAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct); // Trashed(TrashRootId, NodeCount) | NotFound | AlreadyInTrash | RootNodeImmutable | Denied | Busy (implementado en 0061; `RootNodeImmutable` es una ampliación de 0061 a los resultados especificados: el Nodo raíz de un Espacio no se envía a la papelera)
    // Busy: se agotaron los reintentos de IStorageUnitOfWork (40P01/40001); el llamante reintenta más tarde.

    // ---- Ampliado por E4 (backup.md §12.1) ----
    // 0101: CommitVersionRequest añade QuotaReservationId? y ReservedShareBytes (consumo de la reserva, §2.7).
    Task<QuotaReservationResult> ReserveQuotaAsync(QuotaReservationRequest request, CancellationToken ct);
    // QuotaReservationRequest: HolderKind, HolderId, SpaceId, UserId, Bytes, ExpiresAt
    // QuotaReservationResult: Reserved(ReservationId) | Insufficient(IReadOnlyList<QuotaShortfall>) | Released | SpaceDeleting | Busy
    Task<QuotaReservationExtendResult> ExtendQuotaReservationAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct);
    Task<long> ReleaseQuotaReservationAsync(string holderKind, Guid holderId, string reason, CancellationToken ct);   // idempotente, por titular; devuelve los bytes liberados (0 si ya no estaba Active)
    IAsyncEnumerable<QuotaReservationInfo> ListActiveQuotaReservationsAsync(string holderKind, DateTimeOffset createdBefore, CancellationToken ct);
    // 0103: consultas y operaciones del protocolo de backup.
    // Versión actual de los File activos en rutas relativas a un Nodo base (como mucho 1000 rutas; lectura sin bloqueos).
    Task<IReadOnlyList<PathLookup>> GetCurrentFilesAsync(Guid baseNodeId, IReadOnlyList<string> relativePaths, CancellationToken ct);
    // PathLookup: Missing | File(NodeId, Sha256, Size, SourceMTime) | NotAFile(Kind)
    Task<bool> IsBlobLinkableAsync(string sha256, Guid userId, CancellationToken ct);   // Present y con alguna FileVersion de ese usuario
    Task<TrashFileResult> TrashFileUnderAsync(CurrentPrincipal principal, Guid fileNodeId, Guid ancestorNodeId, CancellationToken ct);
    // TrashFileResult: Trashed | NotFound | NotAFile | OutsideAncestor | AlreadyInTrash | Denied | Busy (comprobado bajo bloqueo)
    Task<long> CountActiveFilesUnderAsync(Guid nodeId, CancellationToken ct);
    NameValidationResult ValidateName(string name);                                       // reglas de §2.3: Ok(NormalizedName) | Invalid(reason)
}

// Implementado en 0103. Notas de semántica:
// - GetCurrentFilesAsync: más de 1000 rutas lanza ArgumentOutOfRangeException; Nodo base ausente o inactivo, ruta vacía o con segmento inválido => Missing;
//   una sola consulta (puerto interno IIngestionReads.ResolveActivePathsAsync, CTE recursiva) sin bloqueos; NotAFile.Kind es el nombre del NodeKind.
// - IsBlobLinkableAsync: Blob Present y FileVersion con ese hash subida por ese usuario (actual, anterior o en la papelera);
//   usa el índice (BlobHash, UploadedByUserId) de FileVersion (migración AddFileVersionPossessionIndex).
// - TrashFileUnderAsync: reutiliza el protocolo de TrashNode (§6.4: Tree -> Subtree, relectura bajo bloqueo; auditoría storage.node.trashed y evento NodeTrashed).
//   Autoriza "delete" antes de revelar Kind/estado (Denied audita storage.access.denied). Ancestro igual al File, inexistente o que no lo contiene => OutsideAncestor.
//   StorageBusyException/AuthorizationBusyException => Busy.
// - ValidateName: Invalid(reason) usa el código invalid_name.

// Para Authorization (E2 provisional y E3), E5, E8, E10.
public interface IStorageQueries
{
    Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct);  // SpaceId, OwnerUserId, Kind, DeviceId, State
    Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct);   // del propio Nodo a la raíz
    Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);   // 0084: nombre de cada Nodo que existe
    Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct);   // solo DeviceRoot activos
    Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct);  // Espacios propios, uso y cuota
    // Ampliaciones de E3 (aditivas, decisión local de los issues 0094 y 0079; sin autorización, las usa Authorization):
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);  // 0094: como GetAncestorIdsAsync, para muchos Nodos en una sola consulta; un Nodo inexistente no aparece en el resultado
    Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);       // 0094: como GetNodeLocationAsync, para muchos Nodos en una sola consulta (unión con el Espacio); un Nodo inexistente no aparece en el resultado
    Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct);                              // 0144: la raíz y sus descendientes (también en la papelera) por Id; cursor = último Id de la página anterior
    Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct);                       // 0079: Espacios `Active` cuyo propietario actual está en la lista (incluidos los personales); para los «Espacios asignados» dinámicos de un admin (Q53)
    Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct);                                                      // 0079: (SpaceId, OwnerUserId, Name, RootNodeId, State `Active`/`Deleting`); null si no existe; Authorization valida con él «space_not_found»/«space_deleting» y resuelve el propietario
}

// Para Backup (E4): DeviceRoot bajo el destino indicado al crear un Job.
public interface IDeviceRootProvisioning
{
    Task<DeviceRootResult> EnsureDeviceRootAsync(CurrentPrincipal principal, Guid deviceId, Guid parentNodeId, CancellationToken ct);
}

// Punto de extensión del GC para E10/E11 (retenciones de Blobs pendientes de réplica o export). Q45 (resuelta):
// E2 lo define sin implementaciones; E10/E11 lo implementan si necesitan retener Blobs.
public interface IBlobHoldProvider
{
    Task<bool> IsHeldAsync(string sha256, CancellationToken ct);
}

// Manejadores de eventos de Storage (mecanismo decidido en Q36).
public interface IStorageEventHandler<in TEvent> where TEvent : IStorageEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
```

**Implementado en 0049.** Los cuatro primeros métodos de `IStorageQueries` ya existen en `DeviceCloud.Storage.Contracts`, con `NodeLocation(SpaceId, OwnerUserId, Kind, DeviceId?, State)` y los enums `StorageNodeKind` (`Folder`, `File`, `DeviceRoot`) y `StorageNodeState` (`Active`, `Trashed`), que reflejan los del dominio porque Contracts no puede referenciarlo. `GetNodeLocationAsync` devuelve `null` si el Nodo no existe; `GetAncestorIdsAsync` devuelve el propio Nodo primero (profundidad ascendente) y una lista vacía si no existe (la variante `GetAncestorIdsManyAsync` del issue 0094 es una sola orden con `SET LOCAL jit = off`: el planificador sobrestima el coste y la compilación JIT costaba ~70 de ~90 ms para 500 Nodos de profundidad 120); `IsInSubtreeAsync` es cierto si el Nodo es una de las raíces o cuelga de ellas; `ListDeviceRootIdsAsync` solo devuelve DeviceRoot activos. Las lecturas van sin bloqueos sobre `NodeClosure` (`StorageQueries`, en `Storage.Infrastructure`). `GetUserStorageSummaryAsync` y las ampliaciones de E3 llegan con sus issues. Las constantes de auditoría y de error de autorización (`StorageAuditActions`, `StorageAuthorizationErrorCodes`) están también en `Storage.Contracts`; `StorageAdministrationPolicy` (operaciones globales: Espacios y usuarios gestionables, §5.1) y `NodeAccessGuard` (traduce una `AuthorizationDecision` a `403 node_action_denied` y a la auditoría `storage.access.denied` / `storage.superadmin.access`) están en `Storage.Application/Authorization` para que los casos de uso de 0050 en adelante los reutilicen.

`CurrentPrincipal` es el de `Identity.Contracts` (identity.md §3.4). Los hashes viajan como `string` hexadecimal en minúsculas en las fachadas; `BlobHash` es un objeto de valor interno de Storage **(decisión local)**.

### 3.4 Puertos y fachadas de otros módulos que usa Storage

| Fachada | Módulo (`Contracts`) | Uso en Storage | Quién la crea |
|---|---|---|---|
| `IAuditLog` | Audit | Auditoría de §7.2 | E1 (0020) |
| `CurrentPrincipal` | Identity | Principal de cada caso de uso | E1 (0022) |
| `IIdentityQueries` | Identity | Rol y estado de usuarios, nombre y propietario de Dispositivos, listado para la reconciliación | Esta épica (0048); prevista en identity.md §3.4 sin issue |
| `IIdentityEventHandler<T>` + `UserCreated`, `UserDeactivated`, `UserReactivated`, `DeviceLinked` | Identity | Espacio personal, `DeviceRoot`, dueño inactivo | Mecanismo y `UserCreated`: esta épica (0048). Resto de eventos: E1 (0028, 0033) |
| `IAuthorizationService` | Authorization | `Can(principal, acción, Nodo)` | Esta épica (0049), con implementación provisional hasta E3 |

```csharp
// DeviceCloud.Authorization.Contracts (0049)
public interface IAuthorizationService
{
    Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct);
    // action ∈ catálogo de ADR-0007; AuthorizationDecision = Allowed(bool AuditAsSuperadmin) | Denied(reason)
    // AuditAsSuperadmin: true solo con Basis = Superadmin (Sesión Pwa, ADR-0025)
}
```

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Storage.Infrastructure` | `ISpaceRepository`, `INodeRepository`, `IFileVersionRepository`, `INodeVersioningOverrideRepository`, `IBlobIndex`, `IUsageCounterStore`, `IUserQuotaRepository`, `IQuotaReservationRepository`, `IThumbnailRepository`, `IStorageUnitOfWork`, `IMaintenanceLock` | `StorageDbContext`, esquema `storage`, migraciones del módulo. `NodeClosure` y operaciones atómicas con SQL explícito donde EF Core no llega |
| **FileSystem** | `DeviceCloud.Adapters.BlobStore.FileSystem` | `IBlobStore` | Nace mínimo en 0001; endurecido en 0046: escritura en temporal `{hash}.{guid}.tmp` del mismo directorio + `fsync` del fichero + renombrado atómico + `fsync` del directorio (Linux/macOS; no-op en Windows). **La raíz es de un solo proceso.** Al arrancar comprueba de forma síncrona que la raíz es un directorio escribible (`BlobStoreRootException`, que nombra la ruta; el Host sale con `Device Cloud cannot start: …` y código 1) y, en segundo plano, borra los `.tmp` (y las sondas `.write-check-*.tmp`) con más de 1 h de antigüedad; los errores de esa limpieza se registran y no paran el Host. Los temporales nunca se ven ni se listan. El Host lo registra en `BlobStoreHostExtensions` (solo con `ConnectionStrings:DeviceCloud`) según `Storage:BlobStore:Provider`; con `Provider=S3` registra una factoría que lanza `NotSupportedException` hasta 0047 (falla rápido). Por defecto en tests y despliegue mínimo |
| **S3** | `DeviceCloud.Adapters.BlobStore.S3` | `IBlobStore` | AWS SDK for .NET, path-style, perfiles SeaweedFS y RustFS. Esqueleto en 0001; producción en 0047, **tras la decisión de S1** (0002) |
| Generador de miniaturas | `DeviceCloud.Storage.Infrastructure` | `IThumbnailGenerator` | Decisión del usuario ([Q41](../research/05-preguntas-resueltas.md#q41), resuelta; recogida también en la [arquitectura §5.5b](../research/03-arquitectura-propuesta.md#55b-cuotas-y-miniaturas)): **SkiaSharp** (MIT) para JPEG, PNG y WebP (también codifica WebP); **Magick.NET** solo para HEIC y solo si el spike 0065 lo valida (licencia y tamaño a revisar en el spike) |
| Ajustes desde configuración | `DeviceCloud.Storage.Infrastructure` | `IStorageSettings` | `IOptionsMonitor` validado al arrancar (sección `Storage`) |
| Publicador de eventos en proceso | `DeviceCloud.Storage.Infrastructure` | `IStorageEventPublisher` | Despacho tras el commit a los `IStorageEventHandler<T>` registrados; sin outbox ([Q36](../research/05-preguntas-resueltas.md#q36), resuelta) |
| Autorización provisional | `DeviceCloud.Authorization.Application` / `Infrastructure` | `IAuthorizationService` | Reglas de §5.1; usa solo `Storage.Contracts` e `Identity.Contracts`. E3 la sustituye |
| API REST | `DeviceCloud.Api` | casos de uso | Minimal APIs bajo `/api` (§9) |
| Trabajos de mantenimiento y cola de miniaturas | `DeviceCloud.Jobs` | casos de uso | `BackgroundService` + `PeriodicTimer`, un trabajo a la vez por tipo con `IMaintenanceLock`. Sin bibliotecas de planificación nuevas **(decisión local)** |

El Host elige el adaptador de `IBlobStore` por configuración (`Storage:BlobStore:Provider = FileSystem | S3`).

## 5. Casos de uso

### 5.1 Autorización en E2 (provisional)

Las acciones son las de ADR-0007. Decisión del usuario ([Q37](../research/05-preguntas-resueltas.md#q37), resuelta): el puerto `IAuthorizationService` es el **definitivo** y, hasta que E3 traiga ACL, grupos y `AdminAssignment`, tiene una implementación **provisional** con estas reglas, en orden. E3 sustituye la implementación sin tocar a los llamantes:

1. **Token**: la acción debe estar en `ScopeActions` y el Nodo en el subárbol de algún `ScopeNodeIds` (por `NodeClosure`); si no, denegado. Después se evalúa como su usuario propietario (intersección). Un `scopeNodeId` que no existe no concede nada (la validación en la emisión la añade E3 en el issue 0088, Q24).
2. **Dispositivo** (Sesión `Device`): `share`, `admin` y `token.issue` se deniegan siempre, también dentro de su `DeviceRoot`, igual que al cliente OAuth (decisión del usuario en [Q49](../research/05-preguntas-resueltas.md#q49), resuelta). El resto se evalúa como su usuario, pero solo dentro del subárbol de sus `DeviceRoot` (E4 añadirá los destinos de sus Jobs).
3. **Cliente OAuth** (`CurrentPrincipal.SessionKind = OAuthClient`): `share`, `admin` y `token.issue` se deniegan siempre en ejecución directa ([Q26](../research/05-preguntas-resueltas.md#q26): mismo límite que los Tokens de IA). E8 añadirá la aprobación humana fuera de banda y tendrá que definir con qué principal se ejecuta la acción aprobada (Q25/Q26); el resto se evalúa como su usuario.
4. `superadmin`: permitido, y el acceso se audita si el Espacio no es suyo (ADR-0007: "siempre auditado").
5. Propietario del Espacio del Nodo: todas las acciones.
6. `admin`: todas las acciones sobre Espacios cuyo propietario es él mismo o un usuario con rol `user` (mismo criterio provisional que [Q19](../research/05-preguntas-resueltas.md#q19)).
7. En cualquier otro caso, denegado.

Las operaciones **globales** (crear Espacios, cuotas, cambiar el propietario, eliminar Espacios, reasignar los Espacios de un usuario) no dependen de un Nodo: exigen **sesión interactiva** (política `InteractiveSession` de E1) y rol global, con la regla "`superadmin` sobre todo; `admin` sobre Espacios y usuarios cuyo propietario tiene rol `user`" (`StorageAdministrationPolicy`) **(decisión local)**. Un Dispositivo, un Token o un cliente OAuth (Sesión `OAuthClient`) recibe `403 interactive_session_required`.

> **Error por tipo de Sesión** (regla D2 de la auditoría de coherencia del 2026-11-24, [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)): en todo este documento, donde una ruta exige Sesión `Pwa` y dice «si no, `403 interactive_session_required`», ese código es el de los Tokens y las Sesiones `OAuthClient`; una Sesión `Device` recibe siempre `403 session_kind_not_allowed`, como en la API cerrada de §13.1.

**Riesgo aceptado hasta E3** (Q37): con la regla 6, un `admin` puede leer y administrar los Espacios de cualquier usuario `user`, y ese acceso **no se audita** (solo se audita el del `superadmin` en Espacios ajenos). E3 lo restringe con `AdminAssignment` y la auditoría completa.

Un permiso denegado responde `403 node_action_denied` (o `space_not_manageable` / `user_not_manageable` en las operaciones globales) y se audita `storage.access.denied`. Los casos de uso comprueban los permisos aunque el endpoint tenga política (defensa en profundidad).

> **Sustituido por E3** ([authorization.md](authorization.md)): el issue 0077 reemplaza la implementación provisional por la ACL heredable sin cambiar el contrato ni a los llamantes (desaparece la regla 6 y con ella el riesgo aceptado); 0078 fija los filtros de Tokens, Dispositivos y clientes OAuth; 0077 y 0078 hacen que la regla 4 pase a valer solo en Sesiones `Pwa` del superadmin ([Q70](../research/05-preguntas-resueltas.md#q70), [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)); 0081 y 0082 cambian `StorageAdministrationPolicy` por `IAdministrationScope` (admin asignado; sus Espacios asignados incluyen los de sus usuarios asignados, [Q53](../research/05-preguntas-resueltas.md#q53)) y añaden `CreatedByUserId` a `SpaceCreated` ([authorization.md §12.2](authorization.md#122-storage-issues-0081-y-0082)).

### 5.2 Tabla de casos de uso

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `CreateSpace` | `name`, `ownerUserId`, `quotaBytes?`, `versioning?`, `trashDays?` | Espacio con su Nodo raíz | `invalid_name`, `space_name_taken`, `owner_not_found`, `owner_not_active`, `invalid_policy`, `invalid_quota`, `invalid_trash_days`, `space_not_manageable` | Sesión interactiva: `superadmin`; `admin` si el propietario es él o un `user` |
| `ListSpaces` | `ownerUserId?`, `ownerInactive?` | Espacios visibles con uso y cuota | - | Cualquier principal; se filtran por `read` sobre el Nodo raíz |
| `GetSpace` | `spaceId` | Detalle, uso, cuota, política | `space_not_found` | `read` sobre el Nodo raíz |
| `UpdateSpace` | `spaceId`, `name?`, `trashDays?` | - | `space_not_found`, `invalid_name`, `space_name_taken`, `invalid_trash_days`, `space_deleting` | `admin` sobre el Nodo raíz |
| `SetSpaceQuota` | `spaceId`, `quotaBytes?` | - | `space_not_found`, `invalid_quota`, `space_not_manageable` | Global (`StorageAdministrationPolicy`) |
| `ChangeSpaceOwner` | `spaceId`, `ownerUserId` | - | `space_not_found`, `invalid_owner`, `owner_not_found`, `owner_not_active`, `personal_space_owner_fixed`, `space_deleting`, `space_not_manageable`, `interactive_session_required`, `cannot_take_ownership`, `owner_change_requires_superadmin`, `user_not_manageable`, `space_owner_changed` (409, escritura condicional) | Global: Espacio en el ámbito (`IAdministrationScope`); un admin no se nombra ni nombra a un asignado (solo el superadmin) |
| `SetSpaceVersioning` | `spaceId`, `enabled`, `maxVersions?`, `maxAgeDays?`, `confirm?` | - | `invalid_policy`, `confirmation_required` (con `affectedVersions`) | `admin` sobre el Nodo raíz |
| `DeleteSpace` | `spaceId`, `confirmName` | - (estado `Deleting`; la purga sigue en segundo plano) | `space_not_found`, `confirmation_mismatch`, `personal_space_in_use`, `space_deleting`, `space_not_manageable` | Global (decisión del usuario en [Q48](../research/05-preguntas-resueltas.md#q48), resuelta: propuesta de 0068) |
| `EnsurePersonalSpace` | `userId` | Espacio personal (idempotente) | `owner_not_found` | Sistema (evento `UserCreated`, reconciliación) |
| `GetNode` | `nodeId` | Nodo, ruta (migas), Versión actual, política efectiva | `node_not_found` | `read`. **E5**: migas recortadas (§12.2) |
| `ListChildren` | `nodeId`, `cursor?`, `limit?` | Página de hijos activos con resumen de su Versión actual | `node_not_found`, `not_a_folder` | `read`. **E5**: solo los hijos con `read` (§12.2) |
| `CreateFolder` | `parentId`, `name` | Nodo `Folder` | `node_not_found`, `parent_not_folder`, `node_in_trash`, `invalid_name`, `name_conflict`, `max_depth_exceeded` | `write` sobre el padre |
| `MoveNode` / `RenameNode` | `nodeId`, `parentId?`, `name?`, `confirm?` | - | `node_not_found`, `invalid_name`, `name_conflict`, `invalid_move`, `parent_not_folder`, `root_node_immutable`, `device_root_nesting`, `max_depth_exceeded`, `node_in_trash`, `confirmation_required` (política más estricta en el destino, con `affectedVersions`), `concurrent_update` (el Nodo cambió de sitio durante 3 intentos). **E5** (§12.1): entre Espacios, `move_requires_superadmin`, `device_root_cross_space_move`, `move_too_large`, `purge_in_progress`, `space_deleting` y `quota_exceeded` | `move` sobre el Nodo; además `write` sobre el destino al mover. **E5** (Q87): entre Espacios, también `delete` sobre el Nodo |
| `EnsureDeviceRoot` | `deviceId`, `parentNodeId?` | `DeviceRoot` (idempotente por Espacio) | `device_not_found`, `node_not_found`, `parent_not_folder`, `device_root_nesting`, `device_root_in_trash`, `device_not_active` y `owner_not_active` (internos del manejador y la reconciliación, que los omiten; la fachada solo devuelve `device_not_active`) | Sistema (evento `DeviceLinked`); con `parentNodeId` (E4): `backup.manage` sobre el padre |
| `StoreBlob` | `sha256`, contenido, `size` | `Stored` / `AlreadyPresent` | `hash_mismatch`, `blob_unavailable` (reintentable) | Interno (llamado por Ingest tras autorizar la subida) |
| `CommitVersion` | `parentNodeId`, `name`, `sha256`, `size`, `sourceMTime`, `deviceId?` | `Created` / `Unchanged` / `Superseded` | `node_not_found`, `name_conflict` (existe un `Folder`), `node_in_trash`, `blob_unavailable`, `quota_exceeded` | `write` sobre el padre. **E5** (D5, §12.6): y `write` sobre el `File` si ya existe. **E5** (Q89, §12.6): `makeCurrent?` (solo Ingest, subidas interactivas) |
| `DownloadContent` | `nodeId`, `versionId?`, rango | flujo de bytes (`206` con rango) | `node_not_found`, `not_a_file`, `version_not_found`, `range_not_satisfiable`, `blob_missing` | `read` (actual); `history` (anterior) |
| `GetThumbnail` | `nodeId`, `size` (`s`/`m`), `versionId?` | WebP | `invalid_thumbnail_size` (400), `node_not_found`, `not_a_file`, `thumbnail_not_available` (con `status`: `pending`, `failed`, `unsupported` o `unavailable`), `304` con `If-None-Match`, `500 blob_missing` | `read` (actual); `history` (anterior) |
| `ListVersions` | `nodeId` | Versiones con autor, tamaño, fechas y `isCurrent` | `node_not_found`, `not_a_file` | `history` |
| `RestoreVersion` | `nodeId`, `versionId` | Versión nueva (actual) | `node_not_found`, `not_a_file`, `version_not_found`, `version_already_current`, `quota_exceeded`, `node_in_trash`, `blob_missing` | `restore` |
| `DeleteVersion` | `nodeId`, `versionId`, `confirm` | - | `node_not_found`, `not_a_file`, `version_not_found`, `cannot_delete_current_version`, `confirmation_required`, `node_in_trash` | `delete` y `history` **(decisión local)** |
| `GetVersioningOverride` / `SetVersioningOverride` / `RemoveVersioningOverride` | `nodeId`, política, `confirm?` | política propia y efectiva | `node_not_found`, `not_a_folder`, `invalid_policy`, `confirmation_required` | `read` (consultar); `admin` sobre el Nodo (cambiar) |
| `TrashNode` | `nodeId` | raíz de papelera y nº de Nodos | `node_not_found`, `node_in_trash`, `root_node_immutable` | `delete` |
| `ListTrash` | `spaceId`, `cursor?` | raíces de papelera con ruta original, fecha, autor, tamaño y caducidad | `space_not_found` | `read` sobre cada entrada (se filtran) |
| `RestoreFromTrash` | `nodeId`, `newName?` | - | `node_not_found`, `not_in_trash`, `not_a_trash_root`, `parent_in_trash`, `name_conflict`, `invalid_name`, `purge_in_progress`, `device_root_conflict` | `restore` sobre el Nodo y `write` sobre el padre original |
| `PurgeTrashedNode` | `nodeId`, `confirm` | - | `not_in_trash`, `not_a_trash_root`, `confirmation_required` | `delete` |
| `EmptyTrash` | `spaceId`, `confirm` | nº de raíces purgadas | `space_not_found`, `confirmation_required` | `admin` sobre el Nodo raíz **(decisión local)** |
| `GetMyStorage` | - | uso, cuota, Espacios propios | - | Cualquier principal (datos de su usuario) |
| `GetUserStorage` / `SetUserQuota` | `userId`, `quotaBytes?` | resumen / - | `user_not_found`, `invalid_quota`, `user_not_manageable` | Global |
| `ReassignUserSpaces` | `fromUserId`, `toUserId` | Espacios reasignados | `invalid_target`, `user_not_found`, `user_not_deactivated`, `target_not_active`, `same_user`, `user_not_manageable` | Global |
| `HandleUserDeactivated` / `HandleUserReactivated` | evento | marca o limpia `OwnerInactiveSince`; al reactivar, `EnsurePersonalSpace` | - | Sistema |
| `RunRetention`, `PurgeExpiredTrash`, `CollectGarbage`, `RecomputeUsage`, `ReconcileWithIdentity`, `ProcessSpaceDeletion`, `ProcessThumbnails` | - | estadísticas (`MaintenanceRun`) | - | Sistema (trabajos programados) |
| `RunMaintenanceNow` | `kind` | id de `MaintenanceRun` | `maintenance_already_running` | Sesión interactiva de `superadmin` |

Reglas transversales:
- Los casos de uso que crean o restauran Versiones comprueban la cuota en la misma transacción (§2.6).
- Las operaciones destructivas (`DeleteVersion`, `PurgeTrashedNode`, `EmptyTrash`, `DeleteSpace`, endurecer la política) exigen confirmación explícita en la petición; MCP usará MRTR en E8.
- Un Espacio en estado `Deleting` responde `409 space_deleting` a cualquier operación salvo la consulta.

## 6. Flujos

### 6.1 Alta de un Espacio
1. Un `superadmin` (o un `admin` según §5.1) llama a `POST /api/spaces` con nombre, propietario y, opcionalmente, cuota, política y días de papelera.
2. `CreateSpace` valida el nombre (§2.3) y comprueba con `IIdentityQueries` que el propietario existe y está `Active`.
3. En una transacción: `Space` (`Kind = Shared`, política por defecto de `IStorageSettings` si no se indica), Nodo raíz, `NodeClosure(raíz, raíz, 0)` y `UsageCounter(Space)` a 0.
4. Tras el commit: evento `SpaceCreated` y auditoría `storage.space.created`.

### 6.2 Espacio personal automático
1. Identity publica `UserCreated` al crear un usuario (asistente de primer arranque y alta por Invitación).
2. El manejador de Storage llama a `EnsurePersonalSpace`: si el usuario no tiene Espacio personal, crea uno con `Kind = Personal`, `OwnerUserId` = el usuario, nombre = `UserName` (si está ocupado, `UserName-personal`, y después sufijos `-2`, `-3`…) **(decisión local)**, `QuotaBytes = null` y `UserQuota` con `DefaultUserQuotaBytes`.
3. Es idempotente (único por propietario). Si el evento se pierde, la **reconciliación** (§6.13) lo crea después, **solo para usuarios `Active` o `PendingActivation`**: nunca para usuarios `Deactivated` (cuyo Espacio personal puede haberse reasignado o eliminado a propósito, §6.11). Si un usuario desactivado se reactiva, el manejador de `UserReactivated` llama a `EnsurePersonalSpace` en ese momento (no espera a la reconciliación). La reconciliación no trabaja con una lista desfasada: antes de crear un Espacio personal vuelve a leer el estado del usuario con `IIdentityQueries.GetUserSummaryAsync`, y solo lo crea si sigue `Active` o `PendingActivation`.
4. El Espacio personal no puede cambiar de propietario ni eliminarse mientras su dueño no esté desactivado.

### 6.3 `DeviceRoot` automático
1. Identity publica `DeviceLinked(DeviceId, UserId, Platform)`.
2. El manejador llama a `EnsureDeviceRoot(deviceId)` sin destino: si el usuario (`Active`) aún no tiene Espacio personal, primero llama a `EnsurePersonalSpace`; después el `DeviceRoot` se crea bajo el **Nodo raíz del Espacio personal** del usuario, con el nombre del Dispositivo (sufijo ` (2)`, ` (3)`… si colisiona) (decisión del usuario en [Q44](../research/05-preguntas-resueltas.md#q44), resuelta; el sufijo es decisión local). El usuario puede **moverlo después dentro del mismo Espacio** con `MoveNode` (§6.4; entre Espacios, `409 device_root_cross_space_move`); movido, sigue siendo el `DeviceRoot` de ese Dispositivo en ese Espacio: `EnsureDeviceRoot` y la reconciliación lo buscan por (Espacio, Dispositivo) con `FindDeviceRootAsync`, no por ruta, y no crean otro.
3. E4, al crear un Job con un destino, llama a `IDeviceRootProvisioning.EnsureDeviceRootAsync(principal, deviceId, parentNodeId)`: crea (o devuelve) el `DeviceRoot` de ese Dispositivo en el Espacio del destino, bajo ese padre. Como mucho un `DeviceRoot` activo por (Espacio, Dispositivo).
4. **`DeviceRoot` en la papelera** **(decisión local)**: un `DeviceRoot` en la papelera (no purgado) sigue contando como "el `DeviceRoot` de ese Dispositivo en ese Espacio". La reconciliación no crea otro para un Dispositivo que tenga alguno, activo o en la papelera. `EnsureDeviceRoot` en un Espacio donde el del Dispositivo está en la papelera responde `409 device_root_in_trash` (hay que restaurarlo o purgarlo antes). Si, aun así, al restaurar existe otro `DeviceRoot` activo del mismo Dispositivo en el Espacio, la restauración responde `409 device_root_conflict` y no cambia nada.
5. Renombrar o revocar el Dispositivo no cambia ni borra su `DeviceRoot` **(decisión local)**. **Revincular** un Dispositivo en `relink_required` reutiliza el mismo `Device` y su `DeviceId` (decisión del usuario en [Q34](../research/05-preguntas-resueltas.md#q34), resuelta; identity.md §6.6): Identity no publica `DeviceLinked`, Storage no crea nada y el Dispositivo sigue escribiendo en el mismo `DeviceRoot` (esté donde esté tras moverlo, Q44). Por eso la revinculación nunca produce un segundo `DeviceRoot` ni `409 device_root_conflict`, que queda como comprobación defensiva de `RestoreFromTrash` (ningún flujo especificado crea dos `DeviceRoot` activos del mismo Dispositivo en un Espacio). Vincular con un código normal crea otro `Device` (un equipo distinto) y, por tanto, otro `DeviceRoot`.

**Implementado en 0054.** `DeviceRoots` (`Storage.Application/Devices`) implementa `EnsureDeviceRoot`, `DeviceLinkedHandler` y la reconciliación; `DeviceRootProvisioning` es la fachada `IDeviceRootProvisioning` (`Storage.Contracts`, con `DeviceRootResult`: `Ok`, `Denied`, `Busy`, `Invalid(code)`). Para ver un `DeviceRoot` en la papelera se añade el puerto `IDeviceRootRepository` (`FindAnyAsync`, `ListDevicesWithDeviceRootAsync`), porque `FindDeviceRootAsync` solo devuelve los activos. Códigos añadidos: `device_not_active` y `owner_not_active` (el manejador y la reconciliación los omiten). El nombre del Dispositivo se sanea para ser un nombre de Nodo válido (`/` pasa a `-`; si sigue siendo inválido, `Dispositivo`). Un Dispositivo ajeno en la fachada responde `Denied` y audita `storage.access.denied` (`operation=ensure_device_root`). La reconciliación corre al arrancar tras la de Espacios personales; la planificación periódica es 0060.

Decisiones de 0054 que no estaban en la especificación: (1) la fachada valida el padre **antes** de buscar el `DeviceRoot` existente (`node_not_found`, `node_in_trash`, `parent_not_folder`); `device_root_nesting` solo se comprueba al crear (con un `DeviceRoot` ya existente y un destino válido, aunque sea un `DeviceRoot`, devuelve el existente) (decisión del PM). (2) La auditoría `storage.device_root.created` usa el principal Sistema, con el detalle `requestedBy` cuando viene de la fachada. (3) Además de `DeviceRootCreated` se publica `NodeCreated(..., "deviceroot")`. (4) Ante `device_root_conflict` (índice único) se lee el ganador y se devuelve con `Created=false`. (5) El sufijo ` (n)` se prueba hasta 1000 intentos. (6) El insert duplica el protocolo de `CreateChildFolderAsync` (deuda: extraer un `InsertChildAsync` común cuando nadie más edite `NodeUseCases`). (7) Un Dispositivo inexistente o ajeno en la fachada es `Denied` (auditado, sin distinguirlos); uno revocado es `Invalid(device_not_active)`. (8) La reconciliación captura el fallo de cada Dispositivo, lo audita con resultado `Failed` y sigue. (9) La revinculación se prueba tanto llegando a `relink_required` por reutilización del refresh token como por `force-relink`.

### 6.4 Crear, mover y renombrar Nodos

**Protocolo de bloqueo** **(decisión local)**. Garantiza que ningún Nodo activo quede bajo un padre en la papelera aunque las operaciones se crucen (p. ej. una Ejecución de backup que sube mientras se borra la carpeta, o `DeleteMode = propagate` de E4):
- **Operaciones que cuelgan algo de un padre** (crear carpeta, `EnsureFolderPathAsync`, `CommitVersion`, `EnsureDeviceRoot`, destino de mover, padre de restaurar): `LockParentForInsertAsync` toma `FOR SHARE` sobre la fila del padre y vuelve a comprobar, **bajo el bloqueo**, que sigue `Active`; si no, `node_in_trash`. El bloqueo dura hasta el commit.
- **Operaciones sobre subárboles** (enviar a la papelera, restaurar, purgar, mover el origen, eliminar un Espacio): `LockTreeAsync(spaceId)` y después `LockSubtreeForUpdateAsync(raíz)` (`FOR NO KEY UPDATE`, o `FOR UPDATE` en la purga, de todas las filas del subárbol, en orden de `Id`, repetido hasta que no aparezcan Nodos nuevos; véase la nota de 0053 más abajo). El orden de `Id` por sí solo **no** evita los interbloqueos: hace falta que **todas** las operaciones respeten el orden global y el reintento que siguen. **Después** de obtener los bloqueos, el cambio de estado se hace con una sentencia nueva que relee `NodeClosure`, de modo que incluye cualquier hijo confirmado mientras se esperaba el bloqueo.
- Resultado: si la papelera gana, la operación que cuelga algo espera al `FOR SHARE`, encuentra el padre `Trashed` y falla con `node_in_trash`; si gana la inserción, la papelera espera y su sentencia posterior marca también el hijo nuevo. Lo mismo para mover a una carpeta que se está enviando a la papelera.
- La purga marca primero la raíz con `PurgeStartedAt` (en la misma transacción que su primer lote); `RestoreFromTrash` sobre una raíz con `PurgeStartedAt` responde `409 purge_in_progress`.
- **Lotes de purga**: el primer lote bloquea el subárbol entero (`LockSubtreeForUpdateAsync`). Los siguientes solo bloquean la raíz de papelera y las filas del propio lote (en orden de `Id`). Esto es seguro porque, con `PurgeStartedAt` puesto y todo el subárbol `Trashed`, ninguna operación puede colgar algo de él ni restaurarlo. Así el coste total es O(n) y no O(n²/lote) **(decisión local)**.

**Orden global de adquisición de bloqueos** **(decisión local)**. Todas las transacciones de Storage adquieren los bloqueos en este orden, sin volver atrás:
0. Solo el alta de Versión con clave de idempotencia (§6.5): bloqueo consultivo de la clave (`pg_advisory_xact_lock`), antes que cualquier otro. Ninguna otra operación lo toma, así que no puede cerrar un ciclo.
1. Bloqueo consultivo del Espacio (`LockTreeAsync`), solo en operaciones sobre subárboles.
2. Filas de **`Space`** (comprobación de estado bajo bloqueo, cambios de propietario, cuota o política, eliminación), en orden de `Id`.
3. **Nodos**, siempre en orden ascendente de `Id` y con `LockNodesInOrderAsync` cuando son varios con modos distintos. Por ejemplo, el padre con `FOR SHARE` y el `File` con `FOR NO KEY UPDATE` en el alta de Versión: si `Id(File) < Id(padre)`, primero el `File`. Los Nodos se localizan antes sin bloquear y, una vez bloqueados, se vuelve a comprobar su estado y su relación (que el `File` sigue activo y bajo ese padre); si ha cambiado, se vuelve a un *savepoint* anterior a los bloqueos y se repite la búsqueda (o se lanza un error reintentable).
4. **Blobs**, en orden ascendente de hash (`LockManyAsync`); incluye las actualizaciones de `RefCount` (`AddReferenceAsync`, `RemoveReferenceAsync`) y el Blob de origen y los WebP de las miniaturas.
5. **Contadores** (`UsageCounter`), en orden de (`ScopeType`, `ScopeId`). **5 bis** (E4, §2.7): después de los contadores, la fila de la **reserva de cuota** (`QuotaReservation`); toda operación que la toca (reservar, consumir en el alta, prorrogar, liberar, caducar, recalcular) bloquea antes los dos contadores de su ámbito, localizándolos sin bloquear y comprobando de nuevo la reserva una vez bloqueados.
6. Filas de miniaturas, cola y tablas sin contención (`Thumbnail`, `ThumbnailTask`, `StrayObject`, `MaintenanceRun`).

Las operaciones de varias filas (lotes de purga, retención, eliminación de Espacio, mark) reúnen primero las claves de cada nivel, las ordenan y las bloquean en ese orden. `RunRetention`, `PurgeExpiredTrash`, `ProcessSpaceDeletion` y `CollectGarbage` pueden solaparse entre sí (cada uno solo se excluye a sí mismo con `IMaintenanceLock`); el orden global y el reintento lo cubren.

**Reintento**: aun con el orden global, PostgreSQL puede abortar una transacción con `40P01`, por ejemplo por el bloqueo de la fila de Blob que toma la restricción única al insertar. `IStorageUnitOfWork` reintenta la transacción entera, hasta 3 intentos con espera exponencial y jitter. Es seguro porque las operaciones son idempotentes y no tienen efectos fuera de la transacción. Si se agota, la API responde `503 storage_busy` con `Retry-After` y las fachadas de E4 devuelven `Busy` (reintentable); nunca un `500`.

**Coste** (nota, a medir en E4/E5): enviar a la papelera un subárbol enorme (decenas de miles de Nodos) bloquea todas sus filas en una transacción y mantiene `LockTreeAsync`, que serializa los movimientos del Espacio, durante esa transacción. Si resulta lento, la mitigación prevista es bloquear solo la raíz y marcarla con un estado intermedio (`Trashing`), que las inserciones también comprueban, y marcar los descendientes por lotes.

- **Crear carpeta**: valida nombre, padre activo de tipo `Folder` o `DeviceRoot`, unicidad y profundidad; inserta el Nodo y su `NodeClosure` (copia de la del padre con `Depth + 1`, más `(n, n, 0)`).
- **Renombrar**: cambia `Name` y `NormalizedName`; la restricción única resuelve la carrera entre dos renombrados (`409 name_conflict`).
- **Mover** (atómico, una transacción):
  1. `LockTreeAsync(spaceId)` serializa los movimientos del Espacio (bloqueo consultivo de PostgreSQL) para que dos movimientos cruzados no creen un ciclo **(decisión local)**.
  2. Bloquea el subárbol origen (`FOR UPDATE`) y el destino (`FOR SHARE`, protocolo de arriba); comprueba destino (mismo Espacio, activo, `Folder`/`DeviceRoot`, no descendiente), nombre y profundidad del subárbol resultante.
  3. Si la política de versionado efectiva en el destino es **más estricta** que la que tenía el subárbol y la petición no trae `confirm`, responde `409 confirmation_required` con `affectedVersions` y no cambia nada (mismo criterio que endurecer la política, §2.5) **(decisión local)**.
  4. Borra de `NodeClosure` las filas (ancestro externo, descendiente del subárbol) e inserta el producto de los ancestros del destino por los descendientes del subárbol.
  5. Actualiza `ParentId` (y `Name` si se renombra a la vez).
  6. Eventos `NodeMoved`/`NodeRenamed` y auditoría.
- Las Versiones y los Blobs no se tocan. La política efectiva del subárbol movido puede cambiar (hereda la del nuevo destino); se aplica en la siguiente pasada de retención, con la confirmación del paso 3 si es más estricta.
- **Implementado (0053, `NodeMoves`)**: se comparan la política efectiva del padre anterior y la del destino (`FindNearestAsync` o la del Espacio) con `PolicyChange.IsStricter`; solo se pide confirmación si además `CountRetentionCandidatesAsync` (puerto añadido en 0053) cuenta alguna Versión que la siguiente pasada purgaría, de modo que un `File` protegido por un override propio dentro del subárbol no cuenta **(decisión local)**. La altura del subárbol y la presencia de `DeviceRoot` salen de `GetSubtreeStatsAsync` (puerto añadido en 0053). Una petición que no cambia nada (mismo nombre y mismo padre) no escribe, no audita y no publica. Desde 0143 no se dice nada del destino antes de autorizarlo todo (§12.1). `NodeMoved` lleva `(NodeId, OldParentId, NewParentId)` y `NodeRenamed` `(NodeId, OldName, NewName)`. Los ancestros del destino se calculan dentro de la transacción y tras los bloqueos, así que de dos movimientos cruzados (A→B y B→A) el segundo termina en `invalid_move`.
  - **Nota de revisión de 0053**:
    - *Bloqueo del subárbol*: en `READ COMMITTED`, un `SELECT … FOR NO KEY UPDATE` que espera una fila conserva la instantánea con la que empezó, y una carpeta que `EnsureFolderPathAsync` (una transacción por segmento) crea mientras tanto bajo un hijo ya existente no entra en el conjunto bloqueado. `LockSubtreeAsync` repite la sentencia, cada vez con instantánea nueva, hasta que no aparece ningún `Id` nuevo: en cada pasada vuelve a leer el subárbol y solo los Nodos nuevos adquieren bloqueo (coste O(n·pasadas)); desde ese momento toda inserción bajo el subárbol espera al movimiento. Los Nodos nuevos se bloquean en orden de `Id`; un `40P01` entre pasadas lo cubre el reintento. `NodeMoves` y, desde 0061, `NodeTrash` (enviar a la papelera y restaurar) llaman a `LockSubtreeForUpdateAsync`. Tests (`NodeTrashPersistenceTests`): *la ventana* (`A_node_inserted_while_the_trash_waits…`: un insertor retiene `FOR SHARE` sobre `2026`, la papelera espera esa fila y el hijo que se inserta acaba en la papelera con `Fotos`) prueba que el bloqueo existe; *el punto fijo* (`A_folder_created_below_a_node_that_only_the_second_locking_pass_sees…`, equivalente al de `NodeMovesPersistenceTests`: `C` nace mientras la papelera espera, solo la segunda pasada lo ve y, desde el gancho `Subtree`, una carpeta `E` bajo `C` acaba en `node_in_trash`) prueba que el bucle repite hasta no bloquear nada nuevo, y se pone en rojo sustituyendo el bucle por una sola pasada. En todos, ningún Nodo activo queda bajo un padre que no lo está. Quitar `LockSubtreeForUpdateAsync` de `NodeTrash` hace fallar la ventana y los dos de creación de carpeta.
    - *Destino fuera del orden del nivel 3* **(decisión local)**: el destino se bloquea (`FOR SHARE`) después del subárbol, aunque su `Id` pueda ser menor. No hay riesgo de ciclo: papelera, restaurar, renombrar y mover están serializados por `LockTreeAsync`; los insertores solo toman `FOR SHARE` o `FOR KEY SHARE`, compatibles con el `FOR NO KEY UPDATE` del subárbol. Los insertores de carpetas no esperan a otro Nodo mientras sostienen uno, pero `CommitVersion` sí puede: sostiene el `File` (`FOR UPDATE`) mientras espera al padre, o al revés, según el orden de `Id` de `LockNodesInOrderAsync`. Sigue sin haber ciclo porque el destino (el padre) solo se toma `FOR SHARE`, que no choca con otros `FOR SHARE`; y si el `File` o el padre están en el subárbol que mueve o envía a la papelera otra transacción, esa transacción y el commit bloquean en el mismo orden de `Id` (el global del nivel 3), de modo que el que llega segundo espera al primero sin cerrar un ciclo. Si aun así PostgreSQL detectara un `40P01`, lo cubre el reintento.
    - *Mover y renombrar a la vez* emite **dos** auditorías (`NodeMoved` y `NodeRenamed`) y **dos** eventos, en ese orden.
    - *`affectedVersions`* cuenta lo que purgaría la política **nueva** (letra de §2.5 y de 0059), incluidas las Versiones que la anterior ya purgaría; difiere del criterio de U2 de §14.1 (solo lo que el cambio añade). Un Nodo movido con override propio no cuenta nada (no hereda del destino); un override dentro del subárbol protege a los `File` que cuelgan de él.
    - *Autorización*: comprobar el Espacio del destino antes de autorizar `write` permite distinguir `404`, `409` y `403` según el `parentId` **(a revisar en E5)**.
    - *`parentId` y concurrencia*: la decisión de si hay que mover se toma con el `ParentId` releído bajo el bloqueo. Si otra petición movió el Nodo mientras tanto y `parentId` no es su padre actual, la petición se decide de nuevo (hasta 3 intentos, después `409 concurrent_update`), autorizando `write` sobre el destino; si ya cuelga de `parentId`, no se hace nada. Nunca se responde `204` con el Nodo bajo otro padre.

### 6.5 Alta de Versión y conflictos entre dispositivos
Flujo con Ingest (E4, ADR-0012 y ADR-0013); E2 aporta la fachada `IStorageIngestion`:
1. Manifiesto: `GetCurrentHashAsync` (en E4, `GetCurrentFilesAsync`) da `unchanged`; `IsBlobLinkableAsync` da `link` (Blob `Present` y con una Versión del usuario que sube, prueba de posesión de E4: decisión del usuario en [Q71](../research/05-preguntas-resueltas.md#q71), resuelta, y [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)); si no, `upload`. El almacenamiento sigue deduplicando entre usuarios: los bytes de un `upload` cuyo Blob ya existe no se guardan dos veces (`AlreadyPresent`).
2. Al completar la subida tus, Ingest recalcula el SHA-256 y llama a `StoreBlobAsync`, que sigue un protocolo de **reserva antes del PUT**:
   1. Transacción: `IBlobIndex.ReserveAsync`. Sin fila → inserta `Pending`; `Pending` → renueva `ReservedAt`; `Present` → `AlreadyPresent` (fin, no hace falta subir); `Deleting` → `Unavailable` (el GC la está borrando; el cliente reintenta más tarde).
   2. `IBlobStore.PutAsync` (idempotente).
   3. Transacción: `IBlobIndex.ConfirmAsync`. `Pending` → `Present` (`Stored`) y escribe el tamaño verificado (una reserva abandonada por un `hash_mismatch` no deja el suyo); `Present` → `Stored`; sin fila o `Deleting` → `Unavailable` (reintentable). **Nunca inserta** una fila en la confirmación.
3. `CommitVersionAsync` autoriza `write` sobre el padre y, en **una transacción**:
   0. **Repetición** (I2 de Ingest): si la petición trae `IdempotencyKey` y ya existe una Versión con ella, se devuelve el mismo `Created` (Versión, Nodo, nombre e `IsCurrent`) **antes** de validar, autorizar o aplicar la política, sin tocar contadores, reserva ni auditoría. Sin Versión, la transacción toma el bloqueo consultivo de la clave y vuelve a mirar: de dos finalizaciones simultáneas, la segunda espera a la primera y recibe su resultado; el índice único es la red de seguridad. `FindCommittedVersionAsync` expone la misma consulta para que Ingest no repita ni el almacenado del Blob ni la creación de carpetas. **(decisión local)**: se devuelve `Created` aunque el `File` esté en la papelera o la Versión ya se haya borrado (papelera purgada, retención, Espacio eliminado), así que nunca se vuelve a crear lo que el usuario borró; el nombre es el actual del Nodo (o el que tenía al borrarse la Versión) e `IsCurrent` es `true` con `MakeCurrent` y, sin él, el de la Versión (`false` si se borró). La clave no sale por la API.
   1. **Nodos** (orden global de §6.4): busca sin bloquear el `File` activo por (`ParentId`, `NormalizedName`); si existe un `Folder` con ese nombre → `NameConflict`. Bloquea con `LockNodesInOrderAsync` el padre (`FOR SHARE`) y, si existe, el `File` (`FOR UPDATE`) en orden de `Id`. Bajo el bloqueo comprueba que el padre sigue activo (si no, `node_in_trash`) y que el `File` sigue activo y bajo ese padre. Si no lo está, vuelve a un *savepoint* tomado **antes** de los bloqueos (los libera) y repite la búsqueda, como mucho 3 veces; si sigue cambiando, lanza un error reintentable que la unidad de trabajo trata como `Busy`. El bloqueo del `File` serializa los commits concurrentes sobre él para que el recálculo de `IsCurrent` sea correcto. **Desde E5** (decisión del usuario D5, 2026-11-07, §12.6): si el `File` existe, ya bloqueado se autoriza `write` sobre él con el mismo principal; si se deniega, `Denied` y nada cambia.
   2. Si el `File` no existe, lo crea (con su `NodeClosure`) dentro de un *savepoint*. Si la inserción viola la restricción única porque otro commit concurrente acaba de crear el mismo `File`, vuelve al *savepoint*, lo busca de nuevo, lo bloquea y sigue con él; nunca devuelve `NameConflict` por esta carrera **(decisión local)**.
   3. **Blob**: bloquea su fila (`LockAsync`); si no existe o no está `Present` (`Pending` o `Deleting`) → `BlobUnavailable`.
   4. Si el Blob coincide con el de la Versión actual, o ya existe una Versión con el mismo (`BlobHash`, `SourceMTime`) → `Unchanged` (fin). **Desde E5**, con `MakeCurrent` (subidas interactivas, §12.6): solo si coincide con el de la actual; si no, la `SourceMTime` que se guarda se ajusta para que la nueva tenga la clave mayor.
   5. Calcula la política efectiva. Con versionado desactivado y clave menor que la actual → `Superseded` (fin, nada se guarda); con `MakeCurrent` no ocurre.
   6. **Contadores** (en orden de clave): con el versionado activado, `TryAddAsync` de `Size` en `UsageCounter(Space)` y `UsageCounter(User)`; con el versionado desactivado, delta neto según §2.6 (en el Espacio siempre; en el usuario, solo si el autor de la reemplazada es el mismo; si no, se resta a su autor y se suma al que sube). Si no cabe → `QuotaExceeded`, se deshace todo y, en una transacción aparte, se registra el aviso del 100 % (§2.6).
   7. Inserta la `FileVersion`, recalcula `IsCurrent` por la clave de orden (§2.4), fija `SupersededAt` en la que deja de ser actual y `AddReferenceAsync` sobre el Blob (limpia `OrphanedAt`).
   8. Con versionado desactivado: borra la Versión que ha dejado de ser actual y `RemoveReferenceAsync` (su tamaño ya está descontado en el paso 6). Si su Blob es distinto del nuevo, ambos Blobs se bloquean en el paso 3, en orden de hash.
4. Tras el commit: `FileVersionCreated` (y `FileVersionPurged` con motivo `Replaced` si aplica), `QuotaThresholdReached` si se cruza un umbral, auditoría `storage.version.created` y, por el evento, encolado de la miniatura.

### 6.6 Cuotas
Ver §2.6. Además:
- `PUT /api/admin/users/{id}/quota` y `PUT /api/spaces/{id}/quota` fijan o quitan la cuota; se audita `storage.quota.changed` con el valor anterior y el nuevo.
- `GET /api/me/storage` y `GET /api/spaces/{id}` muestran uso, cuota y porcentaje.
- `RecomputeUsage` (semanal por defecto) recorre los contadores, corrige la deriva y audita `storage.usage.drift_corrected` si la hay.

### 6.7 Papelera y restauración
1. `DELETE /api/nodes/{id}` (`TrashNode`): el Nodo pasa a `Trashed` con `TrashedAt`, `TrashedBy` y `TrashRootId = Id`; sus descendientes activos pasan a `Trashed` con el mismo `TrashRootId`. Los descendientes que ya estaban en la papelera conservan su propia raíz. `NodeClosure` se conserva (para restaurar y para autorizar).
2. La cuota no cambia: las Versiones en la papelera siguen contando.
3. `GET /api/spaces/{id}/trash` lista solo las raíces de papelera, con la ruta original y la fecha de caducidad (`TrashedAt + TrashDays`).
4. `POST /api/trash/{nodeId}/restore` (`RestoreFromTrash`): restaura la raíz y los Nodos con su `TrashRootId` bajo su padre original. Si el padre está en la papelera → `409 parent_in_trash` (hay que restaurarlo antes); si hay un Nodo activo con el mismo nombre → `409 name_conflict`, salvo que la petición traiga `newName` **(decisión local)**; si la purga de esa raíz ya empezó → `409 purge_in_progress`; un `DeviceRoot` cuyo Dispositivo ya tiene otro activo en el Espacio → `409 device_root_conflict` (§6.3). Bloqueos según §6.4.
   **Decisiones locales de 0061** (sin cambiar el contrato):
   - *Enviar* (`NodeTrash.TrashAsync`): lee el Nodo, autoriza `delete` y valida (`root_node_immutable`, `node_in_trash`) antes de bloquear; en la transacción toma `LockTreeAsync`, `LockSubtreeForUpdateAsync`, relee el Nodo bajo el bloqueo y marca con `TrashSubtreeAsync` (una sentencia posterior a los bloqueos que relee `NodeClosure`). Responde `{trashRootId, nodeCount, expiresAt}` (`nodeCount` incluye la raíz; `expiresAt = ahora + TrashDays` del Espacio). Auditoría `storage.node.trashed` y evento `NodeTrashed(TrashRootId, SpaceId, NodeCount)` tras el commit.
   - *Restaurar* (`NodeTrash.RestoreAsync`): autoriza `restore` sobre el Nodo y `write` sobre el padre original; en la transacción: `LockTreeAsync`, `LockSubtreeForUpdateAsync` del Nodo, relectura, padre `FOR SHARE` con `LockParentForInsertAsync` (un padre en la papelera, `node_in_trash`, se traduce a `409 parent_in_trash`), nombre libre (`FindActiveChildAsync`, `name_conflict`) y `DeviceRoot` único por Dispositivo (`device_root_conflict`; el índice único lo cubre si dos restauraciones se cruzan). Bajo el bloqueo, una raíz con `PurgeStartedAt` es `409 purge_in_progress`. Cruzada con `EnsureDeviceRoot` del mismo Dispositivo, la restauración nunca da `5xx`: `EnsureAsync` no crea mientras haya un `DeviceRoot` en la papelera (`device_root_in_trash`) y, una vez restaurado, devuelve el existente; el `409 device_root_conflict` solo aparece si ya hay otro activo. `not_in_trash` y `not_a_trash_root` son `409`; `newName` inválido es `400 invalid_name`. Auditoría `storage.node.restored` y evento `NodeRestored`. Un descendiente enviado antes con su propia raíz sigue en la papelera.
   - *Listar* (`NodeTrash.ListAsync`): `read` por entrada (la autorización no tiene forma por lotes); las que no se pueden leer se omiten **sin auditar** (no son un acceso denegado) y los datos de las demás (ruta, tamaño) llegan en una sola llamada a `DescribeTrashRootsAsync`. La página puede traer menos de `limit` entradas si se filtró alguna. Un Espacio desconocido es `404 space_not_found` para todos (§5.2, §9.1; fuga conocida de existencia, a revisar en E5). El cursor es opaco (base64url de `ticks|id` de la última entrada); uno que no tenga esa forma (separador, ticks fuera de rango, `Id` que no es un Guid) es `400 invalid_cursor` y nunca llega al repositorio. `sizeBytes` de una raíz incluye las raíces anidadas, que también son entradas propias.
   - Los códigos `not_in_trash`, `not_a_trash_root`, `parent_in_trash`, `device_root_conflict` y `purge_in_progress` responden `409` en `StorageProblemResults`.
   - `space_deleting` (N4) se comprueba bajo bloqueo en todas las operaciones que empiezan una escritura (§6.14). La caducidad de la papelera ignora un Espacio en `Deleting` y el vaciado manual responde `409 space_deleting`. **Excepción (0068):** una purga de la papelera que ya empezó (`PurgeStartedAt` marcado) no vuelve a pasar la comprobación en los lotes siguientes, porque solo el primero toma `LockTreeAsync`. No cuelga nada nuevo del Espacio (solo borra), así que no rompe N4: si el Espacio pasa a `Deleting` a medias, la purga de la papelera y la eliminación del Espacio borran filas en lotes con `FOR UPDATE` y `DELETE … RETURNING` y cada Versión se descuenta una sola vez (N5).
   - El escenario «crear una carpeta mientras se envía el padre a la papelera» se prueba a nivel de caso de uso (`CreateFolderAsync` contra `TrashAsync` con los ganchos de bloqueo), no por HTTP.
5. `DELETE /api/trash/{nodeId}` (`PurgeTrashedNode`) y `POST /api/spaces/{id}/trash/empty` (`EmptyTrash`) purgan con confirmación.
6. **Caducidad**: `PurgeExpiredTrash` (diario) purga las raíces con `TrashedAt + TrashDays < ahora` y **retoma** también las raíces con `PurgeStartedAt` aunque no hayan caducado (purgas manuales o de vaciado interrumpidas), que ya no se pueden restaurar.
7. **Purga** (por lotes, cada lote en su transacción, con el orden de bloqueos y los lotes de §6.4; el primer lote marca `PurgeStartedAt` en la raíz y la raíz se borra en el último). Purga **todo** el subárbol de la raíz por `NodeClosure`, de las hojas hacia la raíz, **incluidas las raíces de papelera anidadas** (descendientes enviados antes con su propia raíz), para que no quede ningún Nodo huérfano; esas raíces anidadas desaparecen también del listado de la papelera: borra Versiones (`RemoveReferenceAsync`, descuento de cuota), `NodeClosure` y Nodos del lote; eventos `NodePurged` y `FileVersionPurged` (motivo `Trash`); los Blobs quedan para el GC.

**Implementado en 0062.** `PurgeTrash` (`Storage.Application/Nodes`) cubre `PurgeTrashedNode` (`DELETE /api/trash/{nodeId}`, `confirm`, permiso `delete`, `204`), `EmptyTrash` (`POST /api/spaces/{id}/trash/empty`, `confirm`, `admin` sobre el Nodo raíz del Espacio, `200 {purgedRoots}`) y `PurgeExpiredTrash` (mantenimiento `trash-purge`, diario). Decisiones locales:
- Orden de comprobaciones de la purga manual: `node_not_found`, autorización, `confirmation_required`, `not_in_trash` / `not_a_trash_root`.
- El primer lote toma `LockTreeAsync` y bloquea **todo el subárbol incluida la raíz** `FOR UPDATE` en orden de `Id` (así no hay inversión raíz-primero frente a un escritor que sostiene un descendiente de `Id` menor), y marca `PurgeStartedAt`. Los siguientes lotes bloquean solo la raíz y las filas del lote (una sentencia `ORDER BY Id FOR UPDATE`). La raíz se borra en el último lote. Si la raíz desaparece entre la lectura y el bloqueo, el repositorio devuelve `RootGone` sin error. Los Ids de un lote posterior se leen antes del bloqueo: tras esperar, solo se borran las filas que el `FOR UPDATE` devuelve (las que otra purga ya borró no cuentan, N5). Un lote que no borra nada con la raíz viva (otra purga se llevó sus filas) no termina la purga: el caso de uso pide el siguiente lote y, tras 5 lotes vacíos seguidos, responde `503 storage_busy`. `PurgeResult.RootGone` distingue «raíz desaparecida» de «lote vacío». La purga manual no audita (ni `Failed`) si no borró nada y terminó con `not_in_trash` o `storage_busy`. La migración `AddNodesParentIndex` crea el índice `ix_nodes_parent` sobre `nodes("ParentId")`: sin él la comprobación de la FK recorre toda la tabla por cada Nodo borrado (4,0 s por lote de 500 sobre 200.000 Nodos, frente a 27 ms).
- Las Versiones se borran con `DELETE … RETURNING` y los Nodos igual: solo se descuenta y se publica lo realmente borrado (N5). Nombre, antepasados y `WasCurrent` de `FileVersionPurged` se leen en el repositorio antes de borrar la cerradura. La Versión actual también se purga.
- Eventos tras el commit de cada lote: `FileVersionPurged` (motivo `Trash`) y un `NodePurged` por lote. Auditoría: `storage.node.purged` (nombre, nodos, Versiones, bytes), `storage.trash.emptied` y `storage.trash.expired` (agregada, solo si hubo trabajo o fallo).
- `purgedRoots` cuenta solo las raíces que esta llamada borró (una raíz anidada cuenta con su padre, una vez); las que ya no están en la papelera se saltan.
- La pasada de caducados toma las raíces con `TrashedAt + TrashDays < ahora` y las que ya tienen `PurgeStartedAt` aunque no hayan caducado; un fallo por raíz se cuenta (`failedRoots`, `partial_failure`) y no detiene las demás. No borra objetos del motor (GC, 0063).

### 6.8 Retención
`RunRetention` (diario por defecto, con `IMaintenanceLock`):
1. Recorre por lotes `ListRetentionCandidatesAsync`: Versiones **no actuales** de `File` **activos** que superan `MaxVersions` o `MaxAgeDays` de su política efectiva, o cualquier no actual si el versionado está desactivado.
2. Cada lote en una transacción: borra las Versiones, `RemoveReferenceAsync`, descuenta los contadores.
3. Eventos `FileVersionPurged` (motivo `Retention`); una entrada de auditoría agregada `storage.retention.applied` por pasada con el recuento (no una por Versión) **(decisión local)**; estadísticas en `MaintenanceRun`.
4. Nunca toca la Versión actual ni Nodos en la papelera.

**Implementado en 0060.** `RunRetention` (`Storage.Application/Maintenance`) pide páginas de 200 Versiones candidatas y, por página, abre una transacción corta: **no** toma `LockTreeAsync` (no mueve ni borra Nodos, solo Versiones), sino los File de la página en orden de Id (`FOR NO KEY UPDATE`), los Blobs en orden de hash y los contadores en orden `(tipo, id)` (§6.4); vuelve a decidir con `RetentionEvaluator.Purgeable` sobre las Versiones ya bloqueadas y borra con `TryDeleteAsync`. Reutiliza `VersionWriter` para descontar contadores y referencias de lo realmente borrado. Eventos `FileVersionPurged` (`WasCurrent=false`, `AncestorIds`) y la auditoría agregada `storage.retention.applied` van tras el commit; la auditoría solo se escribe si se purgó algo o falló un lote (entonces con resultado `Failed`). Un lote que falla (interbloqueo agotado, conexión caída) no detiene a los demás; la pasada termina `Failed` con `partial_failure` y la siguiente lo reintenta. Estadísticas: `versionsPurged`, `filesAffected`, `bytesFreed`, `batches`, `failedBatches`. La política se lee sin el bloqueo del Espacio: una carrera con un cambio de política solo aplica la anterior una pasada más (ventana aceptada). **Carrera declarada:** un lote en curso puede purgar con la política anterior aunque alguien la haya relajado y confirmado entretanto, porque el cambio de política no bloquea los File. Una página toma 200 candidatas, pero purga todo lo que corresponde en los File de esa página (puede ser más de 200 Versiones). Si la pasada se cancela o falla entre lotes, lo ya confirmado queda purgado y se informa (auditoría con `interruption`, estadísticas y `ErrorCode` `cancelled` o `unexpected`; `RunRetention` ya no lanza). **Coste:** `ListRetentionCandidatesAsync` pagina por File y evalúa las Versiones de cada File, de modo que cuesta O(páginas × Versiones); si hiciera falta, un índice `(NodeId, SourceMTime DESC, UploadedAt DESC, Id DESC)` evitaría la ordenación (no se mide ni se crea ahora).

### 6.9 GC de Blobs (mark and sweep)
Decisión del usuario: recalcula las referencias desde `FileVersion` (no se fía solo de `RefCount`), marca los huérfanos con fecha y los borra tras la gracia (`BlobGcGracePeriod`, 7 días por defecto). ADR-0004 exige el test de propiedades.

**Mark** (una transacción por lote de hashes):
- Referencias de un Blob = nº de `FileVersion` con ese `BlobHash` + nº de `Thumbnail` con ese `ThumbBlobHash` (+ retenciones de `IBlobHoldProvider` cuando E10/E11 las aporten, [Q45](../research/05-preguntas-resueltas.md#q45), resuelta).
- Sin referencias y `OrphanedAt` null → `OrphanedAt = ahora`. Con referencias y `OrphanedAt` no null → se limpia. `RefCount` se corrige al valor recalculado (y se registra la deriva). La deriva (`drift`) del mark incluye, desde 0066, los WebP de los orígenes barridos (su fila de `thumbnails` desaparece con el origen) y los que `CompleteAsync` reemplaza al regenerar: es esperable y no indica un fallo.

**Sweep** (por cada candidato con `OrphanedAt <= ahora - gracia`):
1. Transacción: `TryBeginDeleteAsync` bloquea la fila, **vuelve a contar** las referencias y comprueba la marca; solo entonces `State = Deleting`. Las miniaturas del Blob (filas `Thumbnail` y `ThumbnailTask`) se borran en la misma transacción.
2. `IBlobStore.DeleteAsync` (idempotente), con un tiempo máximo (5 min por defecto) siempre muy inferior a `BlobGcResumeAfter`, para que una reanudación nunca se cruce con un borrado que sigue en curso.
3. Transacción: `CompleteDeleteAsync` borra la fila.

Los Blobs `Pending` **nunca** son candidatos del sweep (no pueden tener referencias: un commit exige `Present`).

`MarkAsync` **no** marca filas `Pending` (no tienen `OrphanedAt`); las atiende la recogida de reservas abandonadas.

**Reservas abandonadas**: un `Pending` con `ReservedAt <= ahora - gracia` (el escritor cayó entre la reserva y la confirmación) pasa a `Deleting` (con `DeletingSince`) bajo bloqueo con `TryBeginDeleteAbandonedAsync`, y se borran el objeto (si existe) y la fila. Si el escritor siguiera vivo, su `ConfirmAsync` no encuentra `Pending` y responde `Unavailable`: reintenta desde la reserva.

**Objetos sueltos**: `ListAsync` del motor contra el índice; los hashes sin **ninguna** fila (ni `Pending`) se anotan en `StrayObject` con `FirstSeenAt`. Pasada la gracia, `TryClaimStrayAsync` inserta una fila `Deleting` (con `DeletingSince`) solo si no existe ninguna (si un escritor ha reservado o registrado el Blob, se descarta), borra el objeto y la fila. Como el escritor reserva **antes** del PUT, un objeto recién subido siempre tiene fila y no puede ser suelto.

**Borrados estancados**: si el proceso cae (p. ej. un corte de luz del portátil) entre la transición a `Deleting` y `CompleteDeleteAsync`, la fila se quedaría en `Deleting` y `ReserveAsync`/`ConfirmAsync` responderían `Unavailable` para ese hash indefinidamente. Por eso cada pasada del GC retoma, con `ListStalledDeletionsAsync`, **toda** fila `Deleting` con `DeletingSince <= ahora - BlobGcResumeAfter` (1 h por defecto), venga del sweep, de una reserva abandonada o de un objeto suelto: repite `IBlobStore.DeleteAsync` (idempotente) y `CompleteDeleteAsync`. Es seguro porque una fila `Deleting` no tiene ni puede adquirir referencias y nunca vuelve a `Present` **(decisión local)**.

**Por qué no pierde datos con subidas concurrentes**. Invariante: *si existe una referencia a un Blob, el Blob está `Present` y su objeto existe en el motor*. Se mantiene porque:
1. Toda transición de estado de una fila de Blob se hace con la fila bloqueada (`ReserveAsync`, `ConfirmAsync`, `LockAsync` del commit y del registro de miniaturas, `TryBeginDeleteAsync`, `TryBeginDeleteAbandonedAsync`, `TryClaimStrayAsync`).
2. Solo se referencia un Blob `Present` (commit de Versión y registro de miniatura comprueban el estado bajo el bloqueo).
3. Un Blob solo pasa de `Present` a `Deleting` si, bajo el bloqueo, no tiene referencias y la marca supera la gracia (`ReserveAsync` y `ConfirmAsync` limpian `OrphanedAt`, así que un Blob que se vuelve a subir o enlazar no se borra antes de otra gracia completa); desde `Deleting` nunca vuelve a `Present`: la fila se borra tras borrar el objeto, también si el proceso cae a mitad (borrados estancados).
4. El escritor **reserva antes del PUT** y la confirmación **no inserta filas**: si el GC empezó a borrar ese hash, la reserva o la confirmación devuelven `Unavailable` y el escritor reintenta desde la reserva. Por eso el intercalado "el sweep pone `Deleting` → el escritor termina el PUT → el sweep borra el objeto y la fila → el escritor registra `Present`" ya no es posible: el último paso es una confirmación sin fila, que responde `Unavailable` y no crea nada.
5. Un objeto sin fila solo se borra si no hay ninguna fila (ni `Pending`) bajo la inserción atómica de `TryClaimStrayAsync`.
El test de propiedades (§10, issue 0064) genera estos intercalados de forma explícita.

El GC no corre a la vez que otro GC (`IMaintenanceLock`). Estadísticas en `MaintenanceRun` y auditoría `storage.gc.completed`. Un Blob referenciado que falta en el motor se registra como `blob_missing` (error en logs y auditoría), no se borra nada.

**Implementado en 0063.** `CollectGarbage` (Application) corre por fases, y un fallo de una fase se cuenta y no impide las siguientes: reanudar borrados estancados (`Deleting` desde hace más de `BlobGcResumeAfter`), *mark* por lotes de 500 hashes (una transacción por lote), *sweep*, reservas abandonadas (`Pending` con `ReservedAt` anterior a la gracia), y objetos sin fila (se anotan en `StrayObject` con `ListAsync` y se reclaman pasada la gracia). Cada Blob va en su propio `try/catch`: si falla, la fila queda `Deleting` y los errores se acumulan en `MaintenanceJobResult.Errors` como en la purga de papelera de 0062 (`ErrorCode` = `partial_failure`, `cancelled` o `unexpected`). El motor nunca se llama dentro de una transacción; el borrado del objeto lleva un tiempo máximo de 5 min, siempre por debajo de `BlobGcResumeAfter`. El recuento sale siempre de `FileVersion`; un `RefCount` equivocado se corrige y se cuenta como `drift`. Tipo de mantenimiento `gc` (`POST /api/admin/storage/maintenance/gc`), planificado por `GcJobService` con `Maintenance:CollectGarbageInterval`. Auditoría `storage.gc.completed` (solo si la pasada hizo algo) con `marked`, `unmarked`, `drift`, `blobsDeleted`, `bytesFreed`, `abandonedDeleted`, `straysNoted`, `straysDeleted`, `resumedDeletions`, `holdFailures`, `failed` e `interruption`. Decisiones locales:
- `IBlobIndex.MarkAsync(after, batchSize, now, ct, isHeld)` trabaja por lote (no `MarkAsync(now, ct)` entero) para que el caso de uso controle la transacción de cada lote; se añaden `CountReferencesAsync`, `ListSweepCandidatesAsync`, `TryBeginDeleteAsync`, `CompleteDeleteAsync`, `ListStalledDeletionsAsync`, `ListAbandonedReservationsAsync`, `TryBeginDeleteAbandonedAsync`, `RecordStraysAsync`, `ListStrayCandidatesAsync` y `TryClaimStrayAsync`. Las retenciones llegan como `BlobHeldCheck` (delegado), así que el índice no conoce a los proveedores.
- `IBlobHoldProvider` (Contracts) solo tiene `IsHeldAsync(sha256, ct)`; `FilterHeldAsync` llega con E11. Un proveedor que falla cuenta como retención (modo seguro) y suma a `holdFailures`.
- Con las miniaturas de 0066 el recuento cuenta `FileVersion` y `thumbnails` (más retenciones): ver §18.
- El tipo se llama `gc` en la API (como pide el issue 0063).
- **Orden diario.** `GcJobService` espera, antes de su pasada programada, a que la retención y la purga de papelera no estén en curso ni vencidas sin empezar (`MaintenanceJobs.IsPendingAsync`; sondeo cada 30 s, hasta 6 h para que un trabajo atascado no bloquee el GC para siempre). El disparo manual (`POST …/maintenance/gc`) no espera. Aun así los tres pueden solaparse (manual, otro proceso): lo cubren el bloqueo de filas en orden de hash y el recuento bajo bloqueo, con un test que fuerza el cruce y comprueba 0 fallos y 0 deriva.
- **Consultas por hash.** `Hash` es `character(64)` y Npgsql envía `string` como `text`: comparar sin conversión pierde el índice de la clave primaria (un `Filter` sobre un recorrido en lugar de un `Index Cond`). Todo SQL propio sobre `Hash`/`BlobHash` usa `::char(64)`; `BlobIndexQueryPlanTests` lee el `EXPLAIN` de cada sentencia y falla si no usa el índice.
- **Tiempos.** El borrado del objeto en el motor se corta a `min(5 min, BlobGcResumeAfter / 4)` (`EffectiveDeleteTimeout`); cualquier cancelación que no venga del token de la pasada es un fallo de ese Blob (la fila queda `Deleting`), nunca aborta la pasada. Igual para un proveedor de retención que agota su tiempo (modo seguro).
- **Retenciones (para 0420).** `isHeld` se evalúa con la fila bloqueada (en el mark y en `TryBeginDeleteAsync`); `holdFailures` se recuenta en cada reintento de una transacción; un fallo del proveedor cuenta Blob a Blob (no filtra por lotes). Si 0420 quiere `FilterHeldAsync` por lotes, debe resolverlo antes de tomar los bloqueos o aceptar este coste: no se cambia en 0063.
- La detección de `blob_missing` en el GC no se implementa en 0063 (no está en su alcance).

**Tests de propiedades (0064).** Dos variantes con CsCheck, categoría `Property`, casos por `DC_PROPERTY_CASES` y semilla por `DC_PROPERTY_SEED` (o `CsCheck_Seed`; un fallo imprime la semilla y el guion). `tests/Unit/Storage/CollectGarbagePropertyTests.cs` (cada commit, 300 casos): un intercalado generado de escritores lentos (reserva, PUT, confirmación), commits, referencias liberadas, objetos sueltos, borrados caídos, carreras commit/sweep y saltos de reloj contra los fakes; tras cada paso, todo Blob referenciado es `Present` y tiene objeto, y al final dos pasadas con el reloj a 2× la gracia no dejan nada sin referencias. `tests/Integration/Storage/CollectGarbageConcurrencyPropertyTests.cs`: el mismo modelo con tres carriles concurrentes contra PostgreSQL y FileSystem (con `StoreBlob`, `CommitVersion`, borrado de Versión, papelera, purga, retención, mark, GC, sueltos, escritores lentos y borrados caídos); comprueba al borrar del motor que ninguna Versión referencia el hash, y al final legibilidad íntegra, ausencia de huérfanos y de filas no `Present`, motor igual a índice, `RefCount` igual a las Versiones, `RecomputeUsage` sin deriva y ningún error no mapeado. El planificador de hilos no entra en la semilla. Por defecto la variante de integración corre 80 casos (unos 50 s con el contenedor). Los escenarios deterministas (sweep contra PUT rezagado, objeto suelto contra reserva `Pending`, commit contra sweep, purga de una raíz ya purgada) están en `tests/Integration/Storage/CollectGarbageInterleavingTests.cs`. El caso de miniaturas contra el GC se cubrió en 0066: ver §18 («Conocido (1)»).

### 6.10 Miniaturas
Decisión del usuario: solo imágenes (Q5); WebP de lado máximo 256 px (S) y 1024 px (M); trabajo asíncrono tras el alta de Versión, sin bloquear la subida; icono genérico si falla.
1. El manejador de `FileVersionCreated` encola una `ThumbnailTask(Pending)` por Blob nuevo (idempotente por hash: un Blob deduplicado se procesa una vez).
2. El trabajador de `DeviceCloud.Jobs` **reclama con arrendamiento** (N7): `ClaimNextAsync` toma la siguiente tarea vencida (`Pending` con `NextAttemptAt` cumplido, o `Processing` con el arrendamiento caducado) con `FOR UPDATE SKIP LOCKED` en una sentencia corta, la deja `Processing` con `LeasedUntil = ahora + arrendamiento` y `Attempts + 1`, y no mantiene ninguna transacción. Después lee la cabecera del Blob y llama a `Probe`. Si no es una imagen soportada → `Unsupported`.
3. Genera S y M (respeta la orientación EXIF, elimina metadatos, sin ampliar imágenes pequeñas), guarda cada WebP con `StoreBlob` (mismo protocolo de reserva) y registra las filas `Thumbnail` en una transacción que bloquea, en orden de hash, el **Blob de origen** y los Blobs WebP. Exige que todos estén `Present`: si el origen está `Deleting` o ya no existe, descarta las miniaturas (los WebP quedan huérfanos y los recoge el GC) y la tarea termina; si un WebP no está `Present`, reintenta. Así el sweep del origen, que borra sus filas `Thumbnail` con la fila del origen bloqueada, nunca deja una `Thumbnail` sin origen → `Ready`.
4. Límites **(decisión local)**: origen de hasta `ThumbnailMaxSourceBytes` (256 MiB) y `ThumbnailMaxSourcePixels` (100 megapíxeles, contra bombas de descompresión), 60 s por imagen. Un fallo permanente (límite de píxeles o de bytes superado) → `Failed` sin reintento; un fallo de decodificación → reintento con espera creciente hasta `Thumbnails.MaxAttempts` y después `Failed`; un tiempo agotado gasta intento y un apagado no. Si el origen deja de estar `Present`, la tarea se **descarta** (`DiscardAsync`) y no queda en `Failed`. Detalle en §18.
5. `GET /api/nodes/{id}/thumbnail?size=s|m` sirve la miniatura de la Versión actual (o `versionId`); si no está lista, `404 thumbnail_not_available` con `status` (`pending`, `failed`, `unsupported`) y la PWA muestra el icono genérico.
6. Las miniaturas se borran con su Blob de origen (sweep) y su Blob derivado queda huérfano para el GC.
7. **Biblioteca** ([Q41](../research/05-preguntas-resueltas.md#q41), resuelta): SkiaSharp para JPEG, PNG y WebP. **HEIC**: Magick.NET solo si el spike 0065 valida su decodificación, su licencia y el tamaño que añade a la imagen; si no, HEIC queda `Unsupported` (icono genérico).

### 6.11 Usuarios desactivados: reacción y reasignación
- **`UserDeactivated`**: Storage marca `OwnerInactiveSince` en los Espacios del usuario (no borra ni bloquea nada; sin credenciales, el usuario ya no puede operar). `GET /api/spaces?ownerInactive=true` los lista para el admin. **`UserReactivated`** limpia la marca y llama a `EnsurePersonalSpace` (§6.2) por si su Espacio personal se reasignó o eliminó. La reconciliación corrige marcas perdidas.
  - **Implementado (0067)** **(decisión local)**: los manejadores deciden con el estado que leen de Identity (`IIdentityQueries`), no con el evento. Tras sincronizar vuelven a leerlo y, si cambió (una desactivación y una reactivación que se cruzan), sincronizan en sentido contrario, hasta 3 rondas; así un evento duplicado, desfasado o cruzado no deja una marca equivocada de forma estable, y lo que quede lo repara la reconciliación. La fecha de la primera marca se conserva. Cada cambio se audita como `storage.space.owner_inactive` (principal Sistema, `Details.state` = `marked` o `cleared`); un Espacio que falla se audita con resultado `Failed` y no impide los demás. Al reactivar, `EnsurePersonalSpace` se ejecuta aunque falle una marca. `OwnerInactivity.ReconcileAsync` corrige las marcas de todos los propietarios y se ejecuta, junto a la de Espacios personales, al arrancar el Host (cada una con su propio `try`).
- **Reasignación** (`POST /api/admin/users/{id}/spaces/reassign {toUserId}`): solo si el usuario está `Deactivated` y el destino `Active`. Desde E3, si incluye el Espacio personal o el destino es un usuario asignado al admin, la hace solo el superadmin (Q67 y revisión del PR #8; authorization.md §12.2). En una transacción, todos sus Espacios pasan al nuevo propietario; el personal pasa a `Kind = Shared` (conserva nombre y contenido) **(decisión local)**. Las Versiones conservan su autor; los contadores de usuario no cambian (la cuota de usuario cuenta lo que cada uno subió). Eventos `SpaceOwnerChanged`, auditoría `storage.user.spaces_reassigned`.
  - **Implementado (0069)** **(decisión local)**: `ReassignUserSpaces`. Orden de comprobaciones: Sesión interactiva y rol del principal (sin revelar nada sobre los usuarios), `404 user_not_found` del origen, permiso sobre el origen (`403 user_not_manageable`), `409 user_not_deactivated`, `409 same_user`, `404 user_not_found` del destino, permiso sobre el destino (`403 user_not_manageable`, p. ej. un admin no entrega Espacios a otro admin) y `409 target_not_active`; cada `403` se audita como `storage.access.denied` (`operation=reassign`). `toUserId` ausente: `400 invalid_target`. En una transacción, se listan todos los Espacios del origen (también los `Deleting`) y se releen con bloqueo (`FOR NO KEY UPDATE`) **en orden de `Id`**, para que dos reasignaciones concurrentes no se crucen en un interbloqueo; la respuesta sigue ordenada por nombre. Cada Espacio se mueve solo si sigue siendo del origen; los `Deleting` no se tocan y se anotan en `skipped`. Los demás escritores del Espacio (la marca de 0067, un cambio de propietario) esperan el bloqueo y reintentan ellos; por eso la reasignación no repite la transacción por un conflicto de `xmin` (un interbloqueo `40P01` lo reintenta `StorageUnitOfWork`). **Relectura del origen (TOCTOU)**: el estado del origen se comprueba antes de la transacción, así que una reactivación puede cruzarse; dentro de la unidad de trabajo, con los Espacios ya bloqueados y antes de escribir, se vuelve a leer con `IIdentityQueries.GetUserSummaryAsync` y, si ya no está `Deactivated`, se lanza `409 user_not_deactivated` y no se mueve nada. La lectura de Identity no usa seguimiento de cambios (`IUserRepository.GetUntrackedAsync`), para no devolver la copia leída antes en el mismo ámbito. **Ventana residual**: una reactivación que llega después de esa relectura (o durante la confirmación) no se puede evitar sin una transacción compartida con Identity; tras confirmar se relee el origen y, si está activo, se llama a `EnsurePersonalSpace` (el nombre del personal reasignado sigue ocupado, así que el nuevo será `<nombre>-personal`); el usuario reactivado conserva la reasignación. La auditoría `storage.user.spaces_reassigned` se escribe **siempre**, también sin nada que mover: una sola entrada (objetivo: el usuario origen; `from`, `to`, `count`, `spaces`, `personal` y `skipped`, con ids ordenados); se publica un `SpaceOwnerChanged` por Espacio, después de confirmar. No se toca ningún contador ni cuota. `Space.ReassignFromDeactivatedOwner` rechaza un Espacio que no está `Active` (`space_deleting`) y no hace nada si el destino ya es el propietario.
  - **E3 (0081) cambió este comportamiento (implementado)**: la comprobación del destino (rol, `403 cannot_take_ownership`, `403 owner_change_requires_superadmin`) pasa **antes** de las validaciones de E2, el admin deja de poder ser destino de sí mismo (en E2 sí puede: lo fija un test) y el salto de un Espacio cuyo propietario cambió entre medias se sustituye por `409 space_owner_changed`.
- **Sin borrado definitivo** ([Q42](../research/05-preguntas-resueltas.md#q42)): en el MVP un usuario solo se desactiva. Su fila en Identity se conserva, de modo que la autoría de sus Versiones (`UploadedByUserId`) y la auditoría siguen resolviéndose, y su `UserQuota` y su `UsageCounter(User)` se mantienen. Para liberar sus Espacios se reasignan (arriba) o se eliminan (§6.12). El borrado definitivo puede retomarse más adelante, fuera del MVP.

### 6.12 Eliminación de un Espacio
1. `DELETE /api/spaces/{id}` con `confirmName` igual al nombre del Espacio. El Espacio personal solo si su dueño está desactivado (`personal_space_in_use`) y, desde E3, solo lo elimina el superadmin ([Q67](../research/05-preguntas-resueltas.md#q67), resuelta; authorization.md §12.2).
2. El Espacio pasa a `Deleting` (deja de aparecer en listados y rechaza operaciones).
3. `ProcessSpaceDeletion` purga por lotes Nodos y Versiones (descuento de cuotas, eventos `FileVersionPurged` con motivo `SpaceDeleted`) y al final borra el Espacio, su Nodo raíz y su `UsageCounter`. Evento `SpaceDeleted`; auditoría `storage.space.deleted` (al pedirlo) y `storage.space.deletion_completed`.

**Implementado en 0068** **(decisión local)**:
- `SpaceDeletion` (Application) tiene dos entradas. `DeleteAsync` (`DELETE /api/spaces/{id}`, cuerpo `{confirmName}` o `?confirmName=`, respuesta `202`) evalúa `StorageAdministrationGate` sobre `IAdministrationScope` (0081: Espacio asignado o de un usuario asignado; el personal solo lo borra el superadmin, Q67; una denegación se audita como `storage.access.denied`, operación `delete`, y responde `space_not_manageable`/`interactive_session_required`), rechaza un Espacio ya en `Deleting` (`409 space_deleting`), un personal con propietario `Active` (`409 personal_space_in_use`) y un `confirmName` distinto del nombre (`400 confirmation_mismatch`; comparación ordinal, distingue mayúsculas y no normaliza). Después, en una transacción: `LockTreeAsync`, `GetForUpdateAsync` de la fila del Espacio y, si el propietario o el tipo cambiaron entre la autorización y el bloqueo, `409 space_owner_changed` (0081; sustituye a `concurrent_update`); `Space.BeginDeletion` y confirmación. Audita `storage.space.deleted` (nombre, tipo, propietario y bytes usados). En E2 un admin puede eliminar el Espacio personal de un usuario con rol `user` desactivado; la regla «solo el superadmin» (Q67) es de E3.
- `ProcessAsync` recorre los Espacios `Deleting` (ninguno si no hay) y los purga en lotes de 500 Nodos (hojas primero, **sin la raíz del Espacio**). Cada lote es una transacción con el orden de §6.4: bloqueo del Espacio **sin la comprobación de estado** (es el único escritor que puede trabajar sobre un Espacio en `Deleting`), Nodos `FOR UPDATE` en orden de `Id` (`ISpaceContentPurger.PurgeSpaceBatchAsync`, implementado por `NodeRepository`), Blobs en orden de hash, contadores (Espacio y usuarios en orden de `Id`). Las Versiones salen con `DELETE … RETURNING` tras el bloqueo y solo se descuenta y se libera la referencia de las realmente borradas (N5). El último lote (no queda ningún descendiente de la raíz) borra el Espacio, su raíz y su `UsageCounter(Space)` en la misma transacción. Tras cada confirmación se publica `FileVersionPurged` (motivo `SpaceDeleted`) y, al terminar, `SpaceDeleted` y la auditoría `storage.space.deletion_completed` (Sistema). No se publica `NodePurged`. Los avisos de umbral de cuota se descartan. Si un lote falla, el Espacio sigue en `Deleting`, se audita `deletion_completed` con resultado `Failed` y detalle `interruption`, y la siguiente pasada continúa (el estado `Deleting` es lo único que necesita). Tras 5 lotes vacíos seguidos con la raíz viva la pasada abandona ese Espacio (`StorageBusyException`).
- Trabajo `space-deletion` (`MaintenanceKind.SpaceDeletion`, `SpaceDeletionJobService`): intervalo fijo de 5 minutos, sin ajuste nuevo y sin disparo inmediato tras la petición; también se lanza a mano con `POST /api/admin/storage/maintenance/space-deletion`. Estadísticas: `spacesCompleted`, `nodesPurged`, `versionsPurged`, `bytesFreed`, `batches`, `failedSpaces`.
- Los listados solo devuelven Espacios `Active`; `GET /api/spaces/{id}` sigue respondiendo (`state: deleting`). La retención no se bloquea: omite los Espacios en `Deleting` y, si el estado cambia mientras trabaja, ignora `space_deleting` sin contarlo como fallo. El borrado de un Espacio libera sus reservas `Active` con motivo `SpaceDeleted` antes de borrar su contador (§6.15).
- **Revisión de 0068** **(decisión local)**: (1) la política de versionado de la raíz del Espacio (`SetOverride` la admite) se borra en `SpaceRepository.RemoveAsync`, en la misma transacción que la raíz; los lotes ya se llevan las de los demás Nodos (FK `node_versioning_overrides.NodeId`). (2) Un Espacio personal se vuelve a comprobar dentro de la transacción tras el bloqueo: si su propietario ya no está `Deactivated`, `409 personal_space_in_use`. (3) Un lote de retención que choca con un Espacio que pasó a `Deleting` se reintenta Archivo a Archivo y solo se omiten los de ese Espacio. (4) `IUsageCounterStore.RecomputeAsync` de un Espacio que ya no existe devuelve 0 y no recrea su contador. (5) `DELETE /api/spaces/{id}` acepta `confirmName` en el cuerpo y también en la consulta (`?confirmName=`).
- **Huecos conocidos de 0068** (para E3 y E4/E5):
  - *Reactivación durante la purga (E3, 0081):* si el propietario de un Espacio personal en `Deleting` se reactiva mientras dura la purga, `EnsurePersonalSpace` (`PersonalSpaces.EnsureAsync`) devuelve ese Espacio en `Deleting` como si fuera el suyo y el usuario se queda sin Espacio personal utilizable hasta que termine la purga; hay que decidir allí si lo ignora y crea otro (`<nombre>-personal`) o espera.
  - *Espera larga de `DELETE /api/spaces/{id}` (E4/E5):* la transición a `Deleting` toma `FOR NO KEY UPDATE` de la fila del Espacio y espera a todo escritor que la tenga en `FOR SHARE`; con escrituras continuas (subidas de un Dispositivo) la petición puede tardar. No se fija `lock_timeout` a propósito: un fallo por tiempo obligaría al cliente a reintentar sin saber si la baja se aplicó. Si se observa en uso real, E4/E5 deciden entre un tiempo máximo con `409 busy` y reintento, o una cola.

### 6.13 Trabajos de mantenimiento
Viven en `DeviceCloud.Jobs` como `BackgroundService` con `PeriodicTimer`; solo llaman a casos de uso. Cada tipo usa `IMaintenanceLock` para no solaparse y deja un `MaintenanceRun` **(decisión local)**.

**Implementado en 0060.** `MaintenanceJobs` (Application) es el marco común: toma `IMaintenanceLock` (`pg_try_advisory_lock(hashtextextended('storage:maintenance:<kind>',0))` en una conexión dedicada con `Pooling=false`), marca como `Failed/interrupted` las filas `Running` huérfanas del tipo, crea el `MaintenanceRun`, ejecuta el `IMaintenanceJob` y cierra la fila con estadísticas; el bloqueo se libera siempre. Códigos de `ErrorCode`: `partial_failure`, `unexpected`, `cancelled`, `interrupted`, `not_started`. `RetentionJobService`, `UsageRecomputeJobService` y `ReconcileJobService` (`DeviceCloud.Jobs`) esperan el intervalo de `IStorageSettings` (releído en cada ciclo) con `Task.Delay(TimeProvider)` y no con `PeriodicTimer`, porque el intervalo se relee en cada ciclo y cambia entre pasadas, y `Task.Delay` acepta el `TimeProvider` de los tests (`PeriodicTimer` fija su periodo al crearse); la próxima pasada vence un intervalo después del inicio de la última `MaintenanceRun` del tipo, también tras reiniciar el Host. `ReconcileWithIdentity` agrupa las reconciliaciones de Espacios personales, DeviceRoot y marcas de propietario inactivo; al arrancar se sigue esperando, pero ahora deja un `MaintenanceRun`. Los lanzamientos manuales dejan un ticket (con el bloqueo) en un `Channel` que ejecuta `MaintenanceRunnerService` en un ámbito nuevo. No se podan las filas de `MaintenanceRun`; el listado devuelve las 100 últimas. Tras una pasada omitida (el tipo ya corría) o que falla antes de guardar su fila, el servicio espera al menos `min(intervalo, 1 min)` para no girar en vacío con una pasada vencida. Los modelos `MaintenanceKind`, `MaintenanceStatus` y `MaintenanceRun` viven en `Storage.Application.Maintenance` (el planificador no nombra los puertos); `MaintenanceJobs.NextDelayAsync` calcula la espera. El bloqueo es `IMaintenanceLockHandle`: antes de cerrar la fila se comprueba la conexión (`Keepalive=30`) y, si se perdió, las estadísticas llevan `lockLost=1`. Cada ticket manual corre en su propia tarea. La publicación de `StorageMaintenanceFailed` es de E9 (§15.2) y no está implementada.

| Trabajo | Frecuencia por defecto | Qué hace |
|---|---|---|
| `RunRetention` | cada 24 h | §6.8 |
| `PurgeExpiredTrash` | cada 24 h | §6.7 |
| `CollectGarbage` | cada 24 h, tras retención y papelera | §6.9 |
| `RecomputeUsage` | cada 7 días | §6.6 |
| `ReconcileWithIdentity` | al arrancar y cada 24 h | Espacios personales que faltan **solo de usuarios `Active` o `PendingActivation`** (§6.2); `DeviceRoot` de Dispositivos activos sin ninguno (activo o en la papelera, §6.3); marcas `OwnerInactiveSince` |
| `ProcessSpaceDeletion` | cada 5 min si hay Espacios `Deleting` | §6.12 |
| `ProcessThumbnails` | continuo (sondeo cada 5 s) | §6.10 |
| `ExpireQuotaReservations` (E4) | cada 15 min | §6.15 |

`POST /api/admin/storage/maintenance/{kind}` permite al `superadmin` lanzar uno a mano (`409 maintenance_already_running` si ya corre).

### 6.14 Riesgos de concurrencia detectados en revisión (y cómo quedó cada uno)

La tercera revisión del PR de E2 detectó estos riesgos. No cambian el contrato, pero sí el protocolo de bloqueo, así que se resolvieron al implementar el issue indicado, con un test que reproduce el escenario de fallo. La última columna dice el issue; el texto de cada fila, cómo quedó.

| Id | Riesgo | Escenario de fallo | Propuesta | Issues |
|---|---|---|---|---|
| N1 | Claves foráneas y orden de bloqueo | Si hay FK `Node.ParentId`, `NodeClosure` y `FileVersion.NodeId`, PostgreSQL toma `FOR KEY SHARE` implícito sobre los padres y ancestros al insertar, en orden de profundidad. Eso choca con el `FOR UPDATE` en orden de `Id` de la papelera y provoca interbloqueos que el orden global no controla | Usar `FOR NO KEY UPDATE` (compatible con `FOR KEY SHARE`) en papelera y restauración, y `FOR UPDATE` solo en la purga, que borra filas. Alternativa: declarar que no hay FK dentro del esquema `storage` y que la integridad la mantiene el protocolo. **Resuelto en 0044:** se mantienen las FK dentro del esquema `storage` (ninguna hacia `identity`); la papelera y la restauración bloquean con `FOR NO KEY UPDATE` (`LockForUpdateAsync`, `LockSubtreeForUpdateAsync`, `LockNodesInOrderAsync` con `NodeLockMode.Update`), el insertor toma `FOR SHARE` sobre el padre y solo la purga usa `FOR UPDATE` (borra filas). Los bloqueos por `Id` se ordenan con el orden de `uuid` de PostgreSQL (texto hexadecimal ordinal, no `Guid.CompareTo`). La FK `ParentId` es `NO ACTION` para que un lote de purga borre padre e hijos en una sentencia. Un test de integración reproduce el interbloqueo `40P01` con `FOR UPDATE` y demuestra que con `FOR NO KEY UPDATE` no ocurre. **Nota de 0062:** en 0062 no existe ningún escritor que pueda sostener un Nodo de un subárbol en la papelera (los altas y movimientos lo rechazan antes de bloquearlo), así que el test de N1 de la purga es solo de regresión; el orden se garantiza por construcción (el primer lote bloquea el subárbol entero, raíz incluida, en orden de `Id`). **Verificado en 0061** con el caso real (`F` con `Id` menor que `Fotos`, alta de Versión cruzada con `DELETE /api/nodes/{Fotos}`): ninguna responde `5xx` | 0044, 0061, 0062 |
| N2 | `EnsureFolderPathAsync` bloquea de arriba abajo | Crea las carpetas intermedias bloqueando cada padre en orden de profundidad, no de `Id`, y puede cruzarse con una papelera que bloquea el subárbol por `Id` | Una transacción corta por segmento (bloquea solo el padre de ese segmento y confirma) o bloqueo previo de todos los Nodos ya existentes de la ruta en orden de `Id` | 0052. **Resuelto en 0052:** una transacción corta por segmento. `EnsureFolderPathAsync` resuelve la ruta segmento a segmento y cada segmento toma solo `FOR SHARE` sobre su padre; los segmentos que ya existen no bloquean nada. Nunca se retiene un Nodo mientras se espera por otro, así que no puede cruzarse con un bloqueo de subárbol por `Id`. Si una carpeta intermedia se crea y un segmento posterior falla, la intermedia permanece (la llamada es idempotente y el reintento continúa). Dos llamadas simultáneas para la misma ruta convergen: el perdedor de `name_conflict` en un segmento relee y usa la carpeta del ganador. Tests: `EnsureFolderPathTests` reproduce el ciclo con una sola transacción de arriba abajo (`N2_one_transaction_..._crosses_...`, PostgreSQL rompe el ciclo con `40P01`) y comprueba que el diseño elegido termina con `NodeInTrash` sin ciclo. |
| N4 | Eliminación de Espacio con Nodos `Active` | En `Deleting`, los Nodos siguen `Active` y `space_deleting` no se comprueba bajo bloqueo: un alta concurrente puede colgar un Nodo de una carpeta que el lote ya ha purgado (huérfano sin FK) | Comprobar el estado del Espacio bajo bloqueo de la fila `Space` (`FOR SHARE`, nivel 2 del orden global) en toda operación que cuelga algo, o que cada lote bloquee el subárbol entero | 0068. **Resuelto en 0068:** toda primitiva que empieza una escritura (`LockTreeAsync`, `LockParentForInsertAsync`, `LockForUpdateAsync`, `LockNodesInOrderAsync`) bloquea la fila del Espacio con `FOR SHARE` y comprueba su estado bajo ese bloqueo (gancho `space_row` en las pruebas); `DeleteSpace` la toma con `FOR NO KEY UPDATE`, así que espera a los escritores en vuelo y los posteriores ven `Deleting`. Un Espacio que ya no existe responde igual (`space_deleting`). **Excepción:** los lotes siguientes de una purga de la papelera ya empezada (`PurgeStartedAt`) no toman `LockTreeAsync` y no pasan la comprobación; solo borran, y N5 evita el doble descuento. `LockSubtreeForUpdateAsync` no la repite porque va siempre tras `LockTreeAsync`. Un test de reflexión (`NodeLockGateCanaryTests`) obliga a clasificar cada `Lock*` nuevo de `INodeRepository` La FK de un Nodo solo toma `FOR KEY SHARE`, que no choca con el cambio de estado: por eso hacía falta la comprobación explícita. Tests (`SpaceDeletionPersistenceTests`): alta y restauración cruzadas con la baja en los dos órdenes; sin la comprobación, la baja no espera al escritor y un alta posterior cuelga un Nodo de un Espacio en `Deleting` |
| N5 | Contadores con borrados solapados | Retención, purga manual y eliminación de Espacio pueden borrar la misma `FileVersion`: si cada una descuenta por lo que *pensaba* borrar, el contador se descuenta dos veces | Descontar solo por las filas que cada operación borra de verdad (`DELETE … RETURNING Size, UploadedByUserId`). **Resuelto en 0062 para la papelera** (`DELETE … RETURNING` de Versiones y Nodos; el caso de eliminación de Espacio queda para 0068). **Resuelto en 0068:** los lotes de la eliminación bloquean sus Nodos `FOR UPDATE`, descartan los que ya no existen y borran las Versiones con `DELETE … RETURNING`; solo esas descuentan contadores y referencias. Test: una retención simulada borra una Versión y la descuenta mientras el lote espera el bloqueo del fichero; sin el `RETURNING` posterior al bloqueo, la Versión se descontaría dos veces (`VersionsPurged` 2 en vez de 1) | 0062, 0068 |
| N7 | Reclamación de miniaturas abierta durante la generación | `ProcessThumbnails` reclama con `FOR UPDATE SKIP LOCKED` y, si mantiene la transacción abierta mientras decodifica (hasta 60 s), retiene bloqueos y conexiones | Reclamación corta con *lease* (`LeasedUntil`, estado `Processing`) y confirmación, generación fuera de transacción, y registro de las miniaturas en una transacción aparte. Un *lease* vencido se vuelve a reclamar. **Resuelto en 0066:** `ClaimNextAsync` toma la tarea con `FOR UPDATE SKIP LOCKED` en una sentencia corta y la deja `Processing` con `LeasedUntil`; la generación va fuera de toda transacción; el registro es otra transacción que bloquea los Blobs con `LockManyAsync`, y `CompleteAsync`/`ReleaseAsync`/`DiscardAsync` exigen `Processing` y el mismo `LeasedUntil`. Detalle y límites conocidos en §18. Tests: `ThumbnailIntegrationTests` (incluido el de `SKIP LOCKED`) | 0066 |

### 6.15 Reservas de cuota: caducidad, recálculo y eliminación de Espacios (E4)
> **Ampliado por E4** (issue [0102](../../issues/04-ingesta-backup/0102-caducar-reservas-de-cuota-y-recalcular-lo-reservado.md)).
- `ExpireQuotaReservations` (cada 15 min, **propuesta local**, con `IMaintenanceLock`): por cada reserva `Active` con `ExpiresAt` vencido, en su propia transacción y con el orden de §6.4 (contadores, después la reserva), la libera con motivo `Expired`. Es la red de seguridad si Backup no la libera (backup.md §6.12).
- `RecomputeUsage` recalcula también `ReservedBytes` de cada contador como la suma de `RemainingBytes` de sus reservas `Active`, bajo el bloqueo del contador, y corrige la deriva (auditada como hasta ahora).
- `ProcessSpaceDeletion` libera las reservas `Active` del Espacio (motivo `SpaceDeleted`) antes de borrar su `UsageCounter`; las del contador de usuario se descuentan igual. Como `ReserveQuotaAsync` exige el Espacio `Active` bajo `FOR SHARE` y la eliminación pasa a `Deleting` con la fila bloqueada, ninguna reserva puede nacer después de que empiece la eliminación (B4).
- Auditoría: una entrada agregada por pasada `storage.quota.reservations_expired` con el número de reservas y bytes liberados **(decisión local)**.
- **Implementado en 0102.** `QuotaReservationReleaser` (Application, `Quota`) libera una reserva en una unidad de trabajo (contadores del Espacio y del usuario, después la reserva; omite la que ya no está `Active` o, al caducar, la prorrogada entre el listado y el bloqueo) y lo comparten `ReleaseQuotaReservation`, `ExpireQuotaReservations` y `SpaceDeletion`. La pasada cuenta como fallo de la reserva cualquier excepción que no sea la cancelación del llamador, y su detalle de auditoría es `count` y `bytes`. `kind=reservations` en la API de mantenimiento; el trabajo periódico es de 15 min fijos.

## 7. Eventos de dominio y auditoría

### 7.1 Eventos publicados (`DeviceCloud.Storage.Contracts`)

| Evento | Datos | Consumidores previstos |
|---|---|---|
| `SpaceCreated` | SpaceId, RootNodeId, OwnerUserId, **CreatedByUserId** (aditivo, 0081: quién lo creó; el propietario puede ser otro; lo usa Authorization para la asignación `CreatedByAdmin`), Kind | E3 (ACL base y asignación automática del admin creador), E5 |
| `SpaceOwnerChanged` | SpaceId, OldOwnerUserId, NewOwnerUserId | E3 (0082: ACL base del propietario nuevo; no hay caché que invalidar) |
| `SpaceDeleted` | SpaceId | E3, E10, E11 |
| `NodeCreated` | NodeId, SpaceId, ParentId, Kind | E10, E11 |
| `NodeMoved` / `NodeRenamed` | NodeId, OldParentId, NewParentId / OldName, NewName | `NodeMoved`: E3 (actualiza `NodeAcl.SpaceId` cuando cambia el Espacio; **no hay caché de ACL**, [authorization.md §8](authorization.md#8-eventos-de-dominio-y-auditoría)), E10, E11. `NodeRenamed`: E10, E11 |
| `NodeTrashed` / `NodeRestored` | TrashRootId, SpaceId, NodeCount | E4 (manifiestos), E10, E11 |
| `NodePurged` | SpaceId, NodeIds | E3, E10, E11 |
| `DeviceRootCreated` | NodeId, DeviceId, SpaceId | E4 |
| `FileVersionCreated` | VersionId, NodeId, SpaceId, BlobHash, Size, IsCurrent, UploadedByUserId | Miniaturas (interno), E10, E11 |
| `FileVersionPurged` | VersionId, NodeId, BlobHash, Reason{Retention, Manual, Trash, Replaced, SpaceDeleted} | E10, E11 |
| `QuotaThresholdReached` | ScopeType, ScopeId, Percent{80,100}, UsedBytes, QuotaBytes | E9 |
| `BlobStoreCapacityLow` (E9, §15) | TotalBytes, FreeBytes, FreePercent, At | E9 (`system.disk_low`, a los superadmins) |
| `StorageMaintenanceFailed` (E9, §15) | Kind, RunId, FailedAt, ErrorCode (código estable) | E9 (`system.maintenance_failed`) |

> **Implementación (0050/0051).** `SpaceCreated(SpaceId, RootNodeId, OwnerUserId, Kind)` con `Kind` = `personal` o `shared` (texto: Contracts no ve el enum del dominio) y `SpaceOwnerChanged(SpaceId, OldOwnerUserId, NewOwnerUserId)`; `CreatedByUserId` (opcional, `Guid?`) se añadió en 0081: lo publica `SpaceUseCases.CreateAsync` y Authorization crea con él la asignación `created_by_admin` (`SpaceCreatedHandler`). Los tipos viven en `StorageEvents.cs`.

Se publican tras el commit con `IStorageEventPublisher` y se consumen con `IStorageEventHandler<T>` (mecanismo decidido en [Q36](../research/05-preguntas-resueltas.md#q36): despacho en proceso tras el commit, manejadores idempotentes y reconciliación periódica, sin outbox). Storage consume de Identity `UserCreated`, `UserDeactivated`, `UserReactivated` y `DeviceLinked` con `IIdentityEventHandler<T>`. Los manejadores son **idempotentes** y la reconciliación (§6.13) repara los eventos perdidos.

### 7.2 Catálogo de auditoría de E2

Constantes en `Storage.Contracts` (`StorageAuditActions`). Todas llevan principal, `NodeId` cuando aplica y resultado; nunca contenido ni rutas locales del Dispositivo. Se escriben tras el commit, como en E1.

| Acción | Cuándo | Principal |
|---|---|---|
| `storage.space.created` / `storage.space.updated` / `storage.space.owner_changed` / `storage.space.versioning_changed` | Gestión de Espacios | Usuario |
| `storage.space.deleted` / `storage.space.deletion_completed` | Eliminación pedida / terminada | Usuario / Sistema |
| `storage.personal_space.created` / `storage.device_root.created` | Creación automática | Sistema |
| `storage.node.created` / `storage.node.moved` / `storage.node.renamed` | Árbol | Cualquiera |
| `storage.node.moved_in` | Árbol (movimiento entre Espacios, en el de destino, §12.1) | Cualquiera |
| `storage.node.trashed` / `storage.node.restored` / `storage.node.purged` / `storage.trash.emptied` | Papelera | Cualquiera |
| `storage.trash.expired` | Purga por caducidad (agregada por pasada) | Sistema |
| `storage.version.created` | Alta de Versión, una entrada por Versión (también por backup; decisión del usuario en [Q43](../research/05-preguntas-resueltas.md#q43), resuelta) | Usuario / Dispositivo / Token |
| `storage.version.restored` / `storage.version.deleted` | Restauración y borrado manual | Usuario / Token |
| `storage.versioning_override.set` / `storage.versioning_override.removed` | Overrides por carpeta | Usuario |
| `storage.retention.applied` | Pasada de retención (agregada) | Sistema |
| `storage.gc.completed` | GC | Sistema |
| `storage.gc.blob_missing` | GC / descarga ([decisión de 0057](#92-nodos-y-contenido)) | Sistema / quien descarga |
| `storage.quota.changed` / `storage.quota.exceeded` | Cambio de cuota / Versión rechazada por cuota | Usuario / quien sube |
| `storage.usage.drift_corrected` | Recálculo con deriva | Sistema |
| `storage.usage.recompute_failed` / `storage.quota.warning_failed` | Un contador no se pudo recalcular / no se pudo guardar o publicar el aviso del 100 % de un rechazo (resultado `Failed`, 0056) | Sistema |
| `storage.quota.reservations_expired` | Reservas de cuota caducadas (agregada por pasada, E4, §6.15) | Sistema |
| `storage.space.owner_inactive` | Marca por `UserDeactivated` (y su limpieza) | Sistema |
| `storage.user.spaces_reassigned` | Reasignación de los Espacios de un usuario desactivado | Superadmin / admin |
| `storage.maintenance.triggered` | Lanzamiento manual de un trabajo | Superadmin |
| `storage.zip.prepared` | Ticket de descarga en ZIP emitido, con `fileCount` y `totalBytes` (§12.5) | Usuario |
| `storage.superadmin.access` | Lectura de un superadmin en un Espacio ajeno | Superadmin |
| `storage.access.denied` | `403` en un caso de uso de Storage | Cualquiera |

> **Cobertura (0071).** Tres tests la fijan. `StorageAuditCoverageTests` de Architecture comprueba por reflexión que cada constante de `StorageAuditActions` la escribe un caso de uso de `Storage.Application`, la afirma algún test y figura en esta tabla; lo documentado y no declarado solo se admite si es de otra épica (hoy ninguna). `StorageAuditCoverageTests` de Integración recorre las 19 rutas mutadoras de §9 y las fachadas `CommitVersionAsync` y `EnsureFolderPathAsync`, exige la entrada exacta con principal, `NodeId` y resultado, provoca el `403` de cada ruta (`storage.access.denied` con la acción intentada en `action` u `operation`), fija `storage.superadmin.access` y comprueba que ningún `Details` lleva contenido, rutas locales ni secretos. Un superadmin que muta en un Espacio ajeno deja además `storage.superadmin.access` (ADR-0007). Un `File` nuevo solo audita `storage.version.created` (con `fileCreated`), no `storage.node.created`: una entrada por Versión (Q43).

## 8. Ajustes

Expuestos por `IStorageSettings`, leídos de configuración (sección `Storage`) y validados al arrancar (un valor fuera de rango impide arrancar el Host).

> **Desde E5** ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md), §12.9): `DefaultVersioning`, `DefaultTrashDays` y `DefaultUserQuotaBytes` son ajustes de negocio que se guardan en Settings y se editan desde la PWA; la configuración solo los siembra. El resto de esta tabla sigue en configuración.

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `DefaultVersioning` (`Enabled`, `MaxVersions`, `MaxAgeDays`) | `true`, 10, 90 | 1–1000, 1–3650 | Usuario (Q7) |
| `DefaultTrashDays` | 30 | 1–3650 | Usuario (Q7) |
| `BlobGcGracePeriod` | 7 días | 1–90 días | Usuario |
| `BlobGcResumeAfter` (retomar borrados `Deleting` estancados) | 1 h | 5 min–7 días | Decisión local |
| `TransactionRetry` (`MaxAttempts`, `BaseDelay`) | 3, 50 ms | 1–10, 10–1000 ms | Decisión local |
| `DefaultUserQuotaBytes` | null (sin límite) | ≥ 0 o null | Decisión local |
| `QuotaWarningPercent` | 80 | fijo | Usuario (Q3) |
| `MaxNodeDepth` | 128 | 16–512 | Decisión local |
| `ListPageMaxSize` | 500 | 50–5000 | Decisión local |
| `Thumbnails` (`MaxSourceBytes`, `MaxSourcePixels`, `TimeoutSeconds`, `MaxAttempts`, `Concurrency`) | 256 MiB, 100 MP, 60, 3, 1 | - | Decisión local |
| `Maintenance` (intervalos de §6.13) | §6.13 | 1 min–30 días | Decisión local |
| `BlobStore` (`Provider`, `FileSystem.RootPath`, `S3.Endpoint`, `S3.Bucket`, `S3.Profile`, credenciales) | `FileSystem`, `/data/blobs` | - | ADR-0005; la disposición `blobs/{hh}/{hh}/{hash}` cuelga de `RootPath`; credenciales por variables de entorno (0012) |

## 9. API REST

Prefijo `/api`. Errores en Problem Details (RFC 9457) con la extensión `code`. Sin sesión: `401`. Con sesión pero sin permiso: `403` con `code` y auditoría `storage.access.denied`. Identificadores en la ruta: `uuid`. Los listados paginan con `cursor` opaco y `limit` (máximo `ListPageMaxSize`) **(decisión local)**. La [arquitectura §6](../research/03-arquitectura-propuesta.md#6-api-resumen) da las rutas de partida; aquí llevan el prefijo `/api`.

### 9.1 Espacios

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/spaces` | `?ownerUserId=&ownerInactive=` | `200 [{id, name, kind, ownerUserId, rootNodeId, quotaBytes, usedBytes, ownerInactiveSince}]` | - |
| `POST /api/spaces` | `{name, ownerUserId, quotaBytes?, versioning?: {enabled, maxVersions, maxAgeDays}, trashDays?}` | `201 Space` | `400 invalid_name`, `400 invalid_policy`, `400 invalid_quota`, `400 invalid_trash_days`, `403 space_not_manageable`, `403 interactive_session_required`, `404 owner_not_found`, `409 owner_not_active`, `409 space_name_taken` |
| `GET /api/spaces/{id}` | - | `200 {…, versioning, trashDays, usage: {usedBytes, quotaBytes, percent}}` | `403 node_action_denied`, `404 space_not_found` |
| `PATCH /api/spaces/{id}` | `{name?, trashDays?}` | `204` | `400 invalid_name`, `400 invalid_trash_days`, `403`, `404`, `409 space_name_taken`, `409 space_deleting` |
| `PUT /api/spaces/{id}/quota` | `{quotaBytes}` (null = sin límite) | `204` | `400 invalid_quota`, `403 space_not_manageable`, `404` |
| `PUT /api/spaces/{id}/owner` | `{ownerUserId}` | `204` | `403 space_not_manageable`, `403 cannot_take_ownership`, `403 owner_change_requires_superadmin`, `403 user_not_manageable` (E3, 0082; para un admin, antes que los `404`/`409` del destino), `404 owner_not_found`, `409 owner_not_active`, `409 personal_space_owner_fixed`, `409 space_owner_changed` |
| `PUT /api/spaces/{id}/versioning` | `{enabled, maxVersions?, maxAgeDays?, confirm?}` | `204` | `400 invalid_policy`, `403`, `404 space_not_found`, `409 space_deleting`, `409 confirmation_required` (`affectedVersions`), `409 concurrent_update` |
| `DELETE /api/spaces/{id}` | `{confirmName}` | `202` | `400 confirmation_mismatch`, `403 space_not_manageable`, `404`, `409 personal_space_in_use`, `409 space_deleting`, `409 space_owner_changed` (el propietario cambió durante la petición; 0081) |
| `GET /api/spaces/{id}/trash` | `?cursor=&limit=` | `200 {items: [{nodeId, name, kind, originalPath, trashedAt, trashedBy, expiresAt, sizeBytes}], nextCursor}` | `403`, `404 space_not_found` |
| `POST /api/spaces/{id}/trash/empty` | `{confirm: true}` | `200 {purgedRoots}` | `403`, `409 confirmation_required` |

**Decisiones locales de 0050/0051 sobre §9.1:**
- `409 concurrent_update` (`StorageConcurrencyException`): si otro escritor cambió el Espacio entre la lectura y la escritura, cualquier endpoint de escritura responde `409` con ese `code`; el cliente relee y reintenta.
- `400 invalid_owner`: `ownerUserId` ausente o vacío en `POST /api/spaces` y `PUT …/owner` (validación; `404 owner_not_found` es solo para un id que no existe).
- `usage.percent` está limitado a 100 aunque el uso supere la cuota (cuota rebajada después) y es `null` sin cuota; con cuota `0` es 0 sin uso y 100 con uso. `quotaBytes` y `usedBytes` se mantienen además en la raíz para el listado.
- Toda denegación `403` de una operación global (incluida `interactive_session_required`) audita `storage.access.denied`; en `POST /api/spaces` el `TargetId` es el futuro propietario.
- `GET /api/spaces` de un superadmin que incluye Espacios ajenos deja una sola entrada `storage.superadmin.access` por llamada (`operation=list`, `foreignSpaces=N`).
- `PATCH` sin cambios responde `204` sin escribir ni auditar.

### 9.2 Nodos y contenido

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/nodes/{id}` | - | `200 {id, spaceId, parentId, kind, name, deviceId?, state, path: [{id, name}], current?: {versionId, size, sourceMTime, uploadedAt}, effectiveVersioning, inheritedFromNodeId?}` | `403 node_action_denied`, `404 node_not_found` |
| `GET /api/nodes/{id}/children` | `?cursor=&limit=` | `200 {items: [NodeListItem], nextCursor}` | `400 not_a_folder`, `403`, `404` |
| `POST /api/nodes/{id}/folders` | `{name}` | `201 Node` | `400 invalid_name`, `400 parent_not_folder`, `400 max_depth_exceeded`, `403`, `404`, `409 name_conflict`, `409 node_in_trash` |
| `PATCH /api/nodes/{id}` | `{name?, parentId?, confirm?}` | `204` | `400 invalid_name`, `400 invalid_move`, `400 parent_not_folder`, `400 device_root_nesting`, `400 max_depth_exceeded`, `403`, `404`, `409 name_conflict`, `403 move_requires_superadmin`, `409 device_root_cross_space_move`, `409 move_too_large`, `409 purge_in_progress`, `409 space_deleting`, `507 quota_exceeded`, `409 root_node_immutable`, `409 node_in_trash`, `409 confirmation_required` (`affectedVersions`), `409 concurrent_update` |
| `DELETE /api/nodes/{id}` | - | `200 {trashRootId, nodeCount, expiresAt}` | `403`, `404`, `409 node_in_trash`, `409 root_node_immutable` |
| `GET /api/nodes/{id}/content` | `?versionId=`, cabecera `Range` | `200`/`206` con `ETag` = hash, `Content-Length`, `Content-Disposition` | `400 not_a_file`, `403`, `404 version_not_found`, `416 range_not_satisfiable`, `500 blob_missing` |
| `GET /api/nodes/{id}/thumbnail` | `?size=s\|m&versionId=` | `200 image/webp` o `304` | `400 not_a_file`, `400 invalid_thumbnail_size`, `403`, `404 thumbnail_not_available` (`status`: `pending`, `failed`, `unsupported`, `unavailable`), `500 blob_missing` |
| `GET /api/nodes/{id}/versions` | - | `200 [{id, size, sourceMTime, uploadedAt, uploadedBy: {type, id, userId}, deviceId, isCurrent, restoredFromVersionId}]` | `400 not_a_file`, `403`, `404` |
| `POST /api/nodes/{id}/versions/{versionId}/restore` | - | `201 {versionId}` | `400 not_a_file`, `403`, `404 node_not_found`, `404 version_not_found`, `409 version_already_current`, `409 node_in_trash`, `507 quota_exceeded` (con `scope` y, como en el movimiento entre Espacios, `requiredBytes` y `availableBytes = max(0, cuota − usado − reservado)` del ámbito rechazado) |
| `DELETE /api/nodes/{id}/versions/{versionId}` | `{confirm: true}` o `?confirm=true` | `204` | `400 not_a_file`, `403`, `404 node_not_found`, `404 version_not_found`, `409 cannot_delete_current_version`, `409 confirmation_required`, `409 node_in_trash` |
| `GET /api/nodes/{id}/versioning` | - | `200 {override?, effective, inheritedFromNodeId?}` | `400 not_a_folder`, `403`, `404` |
| `PUT /api/nodes/{id}/versioning` | `{enabled, maxVersions?, maxAgeDays?, confirm?}` | `204` | `400 invalid_policy`, `400 not_a_folder`, `403`, `404`, `409 node_in_trash`, `409 space_deleting`, `409 confirmation_required` |
| `DELETE /api/nodes/{id}/versioning` | `{confirm?}` o `?confirm=` | `204` | `400 not_a_folder`, `403`, `404`, `409 node_in_trash`, `409 space_deleting`, `409 confirmation_required` |
| `POST /api/trash/{nodeId}/restore` | `{newName?}` | `204` | `400 invalid_name`, `403`, `404`, `409 not_in_trash`, `409 not_a_trash_root`, `409 parent_in_trash`, `409 name_conflict`, `409 purge_in_progress`, `409 device_root_conflict` |
| `DELETE /api/trash/{nodeId}` | `{confirm: true}` | `204` | `403`, `404`, `409 not_in_trash`, `409 not_a_trash_root`, `409 confirmation_required` |

No hay subida por REST en E2: las Versiones llegan por tus (E4) a través de `IStorageIngestion`. Los tests de E2 crean Versiones con la fachada (harness de integración) **(decisión local)**.

**Cambios de E5** en esta tabla (§12.8): `GET /api/nodes/{id}/children` filtra por `read`; `path` de `GET /api/nodes/{id}` admite `{hidden: true}`; `PATCH /api/nodes/{id}` mueve entre Espacios; las lecturas sin `read` responden `404` (Q90); nuevos `GET /api/nodes/{id}/search`, `POST /api/nodes/{id}/content-tickets`, `GET /api/content/{ticket}`, `POST /api/nodes/{id}/zip-tickets` y `POST /api/nodes/{id}/path-lookup`. La PWA sube por tus a través de Ingest ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)).

**Decisiones locales de 0052 sobre §9.2 y §3.3:**
- El cursor de `GET /api/nodes/{id}/children` es el `NormalizedName` del último elemento codificado en base64url. No lleva `Id`: los nombres son únicos entre los hijos activos, así que el orden es total. `limit` se recorta a `ListPageMaxSize` (por defecto, ese máximo); `limit < 1` es `400 invalid_limit` y un cursor ilegible `400 invalid_cursor`.
- `GET /api/nodes/{id}` devuelve además `createdAt` y `updatedAt`. `effectiveVersioning` es la política del override más cercano o, si no hay, la del Espacio (`{enabled, maxVersions, maxAgeDays}`); `inheritedFromNodeId` (0059) es el Nodo del que sale esa política (`null`: la del Espacio). `path` va de la raíz del Espacio al propio Nodo.
- `node_not_found` se comprueba antes de autorizar (hasta E5/Q90, que lo unifica con el `403`). En 0052 `NodeCreated` y `storage.node.created` solo se emiten al crear carpetas (cada segmento nuevo de `EnsureFolderPathAsync` incluido); 0055 decide para los `File`; la auditoría lleva `spaceId`, `parentId`, `name` y `kind`.
- `IStorageIngestion` (en `Storage.Contracts`, que ahora referencia `Identity.Contracts` por `CurrentPrincipal`) expone `EnsureFolderPathAsync` desde 0052 (el resto, desde 0055, más abajo). `FolderResult` es `Ok(FolderNodeId) | NameConflict | NodeInTrash | Denied | Busy | Invalid(Code)`. La ruta se separa por `/` ignorando segmentos vacíos; `Invalid` cubre base inexistente (`node_not_found`), base que es un `File` (`parent_not_folder`), nombres no válidos (`invalid_name`) y `max_depth_exceeded`. Pide `write` sobre el padre de cada segmento que crea (justo antes de crearlo; los existentes no se comprueban), de modo que un `deny` de E3 en una carpeta intermedia se respeta; la denegación es `Denied` y se audita. Una base que no está activa es `NodeInTrash`, también con ruta vacía.

**Decisiones locales de 0059 (política de versionado, `VersioningPolicies`):**
- `PUT /api/spaces/{id}/versioning` (`admin` sobre el Nodo raíz) y `GET|PUT|DELETE /api/nodes/{id}/versioning` (Carpetas y `DeviceRoot`) viven en un caso de uso propio (`DeviceCloud.Storage.Application.Versions.VersioningPolicies`). Orden de comprobaciones: el Nodo existe, permiso, `not_a_folder`, `invalid_policy`. Falta de `enabled` en el cuerpo: `400 invalid_policy`, decidido en el caso de uso con ese mismo orden (el endpoint pasa `bool?`).
- Endurecer (`PolicyChange.IsStricter`) sin `confirm` responde `409 confirmation_required` con `affectedVersions` = `CountRetentionCandidatesAsync` con la política **nueva**, igual que en 0053; a diferencia de 0053, **siempre** se pide confirmación al endurecer, aunque el recuento sea 0. Un override en el Nodo raíz protege al Espacio (recuento 0). Poner una política nunca purga: la purga es de la pasada de retención (0060).
- El override sustituye la política entera. Repetir la política vigente no escribe ni audita. Quitar un override que no existe es idempotente (`204`, sin auditoría). Al quitarlo se compara con la política heredada del padre (o la del Espacio). `DELETE` toma `confirm` de un cuerpo opcional o de `?confirm=`.
- Bloqueo según §6.4: `LockTreeAsync` del Espacio, luego la fila del Espacio y los Nodos. La fila del Espacio se **relee con `ISpaceRepository.GetForUpdateAsync`** (`FOR NO KEY UPDATE`, valores frescos aunque el ámbito la hubiera leído antes de la transacción; la copia previa, seguida por EF, estaría rancia) y se escribe con concurrencia optimista (`409 concurrent_update`). Los overrides leen el Espacio sin bloquearlo y rechazan con `409 space_deleting`. Un override sobre una Carpeta en la papelera da `409 node_in_trash`. No se publican eventos (no hay definidos para versionado).
- Auditoría: `storage.space.versioning_changed`, `storage.versioning_override.set` y `storage.versioning_override.removed` (con la política anterior y la nueva en `details`); una denegación da `403 node_action_denied` y `storage.access.denied`.

**Decisiones locales de 0055 sobre §6.5 y §3.3:**
- `IStorageIngestion` expone ya `IsBlobAvailableAsync`, `StoreBlobAsync`, `EnsureFolderPathAsync`, `CommitVersionAsync` y `GetCurrentHashAsync`. `BlobStoreResult` es `Stored | AlreadyPresent | Unavailable | Busy | HashMismatch`. `CommitVersionResult` es `Created(VersionId, NodeId, IsCurrent) | Unchanged | Superseded | BlobUnavailable | NameConflict | NodeInTrash | Denied | Busy | Invalid(Code)`; `QuotaExceeded` llega con 0056 y `QuotaWarning` **no se añade** (el aviso viaja solo por el evento `QuotaThresholdReached`; ver §9.2) (el cálculo del delta neto de §2.6 ya está y deja el punto de extensión de la comprobación de cuota entre el delta y la escritura de los contadores). `Invalid` cubre `invalid_hash`, `invalid_size`, `invalid_name`, `node_not_found`, `parent_not_folder` y `size_mismatch` (el tamaño declarado no es el del Blob).
- `GetCurrentHashAsync(parentNodeId, name)` busca el `File` activo por su padre y nombre (no por `Id`): es lo que necesita el manifiesto de E4 para decidir `link` o subida antes de que exista el `File`; devuelve `null` si no hay `File` o no tiene Versión actual.
- `StoreBlobAsync` **sí** comprueba el hash (el issue pide `hash_mismatch`): el contenido pasa por un flujo que calcula el SHA-256 y falla en la lectura que alcanza `size` si no coincide, de modo que `IBlobStore.PutAsync` nunca completa un objeto con otro contenido. Devuelve `HashMismatch` (decisión del usuario en la revisión del PR); la reserva `Pending` queda para el GC (0063), porque el puerto `IBlobIndex` no tiene una operación para soltarla, y el tamaño que dejó no se hereda: `ReserveAsync` sobre una `Pending` toma el tamaño nuevo y `ConfirmAsync` escribe el tamaño verificado. Con `size == 0` no se lee nada, así que se compara con el SHA-256 del contenido vacío antes de reservar. Si el motor vuelve sin leer el contenido porque el objeto ya existe, se acepta (`Stored`): el objeto guardado es el que se verificó cuando se guardó; una lectura parcial que no llega al final es `HashMismatch`. Replication puede seguir pasando su flujo verificador (§17.3).
- Orden dentro de la transacción (diferencia con los pasos 7 y 8 de §6.5): la Versión actual que deja de serlo se degrada (o se borra, con el versionado desactivado) **antes** de insertar la nueva, porque el índice único parcial de `IsCurrent` admite una sola actual por `File`. El resultado es el mismo.
- Los resultados que no son `Created` (`Unchanged`, `Superseded`, `BlobUnavailable`, `NameConflict`, `Invalid`) deshacen toda la transacción (así no queda un `File` vacío recién creado). Un `NodeInTrash` bajo el bloqueo y el agotamiento de reintentos (`Busy`) hacen lo mismo.
- `IStorageUnitOfWork` gana `WithSavepointAsync`: toma el *savepoint* antes de los bloqueos y, si la revalidación falla, vuelve a él (libera los bloqueos) y repite la búsqueda como mucho 3 veces; luego `Busy`.
- Eventos y auditoría: `NodeCreated` (tipo `file`) si el commit crea el `File`, `FileVersionCreated` y, si reemplaza, `FileVersionPurged` (motivo `Replaced`, con `AncestorIds`, `Name` y `WasCurrent`), publicados tras el commit; auditoría `storage.version.created` con `fileCreated`, `blobHash`, `size`, `isCurrent` y `deviceId`.
- **Nota para 0101 (E4):** `CommitVersionRequest.DeviceId` debe rellenarse desde la Sesión del Dispositivo, no desde el cuerpo de la petición; o bien la fachada exigirá `DeviceId == principal.PrincipalId` cuando el principal es un `Device`. 0055 no lo comprueba.
- **Pendiente para 0145 (E5, decisión D5):** `write` sobre el `File` existente, autorizado bajo su bloqueo. 0055 solo autoriza `write` sobre el padre.
- El resumen de la Versión actual de los `File` de un listado o de una búsqueda se lee en lote (`IFileVersionRepository.GetCurrentManyAsync`, 0140).

**Decisiones locales de 0056 (cuotas por Espacio y por usuario):**
- `CommitVersionResult` gana `QuotaExceeded(Scope)` (`space` o `user`; la API lo traduce a `507 quota_exceeded`). En el paso 5 de la transacción, cada contador (Espacio y después usuarios, por `Id` en texto ordinal) se suma con `TryAddAsync(scope, delta, quota)`; el primero que no cabe deshace la transacción entera, también el contador del Espacio ya sumado. El delta es el neto de `UsagePlan.ForAdmission` (0055), sin duplicar su lógica.
- Los umbrales salen de `UsageCounter.Evaluate`: el 80 % y el 100 % al cruzarlos con una Versión aceptada (`SetWarnedAsync` en la misma transacción; el evento se publica tras el commit) y el 100 % al rechazar, en una transacción aparte posterior con `SetWarnedAsync(…, 100)` condicional: solo publica `QuotaThresholdReached(100)` quien cambia la fila, así que hay un solo aviso con rechazos concurrentes. El `UsedBytes` del evento de un rechazo es el uso sin cambios. Cada rechazo se audita como `storage.quota.exceeded` (resultado `Denied`, `TargetId` = Espacio o usuario, `details`: `scope`, `usedBytes`, `quotaBytes`, `size`).
- `StorageQuotas` (Application, espacio de nombres `DeviceCloud.Storage.Application.Quota`) ofrece `GetMyStorage`, `GetUserStorage`, `SetUserQuota` y `RecomputeUsage`. Los de usuario siguen `StorageAdministrationPolicy` (rol y Sesión primero, después `404 user_not_found`, después la regla sobre el rol del usuario destino) y auditan cada denegación como `storage.access.denied`. `SetUserQuota` acepta una cuota por debajo del uso (solo bloquea Versiones nuevas) y rechaza una negativa con `invalid_quota`; audita `storage.quota.changed` con `previousQuotaBytes` y `quotaBytes` (`none` si no hay límite).
- `RecomputeUsage` recorre los contadores existentes (`IUsageCounterStore.ListScopesAsync`, nuevo) y trata cada uno en su propia `IStorageUnitOfWork.ExecuteAsync` (reintento de 40P01/40001): llama a `RecomputeAsync`, reajusta `WarnedThreshold` al nivel real del uso corregido (nulo sin cuota) llama a `RecomputeReservedAsync` en la misma unidad de trabajo (0102: `ReservedBytes` = suma de `RemainingBytes` de las reservas `Active` del ámbito) y audita `storage.usage.drift_corrected` (principal Sistema, `scopeType`, `driftBytes` con signo y `reservedDriftBytes`) si hay deriva en cualquiera de los dos. El fallo de un ámbito no aborta la pasada: se cuenta en `Failed` y se audita como `storage.usage.recompute_failed` (resultado `Failed`, `scopeType`, `error`); la cancelación sí se propaga. La planificación semanal es 0060.
- `IStorageQueries.GetUserStorageSummaryAsync` devuelve el uso y la cuota del usuario y sus Espacios `Active` (`SpaceStorageSummary`: `Id`, `Name`, `Kind` en minúsculas, `UsedBytes`, `QuotaBytes`). La papelera cuenta porque el contador solo baja al purgar. `GET /api/me/storage` y `GET /api/admin/users/{id}/storage` añaden `percent` (tope 100, `null` sin cuota).
- Sin `QuotaWarning` en `CommitVersionResult` (§3.3 lo citaba): el aviso viaja solo por el evento `QuotaThresholdReached`; ni Ingest ni Backup lo consumen, así que añadirlo al resultado no tiene lector.
- `WarnedThreshold` rancio: un umbral guardado por encima del nivel que tenía el uso antes del cambio (cuota subida, o rechazo de un fichero grande con el uso al 50 %, que guarda 100) tapaba el aviso del 80 %. `UsageCounter.Evaluate` lo baja primero a `min(guardado, nivel del uso previo)`; no se recalcula en `SetUserQuota`/`SetSpaceQuota`, que siguen sin tocar contadores.
- `ReportRejectionAsync` captura cualquier excepción salvo la cancelación (la auditoría, la transacción del aviso o un suscriptor): el resultado sigue siendo `QuotaExceeded` y el fallo se deja en la auditoría como `storage.quota.warning_failed` (resultado `Failed`, mejor esfuerzo). La capa Application no tiene logger, por eso se usa la auditoría.
- `SetUserQuota` lee el valor anterior con `IUserQuotaRepository.GetForUpdateAsync` (bloqueo asesor `pg_advisory_xact_lock` por usuario, porque una fila inexistente no se puede bloquear) dentro de la misma transacción que escribe, y formatea con `InvariantCulture`. `SetQuota` de un Espacio audita también `scope = space`, igual que el de usuario.
- **Nota para E4/E5:** el `507` deberá llevar `scope` (`space` o `user`) como extensión de Problem Details cuando Ingest (E4) o las rutas de subida/restauración (E5) lo expongan; hoy `QuotaExceeded(Scope)` lo transporta hasta la fachada, pero no hay endpoint HTTP que lo emita en E2.

**Decisiones locales de 0057 sobre §9.2 y §5.2:**
- `NodeContent` (`DownloadAsync`, `ListVersionsAsync`) es el caso de uso de `GET /api/nodes/{id}/content` y `GET /api/nodes/{id}/versions`. Orden: `node_not_found`, autorización, `not_a_file`, Versión (`version_not_found` si no existe o es de otro Nodo). La acción que se autoriza es **una sola**: `history` si el `versionId` es una Versión anterior de ese Nodo y `read` en cualquier otro caso (la actual, sin `versionId`, desconocida o de otro Nodo); en `versions`, `history`. Una Versión anterior exige **solo** `history`, sin `read` (§5.2, §12.4 y [authorization.md §2](authorization.md): permisos explícitos, sin implicaciones). Quien no tiene ni `read` ni `history` recibe el mismo `403` con cualquier `versionId`, así que no se filtra qué Versiones existen. Un superadmin en un Espacio ajeno deja una sola entrada `storage.superadmin.access` (con la acción comprobada) al bajar una Versión anterior.
- La descarga y el historial se **permiten sobre Nodos en la papelera**, sin `includeTrash` ni otra marca (§13.2, decisión del usuario U2: la papelera es de solo lectura). Los permisos se evalúan sobre su posición original.
- Un solo rango. `bytes=a-b`, `a-` y `-n` dan `206` con `Content-Range`; un rango que empieza pasado el final, un sufijo `-0` o cualquier rango de un fichero vacío dan `416 range_not_satisfiable` con `Content-Range: bytes */size`. Una cabecera `Range` con otra unidad, varios rangos o sintaxis inválida se **ignora** y se sirve el contenido entero (RFC 9110 §14.2). El tamaño es `FileVersion.Size`; `IBlobStore.OpenReadAsync` recibe el `ByteRange` y el flujo del motor se copia a la respuesta sin cargarlo en memoria.
- Cabeceras: `ETag: "<hash>"`, `Accept-Ranges: bytes`, `Content-Length`, `Content-Type: application/octet-stream`, `X-Content-Type-Options: nosniff` y `Content-Disposition: attachment; filename="<ASCII>"; filename*=UTF-8''<codificado>` con el formato de §12.4. El resto de cabeceras de §12.4 (CSP, `Cache-Control`, tipo deducido) llegan con E5. `If-Range` se admite: si está presente y no es exactamente el ETag fuerte (`"<hash>"`; una fecha o un ETag débil nunca coinciden), se ignora `Range` y se responde `200` con el contenido entero (RFC 9110 §13.1.5). No hay `If-None-Match` ni `HEAD`.
- `blob_missing`: el motor responde `BlobNotFoundException`; el caso de uso audita `storage.gc.blob_missing` (resultado `Failed`, con `hash` y `versionId`, principal = quien descargaba, no «Sistema»; se escribe con `CancellationToken.None` para que un cliente que corta no pierda la entrada) y lanza `BlobMissingException` (`500`, sin más detalle para el cliente); el adaptador registra el error con el hash, la Versión y el Nodo.
- `ListVersions` devuelve una `FileVersion` por elemento con una sola consulta (sin N+1: el autor es `{type: user|device|token, id, userId}`, sin resolver nombres), de la más nueva a la más antigua por la clave de §2.4.


**Decisiones locales de 0058 sobre §9.2, §2.4 y §6.4:**
- `VersionManagement` (`RestoreAsync`, `DeleteAsync`) es el caso de uso de ambos endpoints. Orden: `node_not_found`, autorización (antes de cualquier bloqueo, una denegación no retiene locks y deja `storage.access.denied` con la acción denegada), `not_a_file` (como en 0057: quien no tiene permiso no averigua si el Nodo es una carpeta), `confirmation_required` (solo `DeleteVersion`), y dentro de la transacción: bloqueo del Nodo del `File` `FOR UPDATE`, `node_in_trash` si ya no está activo, Versión, Blob y contadores. `DeleteVersion` comprueba `delete` y después `history`, cada uno explícito; una Versión de otro Nodo o inexistente da el mismo `404 version_not_found`. Un cuerpo ausente cuenta como `confirm: false`; `DeleteVersion` acepta también `?confirm=true`, con el mismo criterio que 0059 (el cuerpo manda si viene).
- La restauración **reutiliza** la lógica de `CommitVersion` (`VersionWriter`: bloqueo de Blobs, contadores con el delta neto de §2.6 y escritura de la Versión), no la duplica. Con el versionado desactivado la Versión restaurada reemplaza a la actual (se libera la actual, se publica `FileVersionPurged` con motivo `Replaced`). Si el Blob no está `Present`, responde `500 blob_missing` y audita `storage.gc.blob_missing`, como 0057. Un `507` lleva `scope` (`space` o `user`) y deja `storage.quota.exceeded` y el aviso del 100 %, igual que `CommitVersion`.
- `SourceMTime` de la Versión restaurada es `ahora`, pero **nunca menor o igual** que el de la actual (`max(ahora, SourceMTime de la actual + 1 µs)`, §12.6, Q89: `timestamptz` guarda microsegundos y un tick se perdería al guardar): con un reloj atrasado o una Versión con fecha futura, la restaurada seguiría siendo la mayor por la clave de §2.4 y por tanto la actual **(decisión local)**.
- `DeleteVersion` libera el tamaño en el contador del Espacio y en el del **autor de la Versión** (no de quien borra, §2.6), baja la referencia del Blob y publica `FileVersionPurged` con motivo `Manual`, `WasCurrent = false`, nombre y antepasados. La Versión actual no se puede borrar (`409 cannot_delete_current_version`) y esa comprobación se repite bajo el bloqueo del Nodo, por si un commit la promovió mientras esperaba. Auditoría: `storage.version.restored` (`restoredFromVersionId`) y `storage.version.deleted` (`blobHash`, `size`, autor).
- El Blob de la Versión a restaurar debe estar `Present`; si no (no debería ocurrir con una Versión que lo referencia) responde `blob_missing` (500, como la descarga).

### 9.3 Usuarios, cuotas y mantenimiento

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/me/storage` | - | `200 {usedBytes, quotaBytes, percent, spaces: [{id, name, kind, usedBytes, quotaBytes}]}` | `401` |
| `GET /api/admin/users/{id}/storage` | - | `200 {userId, usedBytes, quotaBytes, percent, spaces: [...]}` (como `GET /api/me/storage` más `userId`) | `403 user_not_manageable`, `404 user_not_found` |
| `PUT /api/admin/users/{id}/quota` | `{quotaBytes}` | `204` | `400 invalid_quota`, `403 user_not_manageable`, `404` |
| `POST /api/admin/users/{id}/spaces/reassign` | `{toUserId}` | `200 {reassignedSpaceIds}` | `400 invalid_target`, `403 user_not_manageable`, `403 cannot_take_ownership`, `403 owner_change_requires_superadmin`, `403 space_not_manageable` (E3, 0081; para un admin, las reglas del destino antes que `target_not_active` y que `space_not_manageable`), `404 user_not_found`, `409 user_not_deactivated`, `409 target_not_active`, `409 same_user`, `409 space_owner_changed` |

**`GET /api/me/storage` con una credencial con alcance** ([Q152](../research/05-preguntas-resueltas.md#q152)). Los totales (`usedBytes`, `quotaBytes`, `percent`, `reservedBytes`) son siempre los del usuario. Con un Token de cualquier tipo o una Sesión `OAuthClient`, `spaces` solo lista los Espacios propios cuya raíz puede leer (la misma regla que `GET /api/spaces`); una Sesión `OAuthClient` sin concesión no ve ninguno. Se decide por tipo de principal y de Sesión, no por la presencia de un alcance, y todo lo que no sea la Sesión `Pwa` del usuario se filtra. Las raíces se autorizan en bloque (`IAuthorizationQueries.AuthorizeManyAsync`); filtrar no es un acceso denegado: no se audita `storage.access.denied` ni `storage.superadmin.access`. La Sesión `Pwa` y `GET /api/admin/users/{id}/storage` no cambian.

`409 space_owner_changed` (E3): `PUT …/owner`, `DELETE /api/spaces/{id}` y `…/spaces/reassign` escriben de forma condicional sobre el propietario leído al empezar; si cambió entre medias, responden `409` sin aplicar nada, aunque la autorización no dependiera del propietario (authorization.md §7.6).
| `POST /api/admin/storage/maintenance/{kind}` | - | `202 {runId}` | `403`, `404` (tipo desconocido), `409 maintenance_already_running` |
| `GET /api/admin/storage/maintenance` | `?kind=` | `200 [MaintenanceRun]` | `403` |

**Implementado en 0060.** `kind` es `retention`, `trash-purge` (0062), `gc` (0063), `space-deletion` (0068), `reservations` (0102), `usage` o `reconcile` (`404 maintenance_kind_not_found` si no; `gc` ya existe desde 0063). Ambas rutas son de `superadmin` con Sesión interactiva (`Pwa`): un admin recibe `403 superadmin_required` y un Token o una Sesión no interactiva `403 interactive_session_required`, con `storage.access.denied`. `POST` devuelve `202 {runId}` con la fila ya en `Running` y audita `storage.maintenance.triggered`; si el tipo ya corre, `409 maintenance_already_running`. Cada `MaintenanceRun` se serializa como `{id, kind, startedAt, finishedAt, status, stats, errorCode}`, con `kind` en los nombres de la API (`retention`, `usage`, `reconcile`). Un `?kind=` desconocido en el `GET` da `404 maintenance_kind_not_found`, igual que el `POST`.

Códigos HTTP **(decisión local)**: `507 quota_exceeded` (Insufficient Storage, como Nextcloud); `503 blob_unavailable` con `Retry-After` en las fachadas que lo propagan a E4; `503 storage_busy` con `Retry-After` cuando se agotan los reintentos por interbloqueo o serialización (§6.4), en cualquier endpoint de Storage.

MCP: E2 no expone tools. Las de ADR-0009 sobre el árbol (`list_nodes`, `get_versions`, `restore_version`, `delete_node`…) se especifican en E8 sobre estos casos de uso.

## 10. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio | Nombres (tabla de casos: NFC, mayúsculas, `.`/`..`, controles, longitud) y propiedad "normalizar es idempotente"; reglas del árbol; **propiedad** de `NodeClosure` con secuencias aleatorias de crear y mover (la clausura coincide siempre con la calculada desde `ParentId`, nunca hay ciclos); **propiedad** de la Versión actual (independiente del orden de llegada, siempre la de clave mayor); **propiedades** de retención (nunca la actual, como mucho `MaxVersions` no actuales, nada más viejo que `MaxAgeDays`); herencia de la política; aritmética de cuotas y umbrales | `tests/Unit` |
| Aplicación | Cada caso de uso con fakes de puertos: camino feliz, cada código de error, permiso denegado (con la política provisional) y auditoría emitida; manejadores de eventos idempotentes | `tests/Unit` |
| Contrato | Suite abstracta de `IBlobStore` (de 0001, ampliada en 0046) heredada por FileSystem y S3 (perfiles SeaweedFS y RustFS) | `tests/Contracts` |
| Propiedades del GC | **Modelo con operaciones concurrentes** (reservar, PUT y confirmar Blob, confirmar Versión, purgar, retención, mark, sweep, reservas abandonadas, objetos sueltos, avance del reloj), incluido el intercalado explícito sweep/PUT de §6.9 contra la implementación real con PostgreSQL (Testcontainers) y el adaptador FileSystem: nunca se borra un Blob referenciado, toda Versión confirmada sigue siendo legible, todo huérfano pasada la gracia acaba borrado | `tests/Integration` (CsCheck) |
| Integración | Repositorios y migraciones con PostgreSQL; unicidad de nombres y `NodeClosure` bajo concurrencia; protocolo de bloqueo y orden global de §6.4 (alta de Versión o creación de carpeta contra envío a la papelera, mover contra papelera, restaurar contra purga, alta de Versión contra purga, retención, purga y mark solapados) sin `500` y con reintento ante `40P01`; contadores de uso con commits concurrentes (sin superar la cuota); flujos HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem; trabajos de mantenimiento; manejadores de eventos de Identity | `tests/Integration` |
| Arquitectura | `Storage.Domain` sin EF Core ni ASP.NET Core; Storage solo usa `Identity.Contracts`, `Audit.Contracts` y `Authorization.Contracts` de otros módulos; la autorización provisional solo usa `Storage.Contracts` e `Identity.Contracts`; los adaptadores de BlobStore solo referencian Storage | `tests/Architecture.Tests` |
| E2E | Ninguno en E2 (sin pantallas). E5 cubre el explorador ([pwa.md §11](pwa.md#11-estrategia-de-tests-adr-0017)); los tests de servidor de E5 están en §12.10 | - |

## 11. Dependencias abiertas

| Pregunta | Efecto en E2 |
|---|---|
| [Q8](../research/05-preguntas-resueltas.md#q8) | Resuelta: `Storage.Contracts` contiene los DTOs de entrada y salida de los casos de uso, las fachadas públicas y los eventos publicados (sin entidades, sin puertos de salida, sin referencias a otras capas del módulo) |
| [Q9](../research/05-preguntas-resueltas.md#q9) | Resuelta: en `Shared/DeviceCloud.Contracts` van solo los DTOs que consumen los clientes .NET, es decir, el protocolo de backup (manifiestos, Ejecuciones, Jobs para el agente y tus), sin referencias a código de servidor; los DTOs de la API REST de Storage, que solo usa la PWA, siguen en `DeviceCloud.Api`. El protocolo de backup es de E4 |
| [Q24](../research/05-preguntas-resueltas.md#q24) | Resuelta en E3: los `scopeNodeIds` de un Token se evalúan en E2 (§5.1) y su validación en la emisión la añade el issue 0088 |
| E4 ([backup.md §12.1](backup.md#121-storage-issues-01000103)) | Amplía el contrato con las reservas de cuota (§2.7, §6.15) y las consultas del protocolo de backup (§3.3), en los issues 0100–0103. [Q71](../research/05-preguntas-resueltas.md#q71) (prueba de posesión de `link`, [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)) y [Q80](../research/05-preguntas-resueltas.md#q80) (garantía de la reserva) están resueltas tal como se aplicaron |
| P1 y P2 del issue 0001 | Semántica de "no encontrado" y listado del motor: se mantiene la propuesta hasta que S1 concluya ([Q46](../research/05-preguntas-resueltas.md#q46), resuelta con esa condición) |
| E5 (§12) | Mover entre Espacios ([Q38](../research/05-preguntas-resueltas.md#q38)), filtrado por `read` ([Q55](../research/05-preguntas-resueltas.md#q55)), búsqueda, tickets de descarga, ZIP, conflictos de nombre y capacidad del almacén. Resueltas por el usuario (2026-11-07): [Q86](../research/05-preguntas-resueltas.md#q86) (anti-blanqueo al mover: confirmada), [Q87](../research/05-preguntas-resueltas.md#q87) (`delete` en el origen: se exige al mover entre Espacios), [Q88](../research/05-preguntas-resueltas.md#q88) (tickets cortos, revisión del PR #12), [Q89](../research/05-preguntas-resueltas.md#q89) (la subida interactiva con «nueva Versión» siempre queda como actual), [Q90](../research/05-preguntas-resueltas.md#q90) (`404` frente a `403`: confirmada) y [Q92](../research/05-preguntas-resueltas.md#q92) (capacidad con S3 «no disponible»: confirmada) |

## 12. Ampliaciones de E5

> **Ampliado por E5** (issues [0139](../../issues/05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md)–[0145](../../issues/05-pwa/0145-resolver-conflictos-de-nombre-al-crear-versiones-y-consultar-rutas.md), [0178](../../issues/05-pwa/0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md), [0150](../../issues/05-pwa/0150-exponer-los-datos-del-panel-de-salud.md), [0173](../../issues/05-pwa/0173-probar-los-intercalados-del-movimiento-entre-espacios.md) y [0176](../../issues/05-pwa/0176-medir-el-rendimiento-de-listados-filtrados-busqueda-y-zip.md)). Decisiones del usuario para E5 (2026-11-07): mover entre Espacios ([Q38](../research/05-preguntas-resueltas.md#q38)), filtrar y recortar por `read` ([Q55](../research/05-preguntas-resueltas.md#q55)), búsqueda por nombre con índice trigram, descarga de carpetas en ZIP, vista previa con el contenido servido de forma segura y conflictos de nombre al subir desde la PWA ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)). Lo que no sale de esas decisiones está marcado como **(decisión local)** o **propuesta local**.

### 12.1 Mover Nodos entre Espacios (Q38)

Sustituye a `409 cross_space_move_not_supported` de E2 (§2.2): `PATCH /api/nodes/{id}` con un `parentId` de otro Espacio mueve el subárbol. Sigue siendo un **movimiento atómico de metadatos**: no toca Blobs ni Versiones.

**Reglas** (decisión del usuario salvo lo marcado):
1. **Permisos**: `move` **y `delete`** sobre el Nodo y `write` sobre el destino (**decisión del usuario en [Q87](../research/05-preguntas-resueltas.md#q87), resuelta, 2026-11-07**: sacar el contenido de su Espacio, y de su cuota, se parece a borrarlo). Dentro de un mismo Espacio no cambia nada: `move` sobre el Nodo y `write` sobre el destino (Q54). Si se deniega `delete`, `403 node_action_denied` con la regla del `404` de §12.2 (sin `read`, `404 node_not_found`) y auditoría `storage.access.denied` con la acción `delete`. Las dos decisiones (`move` y `delete`) se toman antes de la transacción, con la ventana aceptada de authorization.md §5.5.
2. **`DeviceRoot`**: no se mueven entre Espacios un `DeviceRoot` ni un Nodo que esté dentro de un `DeviceRoot`. Tampoco un Nodo que **contenga** un `DeviceRoot`, porque lo arrastraría **(consecuencia aplicada por el agente)**. Y tampoco se mueve nada desde otro Espacio **hacia dentro** de un `DeviceRoot` (el destino es un `DeviceRoot` o un descendiente de uno) (**decisión del usuario D4, 2026-11-07, revisión del PR #12**). → `409 device_root_cross_space_move`. Dentro del mismo Espacio no cambia nada (Q44).
3. **Anti-blanqueo** (regla 4 de [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md), restricción de Q38): un admin no puede sacar un subárbol de un Espacio que alcanza por asignación hacia uno que conserve por otra vía. Regla **confirmada por el usuario ([Q86](../research/05-preguntas-resueltas.md#q86), resuelta, 2026-11-07)**: si la decisión de `move` **o la de `delete`** sobre el Nodo (regla 1) tiene base `AdminAssignment`, el Espacio destino debe tener **el mismo propietario actual** que el de origen; si no, `403 move_requires_superadmin`. En la práctica las dos decisiones tienen la misma base, porque las bases `Owner`, `AdminAssignment` y `Superadmin` cubren todas las acciones; mirar las dos evita depender de ello **(decisión local, Q87)**. Cubre los dos casos de Q38 (destino propio del admin o de un usuario que tiene asignado) y también un destino ajeno donde el admin tenga `write` por ACL. El superadmin (base `Superadmin`, solo en `Pwa`) puede mover, auditado. Quien mueve con base `Owner` o `Acl` no tiene esta restricción.
4. **Cuota**: el **tamaño lógico del subárbol** (`S` = suma de `Size` de todas las Versiones de sus Nodos, también los que están en la papelera, que siguen contando, §2.6) tiene que caber en el Espacio destino: `UsedBytes + ReservedBytes + S ≤ QuotaBytes` de `UsageCounter(Space, destino)`. Si no, `507 quota_exceeded` con `scope = space`, `requiredBytes` y `availableBytes`. Si cabe, en la **misma transacción** se resta `S` del contador del Espacio de origen y se suma al del destino. La **cuota de usuario no cambia** (cada Versión sigue contando para quien la subió). La cuota se comprueba también para el superadmin **(decisión local)**. Los umbrales del 80 % y el 100 % se recalculan en los dos contadores (§2.6).
5. **Reservas de cuota (E4)**: ninguna reserva se mueve. Las Ejecuciones de backup escriben bajo `DeviceRoot`, que no se mueven entre Espacios, así que ninguna reserva activa queda ligada a Nodos que cambien de Espacio.
6. **Versionado y papelera**: si la política de versionado efectiva en el destino es más estricta, o si el destino tiene menos `TrashDays` y el subárbol tiene Nodos en la papelera que caducarían antes **(lo segundo: decisión local)**, la petición sin `confirm` responde `409 confirmation_required` con `affectedVersions` y `affectedTrashedNodes`, y no cambia nada (mismo criterio que §2.5).
7. **Lo que viaja**: las ACEs del Nodo y de su subárbol, sus marcas «sin herencia» y sus overrides de versionado (todos ligados al `NodeId`). Lo heredado pasa a ser lo del destino (authorization.md §5.3). Los admins asignados al Espacio de origen dejan de alcanzar el subárbol y los del destino pasan a alcanzarlo.
8. **Tamaño máximo**: como mucho `CrossSpaceMoveMaxNodes` Nodos (100 000, **propuesta local**, configuración) → `409 move_too_large`, para que una sola transacción no bloquee un árbol enorme. Se cuenta dos veces: antes de bloquear nada (recuento acotado a máximo + 1, `INodeRepository.CountSubtreeAsync`, **después de autorizar** y después de la regla 3) y otra vez bajo los bloqueos, que es la que decide **(decisión local)**. Un árbol demasiado grande responde así sin bloquear el Espacio, y ese rechazo precede a las demás reglas del árbol.
9. **Purga en curso**: si el subárbol contiene una raíz de papelera con `PurgeStartedAt` → `409 purge_in_progress` **(decisión local)**, para que un lote de purga no descuente del contador de un Espacio que ya no es el suyo.
10. Un Espacio de origen o destino en `Deleting` → `409 space_deleting`.

**Flujo** (una transacción, orden global de §6.4):
1. Autorización antes de la transacción: `move` y `delete` sobre el Nodo (guardando la base de las dos decisiones) y `write` sobre el destino; regla 3.
2. Nivel 1: `LockTreeAsync` de **los dos** Espacios, en orden ascendente de `SpaceId`.
3. Nivel 2: filas `Space` de los dos con `FOR SHARE`, en orden de `Id`; ambos `Active`. Como el cambio de propietario bloquea la fila `Space` con `FOR UPDATE`, bajo este bloqueo se **releen los dos propietarios y se repite la regla 3** con las bases de las decisiones del paso 1: si la base era `AdminAssignment` y los propietarios ya no coinciden, `403 move_requires_superadmin` y nada cambia (revisión del PR #12, B4). Así un cambio de propietario entre la autorización y el bloqueo no abre la vía de blanqueo.
4. Nivel 3: subárbol de origen `FOR UPDATE` y destino `FOR SHARE` con `LockNodesInOrderAsync`. Bajo los bloqueos se comprueba que el `SpaceId` de los Nodos bloqueados sigue siendo el de los Espacios bloqueados en el paso 2 (regla general de §12.11; si no, *savepoint* y reintento), se repiten las comprobaciones de §6.4 (destino activo, no descendiente, nombre, profundidad), las reglas 2, 8 y 9, y se calcula `S` con una sola consulta sobre las Versiones del subárbol: con los Nodos bloqueados no pueden entrar Versiones nuevas (`CommitVersion` bloquea el `File` y su padre).
5. Regla 6 (`confirmation_required`).
6. Nivel 5: los dos `UsageCounter(Space)` en orden de clave: `TryAddAsync(destino, S)` con la regla de admisión de §2.7 (si no cabe, `quota_exceeded` y se deshace) y `SubtractAsync(origen, S)`.
7. `UPDATE Node SET SpaceId = destino` de todo el subárbol, reescritura de `NodeClosure` (§6.4) y `ParentId`/`Name`.
8. Tras el commit: `NodeMoved` con `OldSpaceId` y `NewSpaceId` (campos nuevos y aditivos), `QuotaThresholdReached` si aplica, auditoría `storage.node.moved` con `SpaceId` = origen y `Details = {crossSpace: true, fromSpaceId, toSpaceId, movedNodes, bytes}`, más una segunda entrada `storage.node.moved_in` con `SpaceId` = destino (mismos detalles), para que la vean los admins de los dos Espacios (authorization.md §8.4) **(decisión local)**, y, con base `Superadmin`, `storage.superadmin.access`.

**Implementado (0143, `NodeMoves`)**: se autoriza `move`, `delete` (entre Espacios) y `write` en el destino antes de evaluar nada de él; sin `delete`, un destino ilegible responde `404 node_not_found`. Las reglas 2, 3, 8, 9, 6 y 4 se evalúan bajo los bloqueos (la 3 y la 8, además, antes de tomarlos); si al bloquear son dos Espacios y no se autorizó `delete`, se repite desde la autorización (`concurrent_update` al agotar los intentos). `INodeRepository.GetSubtreeTransferAsync` devuelve en una consulta el número de Nodos, los bytes de todas las Versiones, los Nodos en la papelera y si hay una purga en curso; `MoveAsync` cambia `SpaceId` del subárbol por conjuntos. Quien bloquea Nodos sin el bloqueo de árbol comprueba además, ya con la fila bloqueada, el estado del Espacio en que está (fuera del orden de niveles de §6.4; un interbloqueo se reintenta). `409 confirmation_required` lleva `affectedTrashedNodes` solo entre Espacios.

**Requisito para el resto de Storage** **(decisión local)**: hasta E5 el Espacio de un Nodo era inmutable. Desde E5, toda operación que cargue o descargue un contador (`CommitVersion`, restaurar, borrar una Versión, retención, purga) y `ReserveQuotaAsync` leen el `SpaceId` del Nodo **después** de bloquearlo, no antes, y las operaciones con `LockTreeAsync` revalidan el Espacio bloqueado (§12.11). Lo implementa el issue [0178](../../issues/05-pwa/0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md) y lo comprueba 0173.

**Jobs cuyo destino se mueve** (revisión del PR #12, N6): con la regla 2, un `DeviceRoot` nunca cambia de Espacio, así que `BackupJob.SpaceId` y `DeviceRootNodeId` siguen siendo correctos sin manejador. `TargetFolderNodeId` (la carpeta que eligió el usuario) solo puede cambiar de Espacio si el `DeviceRoot` reutilizado está fuera de ella (Q72): Backup no lo usa para escribir, solo para mostrarlo y para validar un cambio de destino al editar el Job, que se autoriza de nuevo. Se documenta en [backup.md §14.5](backup.md#145-jobs-cuyo-destino-se-mueve-a-otro-espacio) y no hace falta manejador.

**Consecuencia documentada** (decisión del usuario en Q87: `move` + `delete` en el origen y `write` en el destino): quien tiene `move` y `delete` sobre un subárbol ajeno y `write` en un Espacio suyo puede llevárselo, y el propietario de origen deja de tenerlo; con solo `move`, no. De las plantillas, Editor y Gestor incluyen las dos acciones; la PWA avisa al conceder `move` y `delete` juntos (0162).

### 12.2 Listados filtrados, migas recortadas y `404` en lecturas sin acceso (Q55)

Decisión del usuario: el servidor oculta en los listados los hijos sin `read` y las migas muestran «…» en lugar de los antepasados que no se pueden leer. A lo compartido se llega por «Compartido conmigo» (`GET /api/me/shared`, issue 0087). Sustituye a lo dicho en authorization.md §5.3 («E3 no cambia los listados»).

- **`ListChildren`** devuelve solo los hijos activos sobre los que el principal tiene `read`, evaluados con `IAuthorizationQueries.AuthorizeManyAsync` (0094). **Atajo** **(decisión local)**: si la decisión de `read` sobre la carpeta tiene base `Owner`, `Superadmin` o `AdminAssignment`, todos los hijos son legibles (esas bases cubren el Espacio entero, son inmunes a `deny` y la carpeta ya pasó los filtros de Token o Dispositivo, cuyo alcance es un subárbol) y no se evalúan uno a uno.
- **Paginación**: el cursor sigue siendo por `NormalizedName`. El servidor lee candidatos por bloques de `limit`, filtra y sigue hasta reunir `limit` visibles o haber examinado `ListFilterMaxScan` candidatos (5000, **propuesta local**); entonces devuelve lo reunido (quizá menos de `limit`, o ninguno) con `nextCursor` apuntando al último examinado. La respuesta no dice cuántos se ocultaron.
- **Cursor opaco de verdad** (revisión del PR #12, B1): como el último examinado puede ser un hijo oculto, el cursor nunca lleva su nombre en claro. Se cifra y autentica con `IDataProtector` (Data Protection de ASP.NET Core, ya en el stack por Q28) con un propósito por ruta (`Storage.Cursor.Children`, `.Search`, `.Trash`) e incluye el usuario, el Nodo o Espacio de la consulta y una caducidad (1 h, **propuesta local**). Un cursor manipulado, de otro usuario, de otra consulta o caducado responde `400 invalid_cursor`. Vale para `ListChildren`, la búsqueda (§12.3) y la papelera.
- **Migas** (`GET /api/nodes/{id}`): `path` lleva cada antepasado legible como `{id, name}` y sustituye cada tramo consecutivo de antepasados sin `read` por un único `{hidden: true}`, sin id ni nombre **(formato: decisión local)**. `parentId` es `null` si el padre no es legible. El propio Nodo tiene que ser legible (si no, `404`).
- **Papelera**: `GET /api/spaces/{id}/trash` ya filtra cada entrada por `read`; desde E5, su `originalPath` se recorta con la misma regla.
- **Búsqueda** (§12.3), **ZIP** (§12.5) y miniaturas siguen la misma regla: nada que el principal no pueda leer aparece por su nombre ni por su ruta.
- **`404` en lugar de `403`** (**confirmado por el usuario: [Q90](../research/05-preguntas-resueltas.md#q90), resuelta, 2026-11-07**): en los endpoints de Nodos, de contenido, de miniaturas, de Versiones y de la papelera, si al principal se le deniega la acción **y además no tiene `read`** sobre el Nodo, la respuesta es `404 node_not_found` (o `404 version_not_found`), la misma que si no existiera. Si tiene `read` pero no la acción, `403 node_action_denied`, como hasta ahora. `GET /api/spaces/{id}` sin `read` sobre el Nodo raíz responde `404 space_not_found`. La auditoría `storage.access.denied` se sigue registrando con el motivo real. Las operaciones globales de Espacios y usuarios (`space_not_manageable`, `user_not_manageable`) no cambian.
- **Rutas alineadas con la regla** (revisión del PR #12, N4): la misma regla se aplica a todo identificador de Nodo que llega en una petición, no solo al de la ruta:
  - `GET /api/nodes/{id}/permissions/mine`: sin ningún permiso sobre el Nodo responde `404 node_not_found` (en E3 devolvía la lista vacía, que distinguía «existe sin acceso» de «no existe»).
  - `PATCH /api/nodes/{id}` con `parentId`: si se deniega `write` sobre el destino y tampoco hay `read`, `404 node_not_found`.
  - `POST` y `PUT /api/backup/jobs` con `targetFolderId`: igual, `404 node_not_found` ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes), issue 0148).
  - `GET /api/nodes/{id}/acl`, sus mutaciones y `GET /api/nodes/{id}/permissions`: sin `read`, `404`; con `read` y sin `share` ni `admin`, `403` ([authorization.md §14.2 bis](authorization.md#142-bis-regla-del-404-en-las-rutas-de-authorization-revisión-del-pr-12-n4)).
  - `POST /api/uploads/interactive` y `POST /api/nodes/{id}/path-lookup`: sin `write` ni `read`, `404`.
  No hay excepciones: cualquier ruta nueva que reciba un `nodeId` usa el traductor común de 0139.
- **Rendimiento**: con el atajo, el coste solo aparece para quien accede por ACL o con un Token. Objetivo único de E5 (**propuesta local**, revisión del PR #12, N9): `ListChildren` de 500 hijos evaluados uno a uno, **p95 ≤ 150 ms** de extremo a extremo en el servidor; incluye la autorización en lote de 0094 (`AuthorizeManyAsync` de 500 Nodos, p95 ≤ 100 ms), que es un objetivo de E3 sobre una parte del camino, no otro objetivo del listado. Lo mide 0176; si no se cumple, se reabre [Q56](../research/05-preguntas-resueltas.md#q56) (caché global).

### 12.3 Búsqueda por nombre

Decisión del usuario: búsqueda por nombre («contiene») dentro de un Espacio o de una carpeta, con un índice trigram de PostgreSQL y resultados filtrados por `read`; sin búsqueda de contenido.

- `GET /api/nodes/{id}/search?q=&cursor=&limit=`: busca en los descendientes activos del Nodo `id` (para todo un Espacio, su Nodo raíz). Exige `read` sobre `id` (regla del `404` de §12.2).
- `q` se normaliza como `NormalizedName` (NFC y mayúsculas invariantes, §2.3) y se busca con «contiene» sobre `NormalizedName`, con los comodines de `LIKE` (`%`, `_`) y el carácter de escape escapados. Longitud de `SearchMinChars` a 100 caracteres tras normalizar (`400 search_query_too_short` con `minChars` / `400 search_query_too_long`): con menos de 3 el índice trigram no ayuda, así que `SearchMinChars` vale 3 y su rango es 3–10 **(propuesta local; rango corregido en la revisión del PR #12, N10)**. La PWA lee el valor de `GET /api/storage/limits` (cualquier Sesión `Pwa`: `{searchMinChars, zipMaxFiles, zipMaxBytes}`) en lugar de fijarlo en su código.
- Índice: migración con `CREATE EXTENSION IF NOT EXISTS pg_trgm` (extensión de confianza desde PostgreSQL 13: la crea el propietario de la base sin ser superusuario; incluida en la imagen oficial) y un índice GIN `gin_trgm_ops` sobre `Node.NormalizedName`, parcial para `State = Active`. El subárbol se acota con `NodeClosure (AncestorId = id)`.
- Orden por (`NormalizedName`, `Id`) con cursor opaco (§12.2); `limit` ≤ 100. Filtro de `read` igual que en `ListChildren` (con su atajo); como mucho `SearchMaxScan` candidatos examinados por petición (2000, **propuesta local**), con página parcial y `nextCursor`.
- Cada resultado: `{id, kind, name, parentId?, path, current?: {size, uploadedAt}}`, con `path` desde el Nodo `id` hasta el padre del resultado, recortado como las migas.
- Las búsquedas no se auditan (son lecturas), salvo el acceso del superadmin a Espacios ajenos (`storage.superadmin.access`, agregado).

### 12.4 Contenido servido de forma segura y tickets de descarga

Decisión del usuario: el contenido de usuario se sirve de forma que un HTML o un SVG subido no ejecute nada en el origen de la PWA (CSP restrictiva, `nosniff`, `Content-Disposition` adecuado). La PWA guarda el access token solo en memoria, así que un `<video>`, un `<audio>`, el visor de PDF del navegador o una descarga no pueden enviar la cabecera `Authorization`. Para ellos, Storage emite **tickets de descarga** (**confirmado por el usuario: [Q88](../research/05-preguntas-resueltas.md#q88), resuelta, 2026-11-07**).

**Término**: un **ticket de descarga** es un identificador aleatorio de un solo propósito que da acceso de solo lectura a **un** contenido (una Versión de un `File`, o un ZIP preparado) durante poco tiempo, ligado a la Sesión que lo pidió. No es un Token: no tiene scopes, no sirve para otra cosa y no se guarda en la base de datos.

- `POST /api/nodes/{id}/content-tickets` `{versionId?, disposition: inline|attachment}` (solo Sesión `Pwa`; si no, `403 interactive_session_required`): exige `read` (Versión actual) o `history` (anterior), con la regla del `404`. Responde `201 {url: "/api/content/<ticket>", disposition, contentType, expiresAt}`. Si se pide `inline` para un tipo que no está en la lista blanca, el ticket se emite como `attachment`.
- **Ticket**: 256 bits de `RandomNumberGenerator` en base64url. Se guarda solo su SHA-256 en un almacén **en memoria** (`IContentTicketStore`; el servidor es un único proceso; un reinicio los invalida) con el principal, la Sesión, el Nodo, la Versión, la disposición, el tipo, la fecha de creación y el último uso **(decisión local)**. Caducidad (**decisión del usuario D3, 2026-11-07, revisión del PR #12: tickets cortos**):
  - `attachment` (descarga de un fichero) y ZIP: **de un solo uso**; el ticket se consume con el primer `GET` (un `HEAD` no lo consume) y caduca si ese `GET` no empieza en `ContentTicket:AttachmentStartTimeout` (60 s). Una descarga cortada no se reanuda con el mismo ticket: la PWA pide otro.
  - `inline` (vista previa): `ContentTicket:IdleTimeout` sin uso (10 min, **propuesta local**) y **vida máxima de 1 h** (`ContentTicket:InlineMaxLifetime`). Si un vídeo o un audio dura más, la PWA pide otro ticket al recibir `404 content_ticket_invalid` y sigue desde la misma posición ([pwa.md §7](pwa.md#7-vista-previa-y-descargas-seguras)).
  - Como mucho `ContentTicket:MaxPerSession` (256) por Sesión; al superarlo se descarta el más antiguo.
- `GET|HEAD /api/content/{ticket}` (sin cabecera `Authorization`: el ticket es la credencial): busca el ticket en tiempo constante; si no existe o caducó, `404 content_ticket_invalid`. En **cada** petición vuelve a comprobar que la Sesión sigue activa (`IIdentityQueries.IsSessionActiveAsync`, aditivo en E5, [identity.md §12](identity.md#12-ampliaciones-de-e5)) y vuelve a autorizar `read` o `history` con el principal guardado (si se deniega, `404 content_ticket_invalid` y el ticket se borra). Así una revocación de la Sesión o de una ACE corta también una reproducción en curso en su siguiente petición de rango. Admite `Range` (`206`, `416`), `If-Range` y `ETag` = hash.
- **Tipos inline** (lista blanca, **decisión local**): el tipo se deduce de los **primeros bytes del Blob** en el servidor (nunca del nombre ni de lo que diga el cliente): JPEG, PNG, GIF, WebP; PDF (`%PDF-`); MP4/MOV/M4A (`ftyp`), WebM/Matroska, Ogg, MP3, WAV y FLAC. SVG, HTML, XML y cualquier otro tipo se sirven siempre como `application/octet-stream` con `attachment`.
- **Cabeceras** en `GET /api/content/{ticket}` y en `GET /api/nodes/{id}/content` (que sigue existiendo con `Authorization` para clientes de API):
  - `X-Content-Type-Options: nosniff`, `Cross-Origin-Resource-Policy: same-origin`, `Referrer-Policy: no-referrer`, `Cache-Control: private, no-store`.
  - `Content-Security-Policy: default-src 'none'; frame-ancestors 'self'; sandbox` para todo, **salvo** el PDF inline, que va sin `sandbox` porque algunos visores de PDF de los navegadores no funcionan en un documento aislado; el PDF se sirve con su tipo deducido de los bytes y `nosniff`, así que no se interpreta como HTML. Si un navegador objetivo no muestra el PDF, se descarga; no se relaja la CSP sin preguntar.
  - `Content-Disposition: inline|attachment; filename="<ASCII>"; filename*=UTF-8''<codificado>`. El nombre ASCII sustituye por `_` los caracteres no ASCII, las comillas, `\`, `/`, `;` y los de control (incluidos CR y LF), para que un nombre de fichero no pueda inyectar cabeceras.
- La ruta `/api/content/*` se **redacta** en los logs y en las trazas (sin el ticket), con la misma convención que los secretos de 0011 **(decisión local)**.
- **Proxy inverso** (nota a [ADR-0018](../adr/0018-exposicion-red.md), sin editarlo; decisión del usuario D3): el ticket viaja en la **ruta** de `/api/content/{ticket}` (no hay *query*). El proxy del perfil Internet (Caddy, issue 0012) **no** debe registrar la ruta ni la *query* de las peticiones a `/api/content/*`; la configuración que lo hace está en la [guía de despliegue](../../deploy/README.md#proxy-inverso-y-tickets-de-descarga). Lo mismo vale para cualquier proxy que ponga el usuario.
- Las miniaturas (`GET /api/nodes/{id}/thumbnail`) son WebP generados por el servidor: la PWA las pide con `Authorization` y las muestra como objeto local. Llevan `nosniff` y `image/webp`.

> **Implementado en 0141**: el puerto es `IContentTicketStore` (`Storage.Application`) con `InMemoryContentTicketStore`; la clave es el SHA-256 del ticket. `expiresAt` es el límite absoluto (`AttachmentStartTimeout` para `attachment`, `InlineMaxLifetime` para `inline`; la inactividad puede cortar antes). Un `POST` sin `disposition` o con un valor desconocido responde `400 invalid_request`. En cada `GET`/`HEAD` se relee el usuario (debe seguir `Active`) y se autoriza con su rol actual, no con el que tenía al emitir el ticket. `HEAD` ignora `Range`. El `404 content_ticket_invalid` tiene un cuerpo constante, sin `traceId`. Las marcas `ftyp` admitidas son solo las de vídeo y audio MP4, MOV y M4A (HEIC, HEIF, AVIF y 3GP se descargan).

### 12.5 Descarga de carpetas en ZIP

Decisión del usuario: ZIP **sin compresión** en **streaming** con los ficheros legibles; límite configurable; para más, el export de [ADR-0019](../adr/0019-export-disco-externo.md) (E10).

- `POST /api/nodes/{id}/zip-tickets` (Sesión `Pwa`) sobre un `Folder`, `DeviceRoot` o Nodo raíz con `read` (regla del `404`): recorre el subárbol por niveles en una transacción de solo lectura `REPEATABLE READ`, con la regla de §12.2: solo entra en las carpetas legibles e incluye los `File` activos legibles con su Versión actual. Para en cuanto supera `Storage:Zip:MaxFiles` (10 000) o `Storage:Zip:MaxBytes` (20 GiB), **propuestas locales** del usuario, ajustes de negocio ([settings.md §2](settings.md#2-catálogo-de-ajustes)): `413 zip_too_large` con `{fileCount, totalBytes, maxFiles, maxBytes}` (los dos primeros como «al menos») y la sugerencia del export. Si cabe, emite un ticket de tipo ZIP con la lista preparada (rutas, hashes, tamaños y fechas), de **un solo uso** y que caduca si no empieza en `ContentTicket:AttachmentStartTimeout` (60 s), como todo ticket `attachment` (decisión del usuario D3).
- **Límite de examen** (revisión del PR #12, N3): el recorrido para en cuanto ha examinado `Zip:MaxScan` Nodos (50 000, **propuesta local**, configuración), legibles o no, para que una carpeta con millones de Nodos no legibles no cueste un recorrido completo: `413 zip_scan_limit_exceeded` con `{scanned, maxScan}` y la misma sugerencia del export. Responde `201 {url, fileCount, totalBytes, expiresAt}`.
- `GET /api/content/{ticket}` de un ticket ZIP: `application/zip`, `attachment; filename="<carpeta>.zip"`, sin `Range`. Escribe con `System.IO.Compression.ZipArchive` sobre el cuerpo de la respuesta (flujo no posicionable: descriptores de datos), `CompressionLevel.NoCompression`, nombres en UTF-8 y Zip64 cuando haga falta; sin dependencias nuevas. Para cada fichero, `IBlobStore.OpenReadAsync` y copia. Las carpetas legibles vacías van como entradas de directorio. La fecha de cada entrada es `SourceMTime`, limitada al rango de fechas del formato.
- **Nombres dentro del ZIP**: cada segmento sale de un nombre de Nodo (sin `/`, `.` ni `..`, §2.3), pero E2 admite `\` y otros caracteres no válidos en Windows. Para que extraer el ZIP no pueda escribir fuera de la carpeta destino, se sustituyen por `_` los caracteres `\ / : * ? " < > |` y los de control, se quitan puntos y espacios finales, se antepone `_` a los nombres reservados de Windows (`CON`, `NUL`, `COM1`…) y las colisiones tras sustituir reciben ` (n)` **(decisión local)**.
- **Límites de concurrencia** (configuración, **propuestas locales**): `Zip:MaxConcurrentPerUser` (2) y `Zip:MaxConcurrentGlobal` (4) descargas a la vez → `429 too_many_zip_downloads` con `Retry-After`, al pedir el ticket y al empezar a escribir. Mientras se prepara la lista se ocupa también una plaza, que se libera siempre al terminar el recorrido (con éxito, error o cancelación); un ticket pendiente no la ocupa **(decisión local)**.
- **Tickets ZIP pendientes** (emitidos y sin empezar), contados aparte de los de Versión: como mucho 2 por usuario y 8 en total **(decisión local, constantes)**. Con 2 propios, o con el total lleno y alguno propio, emitir otro descarta el más antiguo suyo; con el total lleno y ninguno propio, `429 too_many_zip_downloads` sin tocar los de otras personas. Un ticket descartado responde como uno caducado (`404 content_ticket_invalid`).
- **Tamaño de la lista** **(decisión local)**: las carpetas vacías cuentan para `Zip:MaxFiles` (en `413 zip_too_large`, `fileCount` es entonces el número de entradas; en `201`, el de ficheros), y la suma de caracteres de las rutas compuestas no pasa de 4 000 000, que acota la memoria de un ticket y la del recorrido. Al superarla, `413 zip_too_large` con `{fileCount, totalBytes, pathCharacters, maxPathCharacters}`, sin `maxFiles` ni `maxBytes`.
- **Coherencia**: la lista se fija al preparar el ticket. Un Blob no se borra mientras tenga referencias y, tras perderlas, hasta pasada la gracia del GC (7 días, §6.9), así que lo listado sigue legible durante la descarga. Si aun así falta un Blob (`blob_missing`), la descarga se corta (ya no se puede enviar un error) y se registra como en §6.9. Si el cliente se desconecta, se deja de leer.
- **Revalidación durante la descarga** (revisión del PR #12, N2): cada `Zip:RecheckEveryFiles` ficheros (100) o `Zip:RecheckEveryBytes` (256 MiB), lo que llegue antes (**propuestas locales**), se vuelve a comprobar `IsSessionActiveAsync` y `read` sobre el Nodo raíz del ZIP con el principal guardado; si falla, se corta la descarga y se audita `storage.access.denied`. Así revocar la Sesión o el acceso a la carpeta detiene una descarga de 20 GiB en curso. Los permisos de cada fichero no se reevalúan uno a uno (la lista se fijó al preparar el ticket).
- **Auditoría**: `storage.zip.prepared` al emitir el ticket, con `NodeId`, `fileCount` y `totalBytes` **(decisión local: una descarga masiva sí se audita)**, más `storage.superadmin.access` si aplica.

### 12.6 Conflictos de nombre al crear Versiones y consulta de rutas

Decisión del usuario: la PWA detecta el conflicto antes de subir y ofrece «nueva Versión» (por defecto), «mantener ambos» (`nombre (1).ext`) u «omitir», con la opción de aplicar lo mismo a todos; el servidor resuelve las carreras de forma segura con las reglas de conflicto de E2.

- `CommitVersionRequest` gana `NamePolicy` (aditivo; por defecto `AddVersion`, el comportamiento de E2 que siguen usando Backup y E4):
  - `AddVersion`: E2 sin cambios (si existe el `File`, Versión nueva con la clave de orden de §2.4; si existe un `Folder` con ese nombre, `NameConflict`).
  - `FailIfExists`: si bajo el bloqueo del padre existe un `File` o un `Folder` activo con ese nombre → `NameConflict(existingKind)`; si no, crea el `File`. Si la inserción choca con la restricción única (otro lo acaba de crear), también `NameConflict`. Lo usa la PWA para los ficheros que no tenían conflicto al comprobarlo, de modo que uno que aparezca entre medias vuelve al usuario en lugar de mezclarse.
  - `CreateWithSuffix`: si el nombre está libre, lo usa; si no, prueba `base (1).ext`, `base (2).ext`… hasta `MaxSuffixAttempts` (1000, **decisión local**), cada intento con el *savepoint* y la restricción única de §6.5, así que dos subidas concurrentes nunca obtienen el mismo nombre. La extensión es lo que sigue al último `.` cuando no es el primer ni el último carácter (`.bashrc` → `.bashrc (1)`); si el nombre resultante supera 255 caracteres se recorta la base **(decisión local)**. Agotados → `NameConflict`.
- `CommitVersionResult.Created` gana `FinalName` (aditivo).
- **Subida interactiva más antigua que la Versión actual** (**decisión del usuario en [Q89](../research/05-preguntas-resueltas.md#q89), resuelta, 2026-11-07**): una subida interactiva con «nueva Versión» pasa **siempre** a ser la Versión actual, aunque su `SourceMTime` sea anterior a la de la actual. El backup mantiene la regla de E2 por fecha (§2.4). Mecanismo **(decisión local)**:
  - `CommitVersionRequest` gana `MakeCurrent` (aditivo, `bool`, por defecto `false`). Solo lo pone a `true` Ingest en las subidas interactivas ([ingest.md §12.5](ingest.md#125-finalización)); Backup y el resto de llamantes no lo usan. Solo tiene efecto cuando se añade una Versión a un `File` que ya existe (con `FailIfExists` y `CreateWithSuffix` el `File` es nuevo y su primera Versión ya es la actual).
  - **Fecha que se guarda**: si la clave de la Versión que llega ya es mayor que la de la actual, se guarda la `SourceMTime` que trae (la fecha del fichero local), como siempre. Si no lo es, se guarda `SourceMTime = max(ahora, SourceMTime de la actual + 1 µs)`, el mismo criterio que restaurar una Versión (§2.4: «la fecha de ahora»), y la fecha del fichero local no se conserva en esa Versión. Así la Versión nueva tiene **estrictamente** la clave mayor y la regla «la actual es la de clave mayor» (§2.4) sigue siendo cierta sin excepciones; el `+ 1 µs` (la precisión de `timestamptz`) cubre una actual con fecha futura por el reloj de un Dispositivo.
  - **Sin cambios** (paso 4 de §6.5): con `MakeCurrent`, solo hay `Unchanged` si el Blob es el de la Versión actual (ya es lo que el usuario quería). Una Versión **no actual** con el mismo (`BlobHash`, `SourceMTime`) no impide crear la nueva: se crea una Versión actual con ese Blob, como al restaurar (sin `RestoredFromVersionId`, porque no es una restauración pedida por el usuario).
  - **Versionado desactivado** (§2.5): la Versión que llega siempre sería la actual, así que reemplaza a la actual; nunca hay `Superseded`.
  - **Coherencia con E2**: la retención por antigüedad cuenta desde `SupersededAt` (§2.5), que la antigua actual recibe al dejar de serlo (ahora), igual que con cualquier Versión nueva; la retención por número ordena por la clave, y la nueva es la mayor. El desempate por `UploadedAt` e `Id` no se necesita, porque la clave es estrictamente mayor. La resolución de conflictos entre Dispositivos de 0055 (la actual no depende del orden de llegada) se mantiene para todo lo que llega con `MakeCurrent = false`, es decir, para todos los backups. Si después un backup sube ese fichero con una fecha anterior a la de la subida interactiva, queda como no actual por la regla de E2: el reemplazo explícito del usuario se mantiene hasta que un Dispositivo tenga una modificación posterior.
  - **Reintentos**: si Ingest repite la finalización tras confirmar la Versión, la clave de idempotencia (paso 0 de §6.5) devuelve el `Created` original aunque entre medias haya otra Versión; no se duplica ni vuelve a ser la actual.
  - `CommitVersionResult.Created.IsCurrent` es siempre `true` con `MakeCurrent`. La PWA ya no muestra el aviso de «versión anterior» ni la acción «Hacerla actual» ([pwa.md §5.1](pwa.md#51-flujo)).
- **Consulta de rutas para la PWA**: `POST /api/nodes/{id}/path-lookup` `{paths: [...]}` (como mucho 1000 rutas relativas con `/`, validadas segmento a segmento con §2.3; una ruta con un segmento no válido o con más segmentos que `MaxNodeDepth` da error por entrada `invalid_path`, y el límite se comprueba antes de trocear la ruta) exige `write` sobre el Nodo base (con la regla del `404`). Responde por ruta `{path, status, nodeId?, size?, sourceMTime?}` con `status`: `missing`, `file`, `folder`, `blocked` (un segmento intermedio es un `File`) o `exists_hidden` (existe un Nodo que el principal no puede leer: se dice que existe, sin datos). Se apoya en una versión generalizada de `GetCurrentFilesAsync` (0103) que también devuelve carpetas.
- **Qué revela `path-lookup`** (**decisión del usuario D2, 2026-11-07, revisión del PR #12**): se mantiene `exists_hidden`, pero la ruta se recorre segmento a segmento y se **corta** en el primer segmento que es un Nodo sin `read`: devuelve `exists_hidden` para ese prefijo y no evalúa los segmentos siguientes. Además exige `write` en cada carpeta intermedia **existente**; si falta, también `exists_hidden` (sin seguir). Así solo revela la existencia de hijos directos de carpetas en las que el principal tiene `write`, que es lo que ya revelaba E2 con `409 name_conflict` al crear una carpeta.
- **`CreateWithSuffix` y nombres ocultos** (D2): el sufijo se busca solo entre los hijos directos del padre en el que se crea el `File`, sobre el que `CommitVersionAsync` exige `write`. El `FinalName` (p. ej. `foto (3).jpg`) deja deducir que existen `foto.jpg`, `foto (1).jpg` y `foto (2).jpg` aunque no se puedan leer: es el mismo nivel de información que el `409 name_conflict` de E2 en una carpeta con `write`, y no revela nada de carpetas sin `write`. **Límite documentado y aceptado**.

**`write` sobre el `File` existente** (**decisión del usuario D5, 2026-11-07, revisión del PR #12; cambia el contrato de E2**): todo `CommitVersionAsync` que añade una Versión a un `File` **existente** exige, además de `write` sobre el padre, `write` sobre ese `File`, autorizado **después de bloquearlo** (paso 3.1 de §6.5). Vale para todas las políticas y todos los llamantes: la PWA y el `link` y la subida de los backups de E4 (Backup e Ingest). La restauración de una Versión no pasa por aquí y sigue exigiendo `restore`. Si se deniega, `Denied` (`403 node_action_denied` en la API; en un backup, la entrada termina en `denied`). Así una ACE con `deny write` sobre un fichero lo protege aunque se pueda escribir en su carpeta. Lo implementa 0145.

**Implementado (0145)**, con lo que concreta el texto anterior:

- `NameConflict(existingKind)` lleva el nombre del `NodeKind` (`File`, `Folder`, `DeviceRoot`) solo con `FailIfExists`. Los nombres ocupados de `CreateWithSuffix` se leen en una consulta (`INodeRepository.FindActiveChildNamesAsync`) y solo los libres gastan un *savepoint*. Una extensión tan larga que no deja sitio para la base se recorta como parte de ella.
- `write` sobre el `File` no se vuelve a evaluar al superadmin ni al administrador con asignación: su decisión sobre el padre cubre el Espacio entero.
- `path-lookup` (`NodePathLookup`) responde `200 {results: [...]}` en el orden de la petición, omitiendo lo que no aplica; una entrada no válida es `{path, error: "invalid_path"}`. Más de 1000 rutas, `paths` ausente o un elemento nulo: `400 invalid_request`. Base que es un `File`: `not_a_folder`; en la papelera: `node_in_trash`. Los niveles se leen con `IIngestionReads.ResolveActivePathChainsAsync` y se evalúan en dos lotes (`read` y `write`) sin auditar.

### 12.7 Capacidad del almacén de Blobs (panel de salud)

- Puerto nuevo en `Storage.Application`, aparte de `IBlobStore` (cuyo contrato no cambia, Q46): `IBlobStoreCapacityProbe { Task<StorageCapacity?> GetAsync(CancellationToken ct); }` con `StorageCapacity(TotalBytes, FreeBytes)`.
- Adaptador **FileSystem**: `DriveInfo` del directorio raíz. Adaptador **S3**: devuelve `null` («no disponible»), porque el protocolo S3 no da la capacidad del motor (**confirmado por el usuario: [Q92](../research/05-preguntas-resueltas.md#q92), resuelta, 2026-11-07**). Cuando el spike S1 decida el motor (0002) se podrá añadir otra implementación del puerto que consulte su API de administración; hasta entonces, «no disponible».
- `GET /api/admin/health/storage` (superadmin en Sesión `Pwa`; si no, `403 interactive_session_required` o `403 superadmin_required`): `{blobStore: {provider, totalBytes?, freeBytes?, warn}, maintenance: [{kind, lastRun?: {startedAt, finishedAt, status}, running}], thumbnails: {pending, failed}}`. Aviso de disco con menos del `Health:FreeSpaceWarnPercent` libre (10 %, **propuesta local**).
- **Implementado en 0150**: `maintenance` lleva todos los `MaintenanceKind`; `lastRun` es la ejecución más reciente sea cual sea su estado y `running` indica que está `Running`. `provider` es `FileSystem` o `S3`. Sin capacidad conocida, `totalBytes` y `freeBytes` se omiten y `warn` es `false`. `thumbnails.pending` cuenta las tareas pendientes y en proceso. `Storage:Health:FreeSpaceWarnPercent` es configuración validada (1–50), no un ajuste de negocio. La denegación se audita con `storage.access.denied`.

### 12.8 Cambios de contrato y API de E5

| Cambio | Tipo | Issue |
|---|---|---|
| `PATCH /api/nodes/{id}` entre Espacios: desaparece `409 cross_space_move_not_supported`; nuevos `403 move_requires_superadmin`, `409 device_root_cross_space_move`, `409 move_too_large`, `409 purge_in_progress`, `409 space_deleting`, `507 quota_exceeded`; `409 confirmation_required` añade `affectedTrashedNodes` | Cambio de contrato | 0143 |
| `NodeMoved` añade `OldSpaceId` y `NewSpaceId` | Aditivo | 0143 |
| `GET /api/nodes/{id}/children` filtra por `read` y puede devolver páginas incompletas con `nextCursor` | Cambio de semántica | 0139 |
| `GET /api/nodes/{id}`: `path` con `{hidden: true}`; `parentId` null si el padre no es legible | Cambio de contrato | 0139 |
| `GET /api/spaces/{id}/trash`: `originalPath` recortado | Cambio de contrato | 0139 |
| `404` en lugar de `403` en lecturas sin `read` (Q90) | Cambio de contrato | 0139 |
| `GET /api/nodes/{id}/search` | Nuevo | 0140 |
| `POST /api/nodes/{id}/content-tickets`, `GET` y `HEAD /api/content/{ticket}`; cabeceras de seguridad en `GET /api/nodes/{id}/content` | Nuevo / cabeceras | 0141 |
| `POST /api/nodes/{id}/zip-tickets` | Nuevo | 0142 |
| `CommitVersionRequest.NamePolicy`, `Created.FinalName`; `POST /api/nodes/{id}/path-lookup` | Aditivo / nuevo | 0145 |
| `IStorageQueries.ListSubtreeNodeIdsAsync(rootId, cursor, limit)` (para Authorization, [authorization.md §14](authorization.md#14-ampliaciones-de-e5)) | Aditivo | 0144 |
| `IStorageQueries.ListActiveQuotaReservationsByScopeAsync(spaceId?, userId?)` → `ActiveQuotaReservationDetail(ReservationId, HolderKind, HolderId, SpaceId, SpaceName, UserId, ReservedBytes, RemainingBytes, ExpiresAt)` (para Backup, [backup.md §14](backup.md#14-ampliaciones-de-e5)) | Aditivo | 0149 |
| `IBlobStoreCapacityProbe`; `GET /api/admin/health/storage` | Nuevo | 0150 |
| Cursores opacos con `IDataProtector` en hijos, búsqueda y papelera; `400 invalid_cursor` (B1) | Cambio de formato del cursor | 0139, 0140 |
| `permissions/mine`, destino de `PATCH`, `/acl` y `/permissions` con la regla del `404` (N4) | Cambio de contrato | 0139 |
| `GET /api/storage/limits` (N10) | Nuevo | 0140 |
| `CommitVersion` exige `write` sobre el `File` existente (D5) | Cambio de contrato de E2 | 0145 |
| Tickets `attachment` de un solo uso y `inline` de 1 h (D3) | Cambio de semántica | 0141, 0142 |
| `413 zip_scan_limit_exceeded`; revalidación durante el ZIP (N2, N3) | Nuevo | 0142 |
| Mover hacia dentro de un `DeviceRoot` desde otro Espacio → `409 device_root_cross_space_move` (D4); regla 3 repetida bajo el bloqueo de `Space` (B4) | Cambio de contrato | 0143 |
| Mover entre Espacios exige también `delete` sobre el Nodo (Q87) | Cambio de contrato | 0143 |
| `CommitVersionRequest.MakeCurrent` (por defecto `false`; solo lo usa Ingest en las subidas interactivas, Q89) | Aditivo | 0145, 0147 |
| `CommitVersionRequest.IdempotencyKey` (opcional; Ingest pone el id de la subida) y `FindCommittedVersionAsync` (§6.5, paso 0) | Aditivo | 0145 |
| Revalidación del Espacio tras bloquear en operaciones con `LockTreeAsync` (B5, §12.11) | Interno | 0178 |

Códigos HTTP nuevos **(decisión local)**: `413 zip_too_large`, `413 zip_scan_limit_exceeded`, `429 too_many_zip_downloads`, `404 content_ticket_invalid`, `400 search_query_too_short`, `400 search_query_too_long`, `400 invalid_cursor`.

### 12.9 Ajustes de E5

Los de negocio pasan a Settings ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md), [settings.md §2](settings.md#2-catálogo-de-ajustes)): `DefaultVersioning`, `DefaultTrashDays`, `DefaultUserQuotaBytes`, `Zip:MaxBytes` y `Zip:MaxFiles` (con el prefijo `Storage:`). El adaptador de `IStorageSettings` los lee de `ISettingsReader` (0138). Nuevos de configuración (**propuestas locales**; todos llevan el prefijo de sección **`Storage:`**, como en los issues 0139, 0140, 0142 y 0150, p. ej. `Storage:CrossSpaceMoveMaxNodes`; la tabla los muestra sin él):

| Ajuste | Por defecto | Rango |
|---|---|---|
| `CrossSpaceMoveMaxNodes` | 100 000 | 1000–1 000 000 |
| `ListFilterMaxScan` / `SearchMaxScan` | 5000 / 2000 | 500–50 000 / 200–20 000 |
| `RestoreListingMaxScan` | 10 000 | 500–100 000 |
| `SearchMinChars` | 3 | 3–10 |
| `ContentTicket:IdleTimeout` / `ContentTicket:InlineMaxLifetime` / `ContentTicket:AttachmentStartTimeout` / `ContentTicket:MaxPerSession` | 10 min / 1 h / 60 s / 256 | 1–30 min / 10–60 min / 10–120 s / 16–4096 (vida de 1 h y 60 s: decisión del usuario D3) |
| `Zip:MaxConcurrentPerUser` / `Zip:MaxConcurrentGlobal` | 2 / 4 | 1–10 / 1–32 |
| `Zip:MaxScan` / `Zip:RecheckEveryFiles` / `Zip:RecheckEveryBytes` | 50 000 / 100 / 256 MiB | 1000–1 000 000 / 10–10 000 / 16 MiB–4 GiB |
| `Cursor:Lifetime` | 1 h | 5 min–24 h |
| `TreeLockRevalidationAttempts` | 3 | 1–10 |
| `Health:FreeSpaceWarnPercent` | 10 | 1–50 |

### 12.10 Tests de E5

| Capa | Qué se prueba | Issue |
|---|---|---|
| Dominio | Reglas de mover entre Espacios (tabla: `DeviceRoot` dentro, fuera y contenido; base de la decisión × propietarios de origen y destino); sufijos ` (n)` (extensiones, nombres con punto inicial, longitud); saneado de nombres del ZIP (propiedad: ningún segmento contiene `\` ni `/`, ninguno es `..` y no hay dos entradas iguales); detección del tipo por los primeros bytes (tabla con HTML y SVG disfrazados de imagen) | 0141, 0142, 0143, 0145 |
| Integración | Filtrado y recorte con ACEs `deny`, marca «sin herencia», Tokens y Dispositivos; páginas incompletas; `404` frente a `403`; búsqueda con el índice trigram (plan de consulta con `EXPLAIN`); tickets (caducidad, Sesión revocada, ACE revocada a mitad de una reproducción, `Range`); ZIP abierto con `ZipArchive` y con `unzip`, límites y concurrencia; mover entre Espacios con cuota, confirmaciones y auditoría | 0139–0145 |
| Concurrencia | Mover entre Espacios frente a papelera, restaurar, purga, alta de Versión, subida interactiva, reserva de un backup, eliminación del Espacio de origen o destino y otro movimiento cruzado; dos `CreateWithSuffix` simultáneos con el mismo nombre | 0173, 0174 |
| Rendimiento | Listado filtrado, migas, búsqueda y preparación del ZIP en árboles grandes | 0176 |
| Concurrencia (revisión del PR #12) | Revalidación del Espacio tras `LockTreeAsync` (B5) y cambio de propietario entre la autorización y el bloqueo de un movimiento (B4) | 0178, 0173 |

### 12.11 Revalidación del Espacio tras bloquear (revisión del PR #12, B5)

Hasta E5, `LockTreeAsync(spaceId)` se tomaba con el `SpaceId` leído del Nodo **sin bloquear**, y era correcto porque un Nodo no cambiaba de Espacio. Desde §12.1 puede cambiar: una operación que leyó el `SpaceId` antiguo bloquearía el árbol del Espacio equivocado y no se serializaría con otra que ya trabaja en el Espacio nuevo. **Regla general (decisión local)**:

1. Toda operación que toma `LockTreeAsync` lee el `SpaceId` del Nodo sin bloquear, toma un *savepoint*, bloquea el árbol de ese Espacio y después los Nodos (orden global de §6.4).
2. Bajo los bloqueos de los Nodos, comprueba que su `SpaceId` coincide con el del Espacio bloqueado. Si no coincide, vuelve al *savepoint* (lo que libera los bloqueos tomados desde él; el bloqueo consultivo de transacción de `LockTreeAsync` se toma con la variante de *savepoint* o se libera explícitamente) y repite con el `SpaceId` nuevo, como mucho `TreeLockRevalidationAttempts` (3) veces; agotadas, error reintentable (`503 storage_busy`, `Busy` en las fachadas).
3. Operaciones afectadas: **mover** dentro de un Espacio (origen y destino), **mover entre Espacios** (los dos Espacios), **enviar a la papelera** (`TrashNode`, `TrashFileUnderAsync`), **restaurar** (raíz de papelera y padre original), **purgar** (manual, vaciado y caducidad) y la **eliminación de un Espacio** (que no puede ganar Nodos durante sus lotes, porque mover hacia un Espacio en `Deleting` falla con `space_deleting`).
4. Las operaciones que cargan contadores leen el `SpaceId` después de bloquear el Nodo (§12.1, «Requisito»).

Lo implementa el issue [0178](../../issues/05-pwa/0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md), que se implementa **antes** que 0143 aunque tenga un número mayor (se creó en la revisión del PR #12 y no se renumeran los issues). Lo prueba 0173.

## 13. Ampliaciones de E6

> **Ampliado por E6** (2026-11-09; issue [0183](../../issues/06-agente-pc/0183-exponer-las-lecturas-de-storage-para-la-restauracion-desde-el-agente.md)). El agente PC restaura por CLI desde los `DeviceRoot` de su Dispositivo ([ADR-0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)); Backup expone los endpoints del protocolo ([backup.md §15.4](backup.md#154-restauración-desde-el-agente)) y Storage, las lecturas. **Cambio de contrato de E2** (decisión del usuario U1, 2026-11-09, revisión del PR #14; issue [0217](../../issues/06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md)): la API REST de Storage se cierra a las Sesiones `Device` (§13.1).

### 13.1 API REST de Storage cerrada a las Sesiones `Device` (U1)

- **Rutas afectadas**: todas las de §9 y §12 que atiende Storage: `/api/spaces*`, `/api/nodes*` (también `…/content`, `…/thumbnail`, `…/versions`, `…/versioning`, `…/search`, `…/path-lookup`, `…/content-tickets`, `…/zip-tickets`), `/api/trash*`, `/api/me/storage`, `/api/me/shared`, `/api/storage/limits` y `/api/content/{ticket}`. Las de Authorization sobre Nodos (`/api/nodes/{id}/acl`, `…/permissions`, `…/permissions/mine`) se cierran igual ([authorization.md §15](authorization.md#15-ampliaciones-de-e6)).
- **Respuesta**: `403 session_kind_not_allowed` (el código de E6 para un tipo de sesión no admitido, el mismo que usa el catálogo del agente) **antes de resolver el Nodo**, así que no revela si existe y es coherente con la regla del `404` de Q90, que solo aplica a principales que sí pueden usar la ruta. Se audita `storage.access.denied` (agregado). Un Token, una Sesión `Pwa` y una Sesión `OAuthClient` no cambian.
- **Dónde**: una política de autorización del adaptador de entrada (`NotDeviceSession`) en los grupos de rutas de Storage y de Authorization, más una comprobación en los casos de uso que solo llama la API REST (defensa en profundidad). Las **fachadas** que Backup e Ingest llaman con el principal del Dispositivo (`IStorageIngestion`, `IStorageRestoreReads`, `IDeviceRootProvisioning`, `IStorageQueries`) **no** cambian: el protocolo de backup y el de restauración siguen funcionando.
- **E4 y E5 no dependen de estas rutas**: el agente lee sus Jobs (`/api/backup/device/jobs`), informa de su versión (cabecera del protocolo) y sube por tus; el panel, el estado del Dispositivo y las pantallas de Jobs son de la PWA (Sesión `Pwa`). Comprobado en 0217 con una prueba que recorre todas las rutas registradas con una Sesión `Device`.
- **Escenarios de E2, E3 y E5 afectados** (nota de cambio en cada issue, sin reescribirlos): 0049 (endpoint de prueba con un Dispositivo), 0053 (un Dispositivo intenta mover su `DeviceRoot` por `PATCH`), 0086 (`permissions/mine` para cualquier principal) y 0139 (pruebas de integración de listados con un Dispositivo).
- **Ampliación de E9** (decisión del usuario U3, 2026-11-14, revisión del PR #20; [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)): la lista de rutas que admite una Sesión `Device` gana `GET /api/notifications/device-feed` y `POST /api/notifications/device-feed/ack` (el *feed* del canal Android de su Dispositivo, [notifications.md §9](notifications.md#9-canal-android)). El resto de rutas de Notifications le responde `403 session_kind_not_allowed`. La prueba de tabla de rutas de 0217 la amplía 0334.

### 13.2 Lecturas para la restauración

Fachada nueva en `DeviceCloud.Storage.Contracts` (aditiva), con el mismo modelo de autorización que la API REST de §9 y §12 (cada lectura se autoriza con el principal que llega, regla del `404` de [Q90](../research/05-preguntas-resueltas.md#q90)):

```csharp
public interface IStorageRestoreReads
{
    // Resuelve una ruta relativa segmento a segmento desde baseNodeId (nunca como cadena), con las reglas de nombres de §2.3.
    // NotFound si un segmento no existe, no es legible (read) para el principal o está en la papelera sin includeTrash.
    Task<RestoreResolveResult> ResolvePathAsync(CurrentPrincipal principal, Guid baseNodeId,
                                                IReadOnlyList<string> segments, bool includeTrash, CancellationToken ct);

    // Hijos directos o subárbol aplanado (recursive) de nodeId: Nodos legibles (una carpeta sin read corta su subárbol,
    // §12.2), activos y, con includeTrash, también en la papelera (marcados), con la Versión actual de cada File
    // o, con at, la que era la actual en esa fecha.
    Task<RestoreListingPage> ListAsync(CurrentPrincipal principal, Guid nodeId, bool recursive, DateTimeOffset? at,
                                       bool includeTrash, string? cursor, int limit, CancellationToken ct);

    // Versiones de un File (activo, o en la papelera con includeTrash): todas con history; solo la actual con read; NotFound sin read.
    Task<RestoreVersionsResult> ListVersionsAsync(CurrentPrincipal principal, Guid fileNodeId, bool includeTrash, CancellationToken ct);

    // Contenido de una Versión de un File, activo o en la papelera: read para la actual, history para las anteriores.
    // Found(openRead, size, contentHash, nodeId, trashed) | NotFound | BlobMissing. Solo lectura: nunca saca nada de la papelera.
    Task<VersionReadResult> OpenVersionAsync(CurrentPrincipal principal, Guid versionId, CancellationToken ct);
}
```

Y en `IStorageQueries` (aditivo, sin autorización: lo usa Backup para comprobar el `DeviceRoot` antes de autorizar): `Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct)`.

Reglas **(decisiones locales)**:
- **Papelera en solo lectura** (decisión del usuario U2, 2026-11-09, revisión del PR #14; resuelve [Q103](../research/05-preguntas-resueltas.md#q103)): sin `includeTrash`, un Nodo en la papelera (o bajo una carpeta en la papelera) no se lista ni se resuelve; con `includeTrash`, sí, marcado como tal, y se pueden leer sus Versiones y su contenido. Los permisos se evalúan sobre su posición original (su padre no cambia al ir a la papelera). Nada sale de la papelera: para eso sigue la PWA (0161). `OpenVersionAsync` lee una Versión de un Nodo en la papelera aunque no se pida `includeTrash`; quien decide si se admite es Backup (backup.md §15.4).
- **«La actual en la fecha `at`»**: entre las Versiones del `File` (no eliminadas) con `UploadedAt ≤ at`, la de **clave de orden mayor** (§2.4: `SourceMTime`, `UploadedAt`, `Id`). Es lo que el servidor consideraba la actual en ese momento, salvo las Versiones que ya purgó la retención; un `File` sin Versiones hasta `at` no aparece. Las Versiones creadas con `MakeCurrent` (Q89) ya guardan una clave mayor, así que la regla se cumple también para ellas.
- **Orden y cursor**: el listado recursivo va por niveles (como el ZIP de §12.5) y, dentro de cada nivel, por (`ParentId`, `NormalizedName`); el cursor es opaco y protegido con `IDataProtector` como los de §12.2 (`400 invalid_cursor`). La lectura de cada página es una transacción corta de solo lectura: un listado largo puede ver cambios entre páginas (el agente lo tolera: restaura lo que lista).
- **Límite de examen**: cada página examina como mucho `RestoreListingMaxScan` Nodos (10 000, **propuesta local**, configuración), legibles o no; si se alcanza sin llenar la página, devuelve lo que tenga con `nextCursor` (páginas incompletas, como §12.2).
- **Contenido**: `OpenVersionAsync` devuelve un flujo de `IBlobStore.OpenReadAsync` con soporte de rangos; si el Blob falta, `BlobMissing` (`500 blob_missing`), registrado como en §6.9.
- Las lecturas no se auditan en Storage: Backup audita la descarga agregada ([backup.md §15.6](backup.md#156-auditoría-de-e6)). Sí se audita `storage.access.denied` como en el resto de lecturas.
- **Sin `history`, el listado solo enseña la Versión actual** (con y sin `at`): un `File` cuya Versión elegida por `at` no es la actual se omite, y `versionCount` vale 1. Se comprueba en bloque y no se audita, porque es una respuesta más estrecha, no una denegación.
- Tests: tabla de autorización (propietario, ACL con `read` sin `history`, Dispositivo dentro y fuera de su `DeviceRoot`, papelera con y sin `includeTrash`), `at` con Versiones purgadas y con `MakeCurrent`, cursor manipulado, límite de examen (issue 0183); rutas cerradas a la Sesión `Device` (issue 0217).

## 14. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issues [0275](../../issues/08-mcp/0275-crear-las-tools-de-navegacion-del-arbol.md), [0277](../../issues/08-mcp/0277-crear-la-tool-read-text.md)–[0279](../../issues/08-mcp/0279-leer-el-exif-sin-ubicacion-en-get-metadata.md), [0284](../../issues/08-mcp/0284-confirmar-las-tools-destructivas-en-dos-capas.md) y [0285](../../issues/08-mcp/0285-crear-la-tool-write-file.md)). El adaptador MCP ([mcp.md](mcp.md)) llama a los casos de uso de §5.2 y de E5 sin cambios en su autorización: un Token de IA o una Sesión `OAuthClient` se evalúan con `IAuthorizationService` (con el filtro de alcance de [authorization.md §16.1](authorization.md#161-alcance-de-las-sesiones-oauthclient)) y la regla del `404` de §12.2. La API REST de Storage no cambia. Se añaden casos de uso para lo que MCP necesita y la API no tenía.

### 14.1 Casos de uso para MCP

| Caso de uso | Entrada | Salida | Errores | Permiso |
|---|---|---|---|---|
| `ListAccessibleRoots` | (principal) | Raíces del alcance: para un Token o una Sesión `OAuthClient`, sus `ScopeNodeIds` existentes, activos y con `read`, con `{id, kind, name, spaceName, path}` (ruta recortada) | - | `read` sobre cada una; las que no se pueden leer no aparecen. Una Sesión `Pwa` o `Device` → `403 session_kind_not_allowed` **(decisión local: solo para credenciales con alcance)** |
| `ReadTextContent` | `nodeId`, `versionId?`, `offset` (por defecto 0), `length` (≤ `maxBytes`), `expectedVersionId?` | `{text, encoding, size, offset, endOffset, hasMore, versionId}` | `node_not_found`, `version_not_found`, `not_a_file`, `not_text`, `offset_out_of_range` (`{size}`), `version_changed` (`{versionId, size}` de la actual, D4), `blob_missing` | `read` (actual) o `history` (anterior), con la regla del `404` |
| `GetFileMetadata` | `nodeId`, `versionId?`, `includeLocation` | Nodo, Versión, tipo deducido de los bytes, dimensiones y EXIF (§14.2) | `node_not_found`, `version_not_found`, `not_a_file`, `blob_missing` | Igual |
| `WriteInlineFile` | `parentId`, `name`, contenido (≤ `maxBytes`) o `contentSha256` de un Blob ya guardado (aprobación, N9), `namePolicy`, `confirm` | `{nodeId, versionId, finalName, isCurrent, replacedWithoutVersioning}` o `ConfirmationRequired(summary, affectedVersions)` | los de `CommitVersion` y §12.6, `content_too_large`, `quota_exceeded`, `device_root_read_only_for_ai` | `write` sobre el padre y, si el `File` existe, `write` sobre él (D5); nunca bajo un `DeviceRoot` con una credencial de IA (U4) |
| `PreviewRestoreVersion` | `nodeId`, `versionId` | `{affectedVersions}` | los de `RestoreVersion` | `restore`. Lo usa la tool `restore_version` antes de `RestoreVersion` (U2) |
| `DescribeTrashTarget` / `DescribeVersionTarget` | `nodeId` / `nodeId`, `versionId` | Datos para el texto de confirmación (nombre, Espacio, nº de ficheros del subárbol con `CountActiveFilesUnderAsync`, fecha de la Versión) y huella de objetivos | `node_not_found` | `read` |

- **`ReadTextContent`** (por tramos desde la resolución de [Q116](../research/05-preguntas-resueltas.md#q116), 2026-11-11): lee con `IBlobStore.OpenReadAsync` y un rango la cabecera del detector y, del tramo pedido, como mucho `length + 3` bytes; ajusta el inicio y el final a un límite de carácter válido con las reglas de [mcp.md §6.1](mcp.md#61-read_text-decisión-del-usuario) y devuelve el tramo con el tamaño total y si hay más. Nunca lee el fichero entero. Texto: UTF-8 válido (con o sin BOM) o UTF-16 con BOM, sin bytes nulos en UTF-8 y sin firma binaria conocida (reutiliza el detector de tipos de §12.4) **(decisión local)**. No se audita (lectura); lo audita el adaptador MCP en `mcp.tool.called`.
- **`WriteInlineFile`**: el contenido llega ya decodificado (≤ 10 MiB, [mcp.md §6.3](mcp.md#63-write_file-decisión-del-usuario)); calcula el SHA-256 en memoria, llama a `StoreBlob` y después a `CommitVersion` con `NamePolicy` (`FailIfExists`, `CreateWithSuffix` o `AddVersion`) y, con `AddVersion`, `MakeCurrent = true` (Q89). Cuota sin reserva, como la subida interactiva (§2.6). Si `AddVersion` va a sustituir la Versión actual de un `File` cuya política efectiva tiene el versionado **desactivado** **(decisión local)**, o va a hacer que la retención expulse alguna Versión anterior en su siguiente pasada (**decisión del usuario U2**, 2026-11-11), y no llega `confirm`, devuelve `ConfirmationRequired` con `affectedVersions` antes de guardar nada; la comprobación se repite bajo el bloqueo del `File` en `CommitVersion` (si la política o las Versiones cambiaron entre medias y el resultado es peor que el confirmado, también `ConfirmationRequired`).
- **Expulsión** (U2): con la política efectiva del `File` (§2.5), `affectedVersions` = número de Versiones no actuales que estarían fuera de `MaxVersions` o de `MaxAgeDays` (desde `SupersededAt`) tras la operación y que no lo estarían sin ella. Con la operación, la actual pasa a no actual con `SupersededAt = ahora` y la cuenta de no actuales sube en uno. `PreviewRestoreVersion` hace el mismo cálculo para `RestoreVersion`. Solo lo piden las tools de MCP: la PWA y los backups no cambian.
- **`DeviceRoot`** (**decisión del usuario U4**, 2026-11-11): con un principal Token o Sesión `OAuthClient`, si el padre es un `DeviceRoot` o está bajo uno (`IStorageQueries`), `409 device_root_read_only_for_ai` antes de leer el contenido.
- **Contenido de una escritura pendiente de aprobación** (N9): la operación aprobable guarda el contenido con `StoreBlob` al pedirla y solo lleva `{sha256, size}` en los parámetros; `ExecuteAsync` llama a `WriteInlineFile` con `contentSha256` (si el Blob ya no está, `Failed(blob_unavailable)`). La gracia del GC (§6.9, 7 días) protege el Blob sin referencias mientras la solicitud vive (1 h). El autor de la Versión es el principal (Token o usuario con cliente). Se audita `storage.version.created` como cualquier alta.
- **Operaciones aprobables de Storage** ([approvals.md §3.2](approvals.md#32-operaciones-aprobables)), en `Storage.Application`: `storage.trash_node` (`TrashNode`), `storage.delete_version` (`DeleteVersion` con `confirm: true`), `storage.purge_trashed_node` (`PurgeTrashedNode` con `confirm: true`), `storage.write_inline_file` (`WriteInlineFile` con `confirm: true` y el contenido por `contentSha256`, N9), `storage.restore_version` (`RestoreVersion` tras `PreviewRestoreVersion`, U2) y `storage.move_node` (`MoveNode`, U5) **(decisión local)**. El texto libre de la IA (nombre de un fichero nuevo, nombre nuevo de un Nodo) va en `aiText`, no en el resumen (N5). La huella lleva solo la identidad y el sitio de cada objetivo (Nodo, padre, nombre, estado y Versión actual): los recuentos y tamaños (ficheros de una carpeta, Nodos del subárbol, bytes) van en el `viewHash`, así que un cambio obliga a revisar la solicitud de nuevo (`approval_stale`) pero no la invalida (N6, [Q154](../research/04-handoff-especificador.md#q154), decisión provisional). `PrepareAsync` autoriza la acción con el principal de la IA; `ExecuteAsync`, con el aprobador. La huella de objetivos es (`NodeId`, `ParentId`, `NormalizedName`, `State`, Versión actual) de cada objetivo.

**Implementado en 0284** (`storage.trash_node`, `storage.delete_version` y `storage.purge_trashed_node`, en `Storage.Application/Confirmations`; las demás operaciones llegan con sus issues). Las tres son de dos capas. Los parámetros son un objeto JSON con exactamente estas propiedades, todas GUID en cadena; cualquier otra forma es `invalid_request`:

| Operación | Parámetros | Acciones que pide | Códigos al preparar (además de `invalid_request` y del rechazo de una Sesión `Device`) | Resultado de la ejecución |
|---|---|---|---|---|
| `storage.trash_node` | `{nodeId}` | `delete` | `node_not_found`, `node_action_denied`, `root_node_immutable`, `node_in_trash` | `{trashRootId, nodeCount, expiresAt}` |
| `storage.delete_version` | `{nodeId, versionId}` | `delete` e `history` | `node_not_found`, `node_action_denied`, `not_a_file`, `node_in_trash`, `version_not_found`, `cannot_delete_current_version` | `{nodeId, versionId}` |
| `storage.purge_trashed_node` | `{nodeId}` | `delete` | `node_not_found`, `node_action_denied`, `not_in_trash`, `not_a_trash_root` | `{nodeId}` |

- La ejecución corre con el aprobador y falla con el código de Storage que devuelva el caso de uso.
- **Purga a medias**: si la purga falla después de borrar algún lote, la ejecución termina en `Failed` con `purge_in_progress` y `Details = {nodesPurged, versionsPurged, bytesFreed}` (lo ya borrado); la purga diaria termina el trabajo. Para ello `PurgeTrash.PurgeNodeAsync` admite un aviso por lote confirmado (`Action<PurgedSoFar>`).
- **Vista para quien aprueba**: `targets` (`role: "target"`, `kind` `file`/`folder`, `name`, `path`, `fileCount`, `sizeBytes`), `details` (`Espacio` y, en una Versión, `Versión subida (UTC)`) y `warnings`; `viewHash` es su SHA-256 en hexadecimal. Si el objetivo ya no existe o no se puede leer, `targets` va vacío con «El elemento ya no existe o no tienes acceso a él.».
- `DescribeTrashTargetAsync` devuelve `TrashTarget(NodeId, IsFile, Name, SpaceName, Path, FileCount, NodeCount, SizeBytes)` (los antecesores ocultos salen como «…») y `DescribeVersionTargetAsync`, `VersionTarget(VersionId, File, UploadedAt, SizeBytes, IsCurrent)`.
- **Huella**: `nodeId`, `parentId`, `normalizedName`, `state`, Versión actual, ficheros activos y Nodos del subárbol y, en una Versión, `versionId` y si es la actual. Un cambio entre la petición y la aprobación falla con `approval_target_changed`.

**Implementado en 0285, parte de Storage** (`storage.write_inline_file` y `storage.restore_version`, de dos capas; `storage.move_node` llegó en 0302).

| Operación | Parámetros (exactos) | Acciones que pide | Resultado de la ejecución |
|---|---|---|---|
| `storage.write_inline_file` | `{parentId, name, onConflict: fail\|keep_both\|new_version, sha256, size}` | `write` en la carpeta y, con `new_version` sobre un fichero existente, en él | `{nodeId, versionId, finalName, isCurrent}` |
| `storage.restore_version` | `{nodeId, versionId}` | `restore` | `{nodeId, versionId}` |

- `WriteInlineFile.WriteAsync(principal, request, content, confirm, sourceAddress, ct, maxBytes)`: sin `confirm`, una escritura que perdería Versiones devuelve `ConfirmationRequired` sin guardar nada. `StoreAsync` guarda el contenido con `StoreBlob` y devuelve `{sha256, size}` para la solicitud; el hash sale siempre del contenido recibido, nunca de lo que escriba la IA.
- Códigos de la escritura: `content_too_large`, `device_root_read_only_for_ai` (IA, al pedir, al aprobar y bajo el bloqueo), `blob_unavailable` (el contenido ya no está), `node_not_found`, `node_action_denied`, `parent_not_folder`, `node_in_trash`, `invalid_name`, `name_conflict`, `quota_exceeded` (al ejecutar, sin reserva).
- `PreviewRestoreAsync` devuelve cuántas Versiones se perderían al restaurar. Si al ejecutar se perderían Versiones distintas de las previstas, `approval_target_changed`; la comprobación se repite bajo el bloqueo del `File`.
- `storage.restore_version` se niega a la IA bajo un `DeviceRoot` con `device_root_read_only_for_ai`, igual que la escritura: al pedir, al ejecutar la solicitud (la apruebe quien la apruebe) y bajo el bloqueo del `File`. Restaurar desde la PWA (`RestoreAsync`) no cambia.
- **`CreateFolder`, `MoveNode` y `RenameNode`** (Q159): con una credencial de IA responden `device_root_read_only_for_ai` si el padre, el Nodo o el destino es un `DeviceRoot` o está dentro de uno. La visibilidad se comprueba antes (`node_not_found`). Vale al pedir, al aprobar y bajo el bloqueo (un destino que pasa a estar dentro de un `DeviceRoot` también se rechaza). `restore_from_trash` y la PWA no cambian.
- La vista de la escritura lleva `content {size, sha256, preview, previewTruncated}`; `preview` son hasta 500 caracteres saneados y solo existe si el inicio del contenido es texto UTF-8. El nombre de un fichero nuevo va en `aiText`.
- Las dos operaciones son también `IConfirmableOperation`: `PreviewAsync` da la pregunta de MRTR con la misma función que el resumen guardado y no exige que el Blob exista. En `shown` van las Versiones que se perderían (`affectedVersions`) y si se pierde el contenido actual (`replaces`).
- `VersionManagement.RestoreWithoutLossAsync` es la restauración de una IA sin preguntar: decide bajo el bloqueo del `File` y devuelve `null`, sin hacer nada, si se perdería alguna Versión.
- El límite de 2 escrituras pendientes por credencial (`write_too_many_pending`) lo declara `WriteInlineFileApproval` y lo aplica Approvals ([approvals.md §3.2](approvals.md#32-operaciones-aprobables)).

**Implementado en 0302** (`storage.move_node`, de dos capas, con la tool `move_node` en el adaptador MCP). Parámetros estrictos `{nodeId, newParentId?, newName?}` (al menos uno de los dos últimos). Prepara y ejecuta pidiendo `move` sobre el Nodo y `write` sobre el destino; una denegación sobre un Nodo sin `read` es `node_not_found`; destino en otro Espacio, `cross_space_move_not_allowed`. Mover y renombrar van en una sola transacción. El resumen solo lleva el **número** de lectores nuevos; los nombres van en `newReaders` de la vista (como mucho 20) y entran en `viewHash`, no en la huella. Un fallo, un tiempo límite o una lista truncada del cálculo se muestran como «puede que lo vea más gente». `affectedVersions` se avisa en el resumen y en `warnings`. Lo mostrado al aprobador es el tope de la ejecución (`ApprovalView.Shown`): los lectores nuevos se vuelven a calcular justo antes de mover y las Versiones que se perderían se cuentan bajo los bloqueos; si aparece un lector no mostrado, si el cálculo deja de ser completo o si se perderían más Versiones, `approval_target_changed` sin mover nada; si hay menos, se mueve. Resultado: `{nodeId, parentId, name}`. Con el versionado apagado, mover no toca el contenido actual (solo Versiones anteriores); en `storage.write_inline_file` y `storage.restore_version`, en cambio, el resumen y `warnings` dicen que se perderá el contenido actual. Las rutas de las vistas de aprobación siguen una sola regla (`TrimmedPath` en `Storage.Contracts`): `/` inicial y un `…` por cada tramo de carpetas que quien mira no puede leer. Las de Backup llevan el `/` pero aún no recortan.

### 14.2 EXIF (Q108)

**Resuelta** [Q108](../research/05-preguntas-resueltas.md#q108) (decisión del usuario, 2026-11-11): se aprueba **`MetadataExtractor`** (Apache-2.0, sin dependencias nativas) **solo en `DeviceCloud.Storage.Infrastructure`**, detrás de `IImageMetadataReader`.
- **Regla de dependencia por proyecto** (test de arquitectura de [0099](../../issues/00-fundaciones/0099-prohibir-paquetes-nuget-por-capa-en-los-tests-de-arquitectura.md), la añade 0279): los paquetes `MetadataExtractor*` y su dependencia transitiva `XmpCore*` (dependencia transitiva cuya licencia hay que confirmar al fijar la versión en el CPM) solo pueden aparecer en `DeviceCloud.Storage.Infrastructure`; en cualquier otro proyecto de producción (incluidos `Storage.Domain`, `Storage.Application`, `Storage.Contracts`, el resto de módulos, los adaptadores de entrada y el Host) la regla falla. Los proyectos de test quedan fuera, como en 0099.
- Puerto nuevo `IImageMetadataReader` en `Storage.Application`: `Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct)` con `ImageMetadata(Width?, Height?, TakenAt?, CameraMake?, CameraModel?, Orientation?, ExposureTime?, FNumber?, Iso?, FocalLength?, Software?, Location?: {Latitude, Longitude, Altitude?})`. Lee como mucho los primeros `Storage:Metadata:MaxHeaderBytes` (1 MiB, **propuesta local**) del Blob.
- Adaptadores: el **nulo** (devuelve `null`; `exifStatus = "unavailable"`; 0278), que queda para los tests y como reserva, y el de **`MetadataExtractor`** (0279), que el Host registra en cuanto existe: el adaptador (`ExifImageMetadataReader`) extrae él mismo el bloque EXIF del contenedor (APP1 en JPEG, `eXIf` en PNG, `EXIF` en WebP; como mucho 128 KiB) y solo ese bloque pasa a `ExifReader`, con un presupuesto de lecturas y de bytes que acota tiempo, memoria y recursión; no se usa `ImageMetadataReader.ReadMetadata`, que descomprime fragmentos PNG y analiza XMP. De IFD0, SubIFD y `GpsDirectory.TryGetGeoLocation` (más la altitud) salen los campos; un valor fuera de rango o imposible queda vacío y `TakenAt` va sin zona (`OffsetTimeOriginal` no se usa). Con errores en algún directorio se da lo leído bien; si no hay nada, el bloque es ilegible. Una imagen sin EXIF, o un formato sin bloque reconocido, da `ok` sin EXIF. Las dimensiones salen de SkiaSharp (Q41) con cualquiera de los dos.
- **Ubicación**: `GetFileMetadata` quita `Location` salvo `includeLocation = true` (decisión del usuario: «sin la ubicación GPS salvo petición explícita»). Los textos de EXIF se sanean como los nombres (`DisplayText.Sanitize`, [mcp.md §5.5](mcp.md#55-textos-de-confirmación-y-resúmenes)).

### 14.3 Ajustes de E8

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `Storage:Metadata:MaxHeaderBytes` | 1 MiB | 64 KiB–16 MiB | Propuesta local |

Las operaciones aprobables de 0284 (§14.1) no añaden ajustes.

Los tamaños máximos de `read_text` (por tramo) y `write_file` son ajustes del adaptador MCP ([mcp.md §8](mcp.md#8-límites-y-dos)), que los pasa a los casos de uso.

> **Implementado en 0277 y 0278** (parte de Storage). `ReadTextContent` admite `length` de 4 bytes a 16 MiB (el rango de la tool, 4 KiB–1 MiB, lo valida el adaptador) y codifica como `utf-8`, `utf-16le` o `utf-16be`; `offset` es en bytes del Blob, BOM incluido. `GetFileMetadata` usa, además de `IImageMetadataReader`, el puerto `IImageDimensionsReader` (SkiaSharp, solo la cabecera); las dimensiones son las almacenadas, sin aplicar la orientación EXIF. `exifStatus` es `null` en lo que no es JPEG, PNG o WebP. El autor es el tipo de principal y el nombre visible de su usuario. Si el EXIF solo tiene ubicación y no se pide, `exif` es `null`. Ambos casos de uso deniegan con `node_action_denied`; la regla del 404 la aplica el adaptador.

## 15. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0321](../../issues/09-notificaciones/0321-avisar-de-la-cuota-al-80-y-al-100.md), [0322](../../issues/09-notificaciones/0322-detectar-el-disco-del-almacen-y-del-staging-casi-lleno.md) y [0323](../../issues/09-notificaciones/0323-publicar-los-fallos-de-los-trabajos-de-mantenimiento.md)). Notifications ([notifications.md](notifications.md)) consume `QuotaThresholdReached` sin cambios y dos eventos nuevos. Cambios aditivos.

### 15.1 Disco del almacén casi lleno

- Trabajo nuevo `CheckBlobStoreCapacity` (cada 15 min, **propuesta local**, en `DeviceCloud.Jobs` con `IMaintenanceLock`): lee `IBlobStoreCapacityProbe` (§12.7). Si el porcentaje libre baja de `Health:FreeSpaceWarnPercent` (10 %) y no hay un episodio abierto, abre uno y publica **`BlobStoreCapacityLow(TotalBytes, FreeBytes, FreePercent, At)`**. El episodio se cierra cuando el libre supera el umbral más 5 puntos (histéresis, **decisión local**), para no avisar en cada pasada al rondar el umbral.
- Estado del episodio en una fila nueva `CapacityAlertState(Store PK, OpenSince?, LastCheckedAt)` del esquema `storage`. Con el motor S3 la sonda devuelve `null` (Q92): no hay evento.

### 15.2 Fallos de mantenimiento

- Cuando un `MaintenanceRun` (§6.13) termina en `Failed`, Storage publica **`StorageMaintenanceFailed(Kind, RunId, FailedAt, ErrorCode)`** tras guardar la fila. `ErrorCode` es un código estable (`blob_store_unavailable`, `timeout`, `unexpected`), nunca el mensaje de la excepción ni rutas.

### 15.3 Cuotas

- `QuotaThresholdReached` no cambia. Notifications resuelve el destinatario: ámbito `User`, ese usuario; ámbito `Space`, el propietario actual del Espacio, con `IStorageQueries` (nombre y nodo raíz del Espacio para el enlace). Si la fachada no tiene ya esa consulta, se añade `GetSpaceSummaryAsync(spaceId)` → `(OwnerUserId, Name, RootNodeId, State)` (aditivo).

## 16. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0356](../../issues/10-export-disco/0356-exponer-en-storage-las-lecturas-del-export.md), [0371](../../issues/10-export-disco/0371-importar-los-blobs-del-export-y-reconciliar-los-que-falten.md) y [0398](../../issues/10-export-disco/0398-reiniciar-backup-ingest-notifications-replication-y-storage-tras-restaurar.md)). Replication ([replication.md](replication.md)) recorre el árbol y lee Blobs para el export a disco y reconstruye el índice al restaurar. Cambios aditivos; la API REST de Storage no cambia.

### 16.1 Lecturas del export

Fachada nueva en `DeviceCloud.Storage.Contracts`, **sin principal**: la usa solo Replication (test de arquitectura: ningún otro módulo la referencia), que decide antes quién puede exportar ([replication.md §6](replication.md#6-casos-de-uso)) y, en los Destinos de un PC, filtra con `AuthorizeManyAsUserAsync` de Authorization.

```csharp
public interface IStorageExportReads
{
    // Abre una transacción REPEATABLE READ de solo lectura y, si se pide, exporta su instantánea (pg_export_snapshot)
    // para que pg_dump use la misma. La transacción vive hasta Dispose (como mucho InventoryMaxDuration).
    Task<IExportSnapshot> BeginSnapshotAsync(bool exportSnapshotId, CancellationToken ct);
    // IExportSnapshot: SnapshotId?, TakenAt, IAsyncDisposable

    // Recorre por niveles (como el ZIP de §12.5) los Espacios Active (roots null = todos) o los subárboles de roots,
    // dentro de la instantánea. Por cada carpeta pide al filtro (si lo hay) qué hijos se pueden leer antes de bajar.
    IAsyncEnumerable<ExportInventoryEntry> ReadInventoryAsync(IExportSnapshot snapshot, ExportInventoryRequest request, CancellationToken ct);
    // ExportInventoryRequest(Roots?, IncludeNonCurrentVersions, IncludeTrashed, IExportReadFilter? Filter)
    // ExportInventoryEntry(Kind{Folder|File|Version}, NodeId, SpaceId, SpaceName, PathSegments, VersionId?, Sha256?, Size?,
    //                      SourceMTime?, UploadedAt?, IsCurrent, Trashed)

    Task<BlobReadResult> OpenBlobAsync(string sha256, long offset, CancellationToken ct);   // Found(stream, size) | Missing
}
```

- El inventario solo lleva lo que tiene una Versión cuyo Blob está `Present`; los Nodos en la papelera solo con `IncludeTrashed` (Versiones al CAS del disco).
- `OpenBlobAsync` usa `IBlobStore.OpenReadAsync` con rangos; un Blob que falta se registra como `blob_missing` (§6.9).
- **Sin retención en el GC** (decisión del usuario, E10; [Q45](../research/05-preguntas-resueltas.md#q45)): Replication **no** implementa `IBlobHoldProvider`; §6.9 no cambia. La gracia del GC (7 días) es mayor que la duración máxima de una Ejecución de export (72 h).
- Los eventos de §7.1 que la tabla atribuía a E10 (`NodeMoved`, `FileVersionCreated`…) **no** se consumen: el export compara su inventario con el manifiesto del disco en cada Ejecución. Replication solo consume `SpaceDeleted` y `NodePurged` para quitar raíces de los perfiles **(decisión local)**.

### 16.2 Volcado

Storage no tiene tablas con secretos: no aporta **exclusiones** al catálogo de ADR-0042. Sí aporta, con su `IDumpExclusionContribution`, las **columnas permitidas** que casan con los patrones del test ([ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3)): `Blob.Hash`, `FileVersion.BlobHash`, `Thumbnail.BlobHash`, `Thumbnail.ThumbBlobHash`, `ThumbnailTask.BlobHash` y `StrayObject.Hash` (criterio C1: SHA-256 de Blobs que viajan en el mismo export; issue 0359). Las miniaturas y sus tareas viajan en el volcado aunque sus Blobs no viajen al disco: la reconstrucción las reencola (§16.3).

### 16.3 Reconstrucción

Fachada nueva `IStorageDisasterRecovery` en `Storage.Contracts`, que solo usa el comando `restore-from-export` ([replication.md §8](replication.md#8-reconstrucción-del-servidor)):
- `ListPresentBlobsAsync(cursor)`: hashes y tamaños de los Blobs `Present` del índice restaurado.
- `ImportBlobAsync(sha256, stream, size)`: `IBlobStore.PutAsync` comprobando el hash (`HashMismatch` si no coincide).
- `ReconcileMissingBlobsAsync(IReadOnlySet<string> missing)`: borra las Versiones cuyo Blob falta (si era la actual, pasa a serlo la de clave mayor restante, §2.4; un `File` sin Versiones se purga, como en la papelera), borra las filas `Thumbnail` sin Blob y deja su `ThumbnailTask` en `Pending`, borra del índice los Blobs sin contenido y recalcula `UsageCounter` (`RecomputeUsage`). Devuelve los recuentos para el informe. Sin eventos `FileVersionPurged` (no hay consumidores que tengan que reaccionar en un servidor recién reconstruido) **(decisión local)**.
- Paso de reinicio (`IPostRestoreStep`): reencola las tareas de miniaturas de las Versiones actuales de imágenes que no tengan las suyas.

## 17. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23, con la revisión del PR #23; issues [0415](../../issues/11-replica/0415-ampliar-fileversionpurged-con-antepasados-nombre-y-version-actual.md), [0420](../../issues/11-replica/0420-retener-en-el-gc-los-blobs-purgados-antes-de-replicarse.md), [0429](../../issues/11-replica/0429-restaurar-nodos-sueltos-desde-la-replica-a-un-espacio.md) y [0430](../../issues/11-replica/0430-reconstruir-el-servidor-desde-la-replica-con-restore-from-replica.md)). Replication replica a S3 ([replication-s3.md](replication-s3.md)). Decisión del usuario: el S3 **implementa `IBlobHoldProvider`** y retiene hasta **14 días** los Blobs pendientes de un Destino activo ([ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), aplica [Q45](../research/05-preguntas-resueltas.md#q45)). Cambios aditivos; la API REST de Storage no cambia.

### 17.1 Retenciones en el GC

- **Primera implementación** de `IBlobHoldProvider` (§3.3), en Replication. El GC consulta **todas** las implementaciones registradas: en el *mark*, una retención cuenta como una referencia (el Blob no se marca huérfano o se le limpia `OrphanedAt`); en el *sweep*, `TryBeginDeleteAsync` vuelve a consultarlas bajo el bloqueo de la fila junto con el recuento de Versiones y miniaturas. Si alguna retiene el hash, no hay borrado. El invariante de §6.9 no cambia: una retención es una referencia más.
- **Consulta por lotes** (aditiva): `Task<IReadOnlySet<string>> FilterHeldAsync(IReadOnlyCollection<string> sha256s, CancellationToken ct)` en `IBlobHoldProvider`, con implementación por defecto que llama a `IsHeldAsync` uno a uno. El *mark* la usa por lote de hashes; el *sweep*, `IsHeldAsync` bajo el bloqueo.
- **Fallo del proveedor de retenciones** (por ejemplo, la base de datos de Replication no responde): el GC trata el hash como **retenido** y no borra nada en esa pasada (**modo seguro**), y lo registra en `MaintenanceRun` **(decisión local)**. Tras `HoldProviderFailureAlertAfter` (3, **propuesta local**) pasadas seguidas así, publica el fallo de mantenimiento `gc_holds_unavailable` por el mecanismo de §15.2 (avisos del sistema a los superadmins) y el panel de salud lo muestra; se cierra con la primera pasada sin fallo (revisión del PR #23).
- Tras liberarse una retención, el Blob necesita la gracia completa (`BlobGcGracePeriod`, 7 días) desde que se marca huérfano: lo purgado puede vivir hasta 14 + 7 días en el almacén.
- Estadísticas del GC: `heldSkipped` (recuento de candidatos retenidos).

### 17.2 Evento `FileVersionPurged`

Gana, de forma **aditiva**, los campos que Replication necesita para decidir qué **vínculos** retienen el Blob sin consultar un Nodo que quizá ya se ha purgado ([replication-s3.md §12](replication-s3.md#12-retención-en-el-gc), revisión del PR #23):
- `SpaceId`;
- `AncestorIds`: los antepasados del Nodo en el momento de la purga, del padre al Nodo raíz del Espacio (de `NodeClosure`, leídos en la misma transacción que la purga);
- `Name`: el nombre del `File`;
- `WasCurrent`: si la Versión purgada era la actual.

Los rellenan **todos** los puntos que publican el evento: la purga y el reemplazo de Versiones al crear una nueva con el versionado desactivado (0055), borrar Versiones anteriores (0058), la retención (0060), la papelera (0062) y la eliminación de un Espacio (0068); el issue 0415 los cubre con un test que recorre todos los motivos (`Retention`, `Manual`, `Trash`, `Replaced`, `SpaceDeleted`). Los consumidores existentes ignoran los campos nuevos. Las demás filas de §7.1 que mencionaban E11 (`NodeCreated`, `NodeMoved`, `FileVersionCreated`…) **no** se consumen: la réplica compara su inventario con el estado de réplica en cada Ejecución, como el export de E10. Replication consume `FileVersionPurged`, `SpaceDeleted` y `NodePurged`.

### 17.3 Restauración desde la réplica

- Replication usa `IStorageIngestion` (`StoreBlobAsync`, `EnsureFolderPathAsync`, `CommitVersionAsync`, `ValidateName`) para restaurar Nodos sueltos con la principal de quien lo pide (cualquier usuario con `restore` y `read`, U3 de la revisión del PR #23): las reglas de autorización (`write` sobre el destino), cuota y conflictos son las de siempre. **No** usa `IsBlobAvailableAsync` ni el `link` por hash: el contenido siempre sale de la réplica, para que conocer un hash no dé acceso a un contenido local (*confused deputy*). El test de arquitectura que limitaba esta fachada a Ingest y Backup admite también Replication.
- `CommitVersionRequest` gana `Origin` opcional (`Upload` por defecto, `ReplicaRestore`), aditivo, que solo cambia la auditoría de la Versión creada (`storage.version.created` con `origin = replica_restore` y el Destino) **(decisión local)**.
- `StoreBlobAsync` **sí** comprueba el hash (decisión del usuario en la revisión de 0055; la versión inicial de 0055 no lo hacía): calcula el SHA-256 mientras `IBlobStore.PutAsync` lee el contenido y **falla en la última lectura** si no coincide, así que el motor no llega a completar un objeto con otro contenido, la confirmación no ocurre y el resultado es `HashMismatch`. Ingest ya lo comprueba antes sobre el *staging* (§6.5), así que en el camino normal no se dispara. Replication puede pasar su propio flujo verificador: es redundante pero inocuo.
- **Reconstrucción desde la réplica**: `IStorageDisasterRecovery` (§16.3) sin cambios; el comando `restore-from-replica` lo usa igual que `restore-from-export`.

## 18. Miniaturas (issue 0066)

**Implementado en 0066.** Complementa §6.10 y §6.14 (N7).

- **Modelo.** `thumbnail_tasks` (clave `BlobHash`; `Status` Pending, Processing, Ready, Failed, Unsupported; `Attempts`, `NextAttemptAt`, `LeasedUntil`, `LastError`) y `thumbnails` (clave `BlobHash` + `Size` S o M; `ThumbBlobHash`, `Width`, `Height`). Las miniaturas son WebP guardados como Blob normales (`IStorageIngestion.StoreBlobAsync`). Todas las claves ajenas son `Restrict`: solo el GC borra filas de `blobs`.
- **Encolado.** `FileVersionCreatedThumbnailHandler` (evento en proceso, sin *outbox*) hace un `INSERT … ON CONFLICT DO NOTHING` solo para Blobs `Present`. Si se pierde el evento, `GET /api/nodes/{id}/thumbnail` encola de forma perezosa.
- **Trabajo.** `ThumbnailWorkerService` (Jobs, `BackgroundService`) lanza `Thumbnails.Concurrency` bucles; cada uno ejecuta `ProcessThumbnails.RunOnceAsync` y, sin trabajo, espera `Maintenance.ProcessThumbnailsPollInterval`. No usa `IMaintenanceLock`: `FOR UPDATE SKIP LOCKED` y el arrendamiento ya evitan que dos trabajadores tomen el mismo Blob. Arrendamiento (N7) = `TimeoutSeconds` + 60 s; la generación va fuera de toda transacción y el registro es una segunda transacción corta que bloquea el origen y los WebP en orden de hash (§6.4). `Complete` y `Release` exigen `Processing` y el mismo `LeasedUntil`.
- **Reintentos.** Un fallo permanente (límite de píxeles o de bytes superado) acaba en `Failed` sin reintento. Un fallo de decodificación (por ejemplo, archivo truncado) se reintenta con espera 30 s × 4^(intento−1) hasta `Thumbnails.MaxAttempts`; después `Failed` (`attempts_exhausted`). Un formato no soportado, o HEIC con `Thumbnails.HeicEnabled = false`, acaba en `Unsupported` y no es un fallo. Si el origen deja de estar `Present` (al reclamar la tarea o mientras se genera), la tarea se **descarta** (`DiscardAsync` la borra, `Discarded`) y los WebP quedan para el GC; no queda en `Failed`. Un apagado del proceso no gasta intento (`ReleaseAsync(..., refundAttempt: true)` devuelve la tarea a `Pending`); un tiempo agotado (`timeout`) sí lo gasta.
- **Tiempo máximo y decodificaciones colgadas.** La generación se espera con `WaitAsync(timeout)`: al vencer, el bucle queda libre y el intento se cuenta (`timeout`, reintento con espera). El decodificador nativo no se puede interrumpir, así que **sigue ejecutándose**: `AbandonedDecodes` (singleton) guarda su archivo temporal (se borra al terminar, `DeleteOnClose`) y mientras haya alguna decodificación abandonada `RunOnceAsync` devuelve `Idle` y ningún bucle toma otra imagen, para que la memoria no se acumule.
- **Generador (desvío de la firma de §3).** `IThumbnailGenerator.GenerateAsync(stream, formato, ThumbnailSpec, ct)` devuelve S (256) y M (1024) de **una sola** decodificación (recomendación del spike): `ThumbnailSpec` lleva los dos lados, `MaxSourcePixels` y la calidad (WebP 80). Con SkiaSharp (`SKCodec`) el límite de píxeles se decide con la cabecera, antes de decodificar; el JPEG se decodifica a escala 1/8, 1/4 o 1/2 (la menor que deja el lado ≥ M); se aplica la orientación EXIF y nunca se amplía. HEIC usa Magick.NET Q16: `MagickImageInfo` (con `MagickReadSettings { Format = Heic }`, igual que la lectura) para las dimensiones, reducción al lado M **antes** de orientar, `AutoOrient`, `Strip`, 8 bits, PNG intermedio y la misma ruta de Skia; un aviso (`Warning`) de Magick cuenta como error (spike S6; se mantiene hasta ver el resultado con fotos reales, §18.1). Magick queda acotado: una política de seguridad (`MagickNET.Initialize` con `policy.xml` en memoria) deniega todos los codificadores salvo HEIC/HEIF (lectura) y PNG (escritura, el intermedio), más delegados, filtros, módulos y rutas `@`; y `ResourceLimits` se fija una vez con la primera configuración: `Width`/`Height` 65 536, `Area` = 8 bytes × `MaxSourcePixels` y `Memory` = el doble (la copia del reescalado). Ambos son del proceso: cambiar `Thumbnails:MaxSourcePixels` aplica a Magick tras reiniciar; la comprobación de la cabecera aplica al momento. Un test del contrato fija que Magick no lee nada que no sea HEIC.
- **GC.** La fuente única del recuento es `CountByHashAsync`: suma `file_versions` y `thumbnails` por `ThumbBlobHash`, así que el GC nunca borra un WebP referenciado. Al barrer un Blob origen, `TryBeginDeleteAsync` borra sus filas de `thumbnails` y `thumbnail_tasks`; `CompleteDeleteAsync` vuelve a borrar las tareas por si se encoló una tras empezar el borrado. Los WebP pierden su referencia y el siguiente *mark* los marca huérfanos (y corrige `RefCount` como deriva), por lo que no se decrementan en el *sweep*. La papelera (0062), la retención (0060) y la eliminación de Espacios (0068) solo borran `file_versions`: las filas de `blobs` y sus miniaturas pasan siempre por el GC.
- **API.** `GET /api/nodes/{id}/thumbnail?size=s|m&versionId=` (por defecto `m`). Permisos como el contenido: `read` para la Versión actual, `history` para una anterior. Responde `image/webp` con `ETag` = hash del WebP, `Cache-Control: private, no-cache` y `X-Content-Type-Options: nosniff`. El acceso se comprueba en cada petición, así que el navegador puede guardar la imagen pero debe preguntar antes de usarla. `If-None-Match` se evalúa **antes** de abrir el objeto en el motor (`NodeThumbnails.GetAsync(..., alreadyHas)`): acepta listas, `*` y validadores débiles (`W/`) y responde `304` con las mismas cabeceras sin tocar el motor. Sin miniatura: `404 thumbnail_not_available` con la extensión `status` (`pending`, `failed`, `unsupported` o `unavailable`; este último cuando el Blob de la Versión no está `Present` y por eso no se encola nada). Un `size` desconocido da `400 invalid_thumbnail_size`. Si el WebP falta en el motor: `500 blob_missing` y auditoría del GC `blob_missing`.
- **Conocido (no resuelto en 0066).** (1) La variante de integración del modelo de propiedades de 0064 no incluye miniaturas; las cubre la variante unitaria (generar, registrar, incluido el registro descartado, y barrer el origen, con la invariante «ninguna fila de `thumbnails` apunta a un Blob ausente o no `Present`») y los escenarios deterministas de integración con el barrido real. (2) La guarda del origen en el registro es redundante con el borrado de la tarea en `TryBeginDeleteAsync` más la comprobación del arrendamiento: no hay mutación que la distinga; se mantiene como defensa y `CompleteDeleteAsync` borra además las filas `thumbnails` del hash en `Deleting`. (3) Una decodificación colgada no se puede matar: ocupa su hilo y su memoria hasta que termine o se reinicie el proceso. (4) Los límites de recursos de Magick son del proceso (§ arriba). (5) La imagen de Docker publica solo para la arquitectura de la imagen (`linux-x64` o `linux-arm64`, `--self-contained false`): 73 MB publicados frente a 739 MB con todas las plataformas.
- **Ajuste nuevo.** `Storage:Thumbnails:HeicEnabled` (por defecto `true`).
- **Dependencias** (aprobadas por el usuario): `SkiaSharp`, `SkiaSharp.NativeAssets.Linux.NoDependencies` y `Magick.NET-Q16-AnyCPU` (solo en `Storage.Infrastructure`).

### 18.1 Prueba de HEIC con archivos reales (pendiente del usuario)

El entorno de desarrollo no puede codificar HEIC, así que la decodificación real de HEIC **no está verificada** (el test del contrato está en `Skip` con motivo). Hasta E4 (endpoint tus, issue 0115) el Servidor no tiene subida de contenido por HTTP: las Versiones solo se crean con la fachada de ingestión. Por eso la prueba con fotos reales es un test de integración que arranca el **Host real** con PostgreSQL (Testcontainers), guarda cada foto como Versión con la misma fachada que usará Ingest, deja correr el trabajador, pide `GET /api/nodes/{id}/thumbnail?size=m|s` por HTTP y escribe los WebP para mirarlos.

1. Requisitos: .NET 10 y Docker en marcha. Copiar 2 o 3 fotos `.heic` de un iPhone (con y sin rotación) a un directorio, por ejemplo `~/heic-pruebas`.
2. Desde la raíz del repositorio:
   ```bash
   HEIC_SAMPLES_DIR=~/heic-pruebas HEIC_OUT_DIR=~/heic-pruebas/out \
     dotnet test tests/Integration -c Release \
     --filter "FullyQualifiedName~Real_HEIC_photos_get_both_thumbnails" --logger "console;verbosity=detailed"
   ```
   Sin `HEIC_SAMPLES_DIR` el test se omite con su motivo. `HEIC_OUT_DIR` es opcional (por defecto `<muestras>/out`).
3. Resultado esperado: el test pasa y `out/<nombre>.m.webp` y `out/<nombre>.s.webp` existen; abrirlos: orientación correcta, sin zonas grises, lado mayor de 1024 y 256 px (el test falla si el lado mayor supera el tope o queda por debajo de su mitad; una foto pequeña no se amplía).
4. Si falla, el mensaje del test trae por foto el código HTTP y de la fila de `thumbnail_tasks`: `Status`, `Attempts` y `LastError`. Lectura: `decode_warning: ...` = Magick avisó (hoy cuenta como error: decidir tras ver el aviso); `decode_error: <Excepción>`; `not_decodable`; `exceeds MaxSourcePixels`; `timeout`. Estado `Unsupported` sin error = `Storage:Thumbnails:HeicEnabled=false` o el archivo no es HEIC.
5. Para ver la fila a mano con un Servidor propio (por ejemplo el compose de `deploy/` y un Espacio con la fachada de ingestión): `SELECT "BlobHash","Status","Attempts","LastError","NextAttemptAt" FROM storage.thumbnail_tasks ORDER BY "UpdatedAt" DESC;`. Para descartar el decodificador de HEIC: `Storage__Thumbnails__HeicEnabled=false` (la tarea acaba `Unsupported`, sin error).
6. Alternativa sin Servidor: el arnés del spike S6 (`dotnet s6-heic-harness.dll --lib magick --file <ruta> --out out/x --repeat 1 --threads 1`).
