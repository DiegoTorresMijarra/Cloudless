# 03 — Arquitectura propuesta

## 1. Vista general

```
┌──────────────────────────── Clientes ────────────────────────────┐
│ PWA Angular (navegador / desktop instalada)                       │
│ App Android = PWA en Capacitor + plugin Kotlin (motor de backup)  │
│ Agente PC (.NET Worker Service, Windows/Linux)                    │
│ Agentes IA (clientes MCP)                                         │
└──────────────┬───────────────┬──────────────┬─────────────────────┘
               │ REST/JSON     │ tus          │ MCP Streamable HTTP
┌──────────────▼───────────────▼──────────────▼─────────────────────┐
│ Servidor Device Cloud (.NET 10, monolito modular, Docker)         │
│  Adaptadores de entrada: Api · Upload(tus) · Mcp · Scheduler      │
│  Aplicación (casos de uso)  ──  Dominio                           │
│  Adaptadores de salida: PostgreSQL · BlobStore(S3) · Identity     │
│                         Replication(S3/Drive/OneDrive/LocalDisk)  │
│                         Import(Takeout/Apple/Drive/OneDrive)      │
└──────┬───────────────┬───────────────┬───────────────┬────────────┘
       │               │               │               │
  PostgreSQL     SeaweedFS|RustFS   Discos externos   Nubes externas
  (metadatos)    (blobs CAS)        (export/DR)       (opcional)
```

Despliegue en el portátil NAS con `docker compose`: `devicecloud-server`, `postgres`, `blobstore` (SeaweedFS o RustFS) y, opcionalmente, `caddy` para el modo internet (perfil `proxy`, [Q12](04-handoff-especificador.md#preguntas-abiertas)). Para el modo VPN se usa Tailscale en el host. La PWA la sirve el propio servidor, en el mismo origen que la API ([Q30](04-handoff-especificador.md#preguntas-abiertas)).

> **Nota (2026-11-24)**: el «Agente PC (.NET Worker Service)» del diagrama ya no es un servicio del sistema: es un **proceso del usuario** (tarea programada oculta en Windows, `systemd --user` en Linux), con CLI y sin UI ni puerto local ([ADR-0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), que sustituye a ADR-0011; [agente-pc.md](../modules/agente-pc.md)). Sigue usando el modelo de Worker Service de .NET como anfitrión.

## 2. Módulos (monolito modular)

Cada módulo es un conjunto de proyectos con su dominio, casos de uso y puertos. La comunicación entre módulos se hace por interfaces públicas o eventos de dominio en proceso, nunca accediendo a internals de otro módulo.

| Módulo | Responsabilidad | Puertos de salida principales |
|---|---|---|
| **Identity** | Usuarios, roles globales, dispositivos, tokens/API keys, login | `IIdentityProvider`, `IUserRepository`, `ITokenStore` |
| **Authorization** | Evaluar permisos efectivos (rol + ACL heredable + scopes de token) | `IAclRepository` |
| **Storage** (núcleo) | Espacios, árbol de nodos, versiones, papelera, retención, GC, cuotas (espacio y usuario), miniaturas de imágenes | `INodeRepository`, `IBlobStore`, `IBlobIndex`, `IThumbnailGenerator` |
| **Ingest** | Sesiones de subida tus, verificación de hash, alta de versión | `IUploadStagingStore`, `IBlobStore` |
| **Backup** | Dispositivos, jobs, manifiestos, ejecuciones e informes | `IJobRepository` |
| **Replication** | Destinos de réplica y export (nubes y discos locales), planificación, estado por destino | `IReplicationTarget`, `ISecretStore`, `IContentCipher` |
| **Migration** | Import/export puntual (Takeout, Apple, Drive, OneDrive) | `IImportSource`, `IExportSink` |
| **Approvals** | Solicitudes de aprobación humana para acciones destructivas (MCP y otras) | `IApprovalRepository` |
| **Notifications** | Avisos de aprobaciones pendientes, fallos de backup, export completado, disco lleno, cuota superada | `INotificationChannel` (Web Push, notificación local Android, webhook) |
| **Audit** | Registro de quién hizo qué (usuario/dispositivo/token/IA) | `IAuditLog` |
| **Settings** | Configuración global, cuotas, política por defecto ([ADR-0022](../adr/0022-once-modulos-con-notifications-y-settings.md): proyecto `DeviceCloud.Settings.*`; la administración de cada área sigue en su módulo) | `ISettingsRepository` |

Adaptadores de entrada (proyectos `*.Api`, `*.Mcp`, `*.Upload`, `*.Jobs`) que llaman a los mismos casos de uso.

Contratos ([Q8 y Q9](04-handoff-especificador.md#preguntas-abiertas)): `DeviceCloud.<Modulo>.Contracts` contiene los DTOs de entrada y salida de los casos de uso, las interfaces de fachada pública del módulo y los eventos que publica (sin entidades, sin puertos de salida y sin referencias a otras capas del módulo). `Shared/DeviceCloud.Contracts` es otra cosa: solo los DTOs que consumen los clientes .NET (agente PC, `DeviceCloud.Client`), es decir, el protocolo de backup (manifiestos, Ejecuciones, Jobs para el agente y tus), sin referencias a código de servidor. El resto de DTOs de la API REST (los que solo usa la PWA) siguen en `DeviceCloud.Api`, como en E1 y E2. El adaptador de entrada mapea entre los DTOs del protocolo y los de los módulos. Los adaptadores fuera del MVP (`Replication.GoogleDrive`, `Replication.OneDrive`, `Import.AppleExport`) se crean con su épica ([Q11](04-handoff-especificador.md#preguntas-abiertas)).

### Estructura de solución sugerida

```
src/
  Server/
    DeviceCloud.Host/                      # composición, Program.cs
    Modules/
      Storage/
        DeviceCloud.Storage.Domain/
        DeviceCloud.Storage.Application/   # casos de uso + puertos
        DeviceCloud.Storage.Infrastructure/# EF Core
      Identity/ …  Authorization/ …  Backup/ …  Replication/ …  Migration/ …
    Adapters/
      DeviceCloud.Adapters.BlobStore.S3/   # SeaweedFS y RustFS (mismo adaptador, perfiles)
      DeviceCloud.Adapters.BlobStore.FileSystem/  # tests y despliegues mínimos
      DeviceCloud.Adapters.Replication.S3/
      DeviceCloud.Adapters.Replication.LocalDisk/
      DeviceCloud.Adapters.Replication.GoogleDrive/
      DeviceCloud.Adapters.Replication.OneDrive/
      DeviceCloud.Adapters.Identity.OpenIddict/
      DeviceCloud.Adapters.Import.Takeout/
      DeviceCloud.Adapters.Import.AppleExport/
    Inbound/
      DeviceCloud.Api/                     # REST (Minimal APIs)
      DeviceCloud.Upload/                  # tus
      DeviceCloud.Mcp/                     # servidor MCP
      DeviceCloud.Jobs/                    # planificador (retención, GC, réplica)
  Shared/
    DeviceCloud.Contracts/                 # DTOs y contratos del protocolo
    DeviceCloud.Client/                    # cliente .NET (agente PC)
  Agents/                                  # E6: ver docs/modules/agente-pc.md §2.1 (ADR-0031)
    DeviceCloud.Agent.Pc/                  # raíz de composición: CLI y proceso en segundo plano (devicecloud-agent)
    DeviceCloud.Agent.Pc.Core/             # motor de backup, restauración, pauta y puertos de plataforma
    DeviceCloud.Agent.Pc.State.Sqlite/     # estado local e índice (SQLite)
    DeviceCloud.Agent.Pc.Platform.Windows/ # adaptadores de Windows
    DeviceCloud.Agent.Pc.Platform.Linux/   # adaptadores de Linux
  Web/
    devicecloud-pwa/                       # Angular + Capacitor
      android/                             # E7: ver docs/modules/app-android.md §2.1 (ADR-0010, ADR-0033)
        engine/                            # motor de backup en Kotlin/JVM, sin Android
        devicecloud-backup/                # plugin de Capacitor: adaptadores de plataforma y puente
        app/                               # concha: MainActivity, CSP, navegación, actualización
tests/
  Contracts/                               # suites de contrato por puerto
  Unit/  Integration/  E2E/
deploy/
  docker-compose.yml                       # perfiles seaweedfs | rustfs (alias blobstore) y proxy (Caddy)
docs/  (este material)
```

## 3. Modelo de datos (núcleo)

```
Space(Id, Name, OwnerUserId, QuotaBytes?, RetentionPolicy, TrashDays, CreatedAt)
     -- RetentionPolicy por defecto: MaxVersions=10, MaxAgeDays=90 (lo que se cumpla antes); TrashDays=30
UserQuota(UserId, QuotaBytes)                      -- cuota por usuario, además de la del espacio
UsageCounter(ScopeType{Space|User}, ScopeId, UsedBytes)  -- mantenido transaccionalmente
Group(Id, Name)
GroupMember(GroupId, UserId)
Thumbnail(BlobHash, Size{S|M}, ThumbBlobHash)      -- miniaturas de imágenes, derivadas del blob
Node(Id, SpaceId, ParentId?, Kind{Folder|File|DeviceRoot}, Name, NormalizedName,
     DeviceId?, State{Active|Trashed}, TrashedAt?, TrashedBy?, CreatedAt, UpdatedAt)
     -- único (ParentId, NormalizedName) entre los activos
NodeClosure(AncestorId, DescendantId, Depth)       -- herencia de ACL y consultas de subárbol
FileVersion(Id, NodeId, BlobHash, Size, SourceMTime, UploadedAt,
            UploadedByPrincipal, DeviceId?, IsCurrent)
Blob(Hash PK, Size, StoredAt, RefCount, EncryptionInfo?)
Ace(NodeId, PrincipalType{User|Group}, PrincipalId, Allow[flags], Deny[flags])
     -- el principal de una ACE es solo usuario o grupo (ADR-0007, Q51); Dispositivos y Tokens
     -- no tienen ACEs: sus límites salen del DeviceRoot, de los Jobs y de los scopes
NotificationChannel(Id, UserId, Kind{WebPush|AndroidLocal|Webhook}, Config, Events[])
     -- Nota (2026-11-24): modelo desfasado; vigente en [notifications.md §3](../modules/notifications.md) y [ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md): Kind{WebPush|Android|Webhook}, EnabledTypes por canal, sin Telegram ni UnifiedPush
Device(Id, UserId, Name, Platform, CredentialId, LastSeenAt, Revoked)
BackupJob(Id, DeviceId, TargetNodeId, Sources[], Schedule, Filters, DeleteMode, Enabled)
BackupRun(Id, JobId, StartedAt, FinishedAt, Status, Stats)
Token(Id, OwnerUserId, Kind{ApiKey|Ai}, ScopeNodeIds[], ScopeActions, ExpiresAt, Revoked)
ReplicationTarget(Id, Kind{S3|GoogleDrive|OneDrive|LocalDisk|Rclone}, ConfigRef, SecretRef, Encrypt, Mode)
ReplicationBinding(Id, TargetId, NodeId, Schedule, Mode, LastRunAt, LastStatus)
ReplicaState(TargetId, BlobHash|VersionId, RemoteRef, ReplicatedAt)
ApprovalRequest(Id, RequestedBy, Operation, ParamsHash, Status, ExpiresAt, DecidedBy?)
AuditEntry(Id, At, Principal, Action, NodeId?, Details)
```

> **Nota (2026-11-24)**: el campo `Encrypt` de `ReplicationTarget` ya no es opcional para la réplica a la nube: el cifrado es **obligatorio** en todo Destino de réplica, con una clave maestra por Destino ([ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), que sustituye parcialmente a ADR-0014 y ADR-0015). El modelo vigente de Replication está en [replication.md §2](../modules/replication.md#2-modelo-de-datos) y [replication-s3.md](../modules/replication-s3.md).

### Clave de blob en el motor
`blobs/{hash[0..2]}/{hash[2..4]}/{hash}`. El contenedor del motor es único (`devicecloud-blobs`), salvo que el spike aconseje separarlo.

## 4. Autorización

Evaluación de `Can(principal, action, node)`. El orden definitivo (primero los límites de Tokens, Dispositivos y Sesiones de clientes OAuth; después superadmin, propietario, admin asignado y ACL) y la inmunidad a `deny` del propietario y del admin asignado están en [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) y en [authorization.md §5.1](../modules/authorization.md#51-pasos). El control total del superadmin y el del admin asignado solo valen en una Sesión `Pwa`; sus Tokens, Sesiones `OAuthClient` y Dispositivos se evalúan con la propiedad, la ACL y sus scopes ([ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [Q70](04-handoff-especificador.md#preguntas-abiertas)). Esta lista es el resumen de partida:

1. `superadmin` → permitido (siempre auditado).
2. `admin` → permitido si el espacio del nodo está entre sus espacios asignados: los asignados explícitamente y, de forma dinámica, los que tienen como propietario actual a un usuario asignado a ese admin, incluido su espacio personal y sus `DeviceRoot` ([Q53](04-handoff-especificador.md#preguntas-abiertas)).
3. Si el principal es un **token**: primero se exige que `action ∈ token.ScopeActions` y que `node` esté en algún subárbol de `token.ScopeNodeIds`; después se evalúa como su usuario propietario (intersección).
4. Si el principal es un **dispositivo**: se evalúa como su usuario, restringido a sus `DeviceRoot` y a los destinos de sus jobs.
5. **ACL heredable**: se recorre desde el nodo hacia la raíz (`NodeClosure` ordenado por profundidad); la primera ACE encontrada para el principal (o sus grupos, si se añaden) decide. Dentro de una ACE, `Deny` gana a `Allow`.
6. El propietario del espacio tiene todos los permisos sobre él.
7. Por defecto, denegado.

Las decisiones se cachean por petición. Todas las mutaciones se auditan.

## 5. Flujos clave

### 5.1 Backup incremental (dispositivo → servidor)
1. El agente escanea los orígenes del job y compara con su **índice local**: si `tamaño` y `mtime` no cambian, se omite sin leer el fichero.
2. Para los candidatos calcula SHA-256 (en streaming).
3. Envía un **manifiesto** por lotes: `POST /backup/runs/{id}/manifest [(ruta, tamaño, mtime, hash)]`.
4. El servidor responde por entrada: `unchanged` (la versión actual ya tiene ese hash), `link` (el blob ya existe y el usuario del dispositivo ya tiene una versión con él, por ejemplo subida desde otro de sus dispositivos: se crea la versión sin transferir bytes; prueba de posesión de [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md), [Q71](04-handoff-especificador.md#preguntas-abiertas)) o `upload` (hay que subir; si el blob ya existía, el almacenamiento no lo guarda dos veces).
5. Para `upload`: subida con tus; al terminar, el servidor recalcula el hash, guarda el blob si no existía y crea la `FileVersion`.
6. Borrados en origen según `DeleteMode` del job: `keep` (no hace nada) o `propagate` (el nodo pasa a la papelera).
7. Cierre de la ejecución con estadísticas; el agente actualiza su índice.

### 5.2 Restaurar / descargar
`GET /nodes/{id}/content?version=` → el servidor comprueba permisos (`read` o `history`) y transmite desde el motor (con soporte de rangos).

### 5.3 Retención, papelera y GC (trabajos del servidor)
- **Retención**: por espacio, se marcan como eliminables las versiones no actuales que excedan `MaxVersions` o `MaxAgeDays`.
- **Papelera**: los nodos con `TrashedAt + TrashDays < ahora` se purgan (nodo y versiones).
- **GC de blobs**: borra los blobs con `RefCount = 0` tras un periodo de gracia (protege subidas en curso y réplicas pendientes).

> **Nota (2026-11-24)**: el GC ya no protege sin límite las «réplicas pendientes»: solo retiene lo que el servidor purga antes de replicarlo, dentro del alcance de un vínculo de un Destino de réplica activo, durante 14 días como mucho y con tope por Destino ([ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md), punto 6, que sustituye parcialmente a ADR-0015; [storage.md §17](../modules/storage.md)).

### 5.4 Réplica / export programado
Por cada `ReplicationBinding` se calcula el delta contra `ReplicaState` y se envían los blobs/versiones nuevos al adaptador del destino (con cifrado opcional). Los destinos de nube están desarrollados pero fuera de las pruebas del MVP. El destino **LocalDisk** (§5.6) sí entra en el MVP.

> **Nota (2026-11-24)**: el cifrado de la réplica a la nube es **obligatorio**, no opcional ([ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md)); el export a disco externo sigue en claro. El flujo vigente de la réplica (estado en el servidor, papelera remota, reconciliación) está en [ADR-0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) y [replication-s3.md](../modules/replication-s3.md).

### 5.5 Acción destructiva desde MCP
`tool: delete_node` → autorizar → si es destructiva: devolver `input_required` (MRTR) con resumen escapado → el cliente reintenta con la confirmación → ejecutar. Si el cliente no soporta MRTR o el agente no tiene humano: crear `ApprovalRequest` → aprobación desde la PWA → la ejecución se completa (o el agente la reintenta con el id de aprobación).

> **Nota (2026-11-24)**: la acción aprobada se ejecuta **con la identidad del dueño** de la credencial de la IA, en su Sesión `Pwa` y con sus permisos; solo él aprueba, la solicitud caduca a la hora y el superadmin solo puede rechazarla ([ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md), [Q113](04-handoff-especificador.md#preguntas-abiertas)). Las acciones sensibles y la gestión de Jobs pasan siempre por aprobación ([ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)) y algunas exigen reautenticación ([ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)). Detalle en [approvals.md](../modules/approvals.md) y [mcp.md](../modules/mcp.md).

### 5.5b Cuotas y miniaturas
- **Cuotas**: cada espacio y cada usuario pueden tener cuota. Se cuenta el tamaño lógico (cada versión cuenta, aunque el blob esté deduplicado) para que el usuario entienda su consumo. Se avisa al 80 % y se rechaza al 100 %. Al crear una versión fuera de un backup (subida desde la PWA, restauración) se comprueban la cuota del espacio y la del usuario que sube, contando también lo reservado por los backups en curso.
- **Cuotas en los backups: plan completo con reserva** (decisión del usuario para E4, [Q81](04-handoff-especificador.md#preguntas-abiertas)). El agente envía el plan entero de la ejecución y, al cerrarlo, el servidor suma los bytes de las entradas `link` y `upload`. Si no caben enteros en la cuota del espacio **y** en la del usuario, la ejecución se rechaza con `507 quota_exceeded` (con lo que falta por ámbito) **antes de transferir nada**. Si caben, se **reservan** en los dos contadores y cada versión del plan consume su parte al crearse, sin volver a comprobar la cuota, aunque un admin la baje durante la ejecución ([Q80](04-handoff-especificador.md#preguntas-abiertas)). La reserva se libera al terminar la ejecución y caduca si nadie la prorroga. Solo una alta que **pierde su reserva** (caducada o liberada antes de crear su versión) se comprueba con la regla normal y puede acabar como `quota_exceeded` para esa entrada, nunca por encima de la cuota. Detalle en [backup.md §2.5](../modules/backup.md#25-reserva-de-cuota) y [storage.md §2.7](../modules/storage.md#27-reservas-de-cuota-e4).
- **Miniaturas**: al ingresar un blob de imagen (JPEG, PNG, HEIC, WebP), un trabajo en segundo plano genera miniaturas S y M (adaptador por defecto con SkiaSharp para JPEG, PNG y WebP; HEIC con Magick.NET solo si el spike 0065 lo valida, [Q41](04-handoff-especificador.md#preguntas-abiertas)). Se guardan como blobs derivados y se purgan con su blob de origen. Vídeos y documentos quedan fuera del MVP.

### 5.6 Export a disco externo (recuperación ante fallo del servidor)
Ver [ADR-0019](../adr/0019-export-disco-externo.md).
- Un disco se **registra** como destino `LocalDisk`: se escribe dentro de la carpeta `DeviceCloud-Export/` del disco un fichero marcador `.devicecloud-target.json` con el id del destino ([ADR-0019](../adr/0019-export-disco-externo.md), [Q14](04-handoff-especificador.md#preguntas-abiertas)). Así se reconoce cuando se vuelve a conectar, aunque cambie la letra o el punto de montaje.
- **Disco en el servidor**: el contenedor monta `/media` (o la ruta configurada) con propagación `rslave`, de modo que los discos conectados en caliente aparecen dentro. El servidor detecta el marcador y ejecuta el export (manual o "al conectar").
- **Disco en el PC**: lo detecta el agente PC, que descarga del servidor y escribe en el disco con los permisos de su usuario.
- **Formato** del disco:
  ```
  DeviceCloud-Export/
    .devicecloud/            # manifiesto, metadatos (versiones, ACL), dump de BD opcional
    <Espacio>/<árbol legible con la versión actual de cada fichero>
    .devicecloud/versions/   # opcional: versiones anteriores en CAS
  ```
  La copia es **legible sin la app** (se abre en cualquier PC) y además permite reconstruir un servidor nuevo importándola.
- Incremental por hash usando el manifiesto del propio disco. Al terminar se verifica (re-hash por muestreo o completo, configurable) y se registra el resultado.

## 6. API (resumen)

| Área | Ejemplos |
|---|---|
| Árbol | `GET /spaces`, `GET /nodes/{id}/children`, `POST /nodes/{id}/folders`, `PATCH /nodes/{id}` (mover/renombrar), `DELETE /nodes/{id}` |
| Contenido | `GET /nodes/{id}/content`, `GET /nodes/{id}/versions`, `POST /nodes/{id}/versions/{v}/restore` |
| Papelera | `GET /spaces/{id}/trash`, `POST /trash/{nodeId}/restore` |
| Backup | `POST /devices/register`, `GET/PUT /devices/{id}/jobs`, `POST /backup/runs`, `POST /backup/runs/{id}/manifest`, `/uploads` (tus) |
| Admin | usuarios, roles, asignación de espacios, ACL, tokens, destinos de réplica/export, ajustes |
| MCP | `/mcp` |

## 7. Requisitos no funcionales
- **Recursos**: debe funcionar holgadamente en un portátil (objetivo orientativo: < 1,5 GB de RAM entre todos los contenedores en reposo).
- **Integridad**: todo blob se verifica por hash al entrar y al exportar; nunca se borra un blob referenciado.
- **Observabilidad**: logs estructurados y OpenTelemetry; panel de salud en la PWA (espacio en disco, últimos backups por dispositivo, errores de réplica).
- **Seguridad**: TLS siempre fuera de la LAN; secretos de destinos cifrados en BD (Data Protection de ASP.NET Core); auditoría de toda acción de IA.
- **Recuperación**: el procedimiento de "servidor muerto → servidor nuevo desde disco externo" debe estar documentado y probado (test E2E).
