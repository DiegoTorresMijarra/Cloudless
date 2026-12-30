# Módulo Authorization

Épica: **E3 Autorización** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0009](../adr/0009-servidor-mcp.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0021](../adr/0021-politica-de-versionado-por-espacio-con-override.md), [0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) · Issues: [03-autorizacion](../../issues/README.md#e3-autorización-03-autorizacion)

> Este documento es el contrato del módulo para la épica E3. Las decisiones que no salen de los ADRs ni de las decisiones del usuario están marcadas como **(decisión local)** y se listan en el PR. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas).

## 1. Responsabilidad y límites

**Authorization** decide *si* un principal puede hacer una acción sobre un Nodo y *quién* administra qué. Gestiona:
- La **evaluación definitiva** de `Can(principal, acción, Nodo)` detrás del puerto `IAuthorizationService`, que ya existe desde E2 (issue 0049) con una implementación provisional. E3 sustituye esa implementación **sin cambiar el contrato ni a los llamantes** ([Q37](../research/05-preguntas-resueltas.md#q37)).
- La **ACL heredable**: ACEs de usuario y de grupo por Nodo, con `allow` y `deny`, y la **marca «sin herencia»** de una carpeta.
- Los **grupos de usuarios** planos y sus miembros.
- Las **asignaciones de admin** (`AdminAssignment`): qué Espacios y qué usuarios gestiona cada `admin`. Expone el alcance del admin a Identity y Storage con la fachada `IAdministrationScope`.
- La **explicación de permisos efectivos** («por qué puede o no puede»).
- La validación de los scopes de un Token en su emisión (`token.issue` por Nodo, [Q24](../research/05-preguntas-resueltas.md#q24)), como fachada que llama Identity.
- La auditoría de sus propias mutaciones y del acceso privilegiado del `admin` por asignación.

En E3 también se amplía el módulo **Audit** (§8.3–§8.5): columnas propias, agregación de entradas repetidas, retención configurable y consulta para `admin` y `superadmin`.

**No** hace (y dónde se hace):

| Fuera de Authorization | Dónde |
|---|---|
| Árbol de Nodos, `NodeClosure`, propietario del Espacio, mover y renombrar | Storage (E2). Authorization los **lee** con `IStorageQueries` y nunca escribe ni bloquea tablas de Storage |
| Rol global, estado de usuarios, Sesiones, Dispositivos y Tokens como credenciales | Identity (E1). Authorization lee el rol y el tipo de Sesión de `CurrentPrincipal` y consulta `IIdentityQueries` |
| Reglas de gestión de usuarios por rol (un `admin` no gestiona admins; último superadmin…) | Identity, `UserManagementPolicy` (E1). E3 solo añade la condición «asignado» (§12.1) |
| Destinos de los Jobs de un Dispositivo | Backup (E4). El punto de extensión `IDeviceReachContributor` (§3.3) se queda sin implementaciones: cada destino es un `DeviceRoot` del propio Dispositivo ([backup.md §2.2](backup.md#22-reglas-de-los-jobs)) |
| Explorador, diálogo de compartir, pantalla de permisos efectivos y visor de auditoría en la PWA | E5. E3 solo crea las pantallas de grupos y asignaciones, que cuelgan de la administración de usuarios de E1 (issue 0095). **Especificado en E5**: [pwa.md](pwa.md) |
| Aprobación humana de acciones sensibles pedidas por una IA (`share`, `admin`, `token.issue`) | Approvals y MCP (E8, [Q25](../research/05-preguntas-resueltas.md#q25)/[Q26](../research/05-preguntas-resueltas.md#q26)) |
| Mover Nodos entre Espacios | E5 ([Q38](../research/05-preguntas-resueltas.md#q38), resuelta: se permitirá; E2 y E3 mantienen `409 cross_space_move_not_supported`). **Especificado en E5**: storage.md §12.1; lo que cambia en Authorization, §14 |
| Edición de ajustes desde la PWA | Settings, con la administración de E5 ([Q17](../research/05-preguntas-resueltas.md#q17), resuelta) |

### Términos del módulo

Se usan los términos del [glosario](../research/01-glosario.md) (Principal, Rol global, ACE, ACL, Herencia + override, Scope, Admin delegado, acciones). Además, en este módulo:

| Término | Definición |
|---|---|
| **Marca «sin herencia»** (*corte de herencia*) | Propiedad de un `Folder` o `DeviceRoot`: al resolver la ACL de un Nodo de su subárbol, la búsqueda de ACEs se detiene en ella (cuentan sus propias ACEs, no las de sus ancestros) |
| **Nodo decisor** | Para un usuario y un Nodo, el Nodo más cercano (subiendo hasta la raíz o hasta la primera marca «sin herencia», incluida) con alguna ACE del usuario o de alguno de sus grupos. Sus ACEs deciden (ADR-0007) |
| **Asignación de admin** (`AdminAssignment`) | Relación `(admin, Espacio)` o `(admin, usuario)` que fija el alcance de un `admin` (glosario: Admin delegado). La gestiona el `superadmin` |
| **Espacios asignados de un admin** | Los asignados explícitamente con `(admin, Espacio)` **más**, de forma dinámica, los Espacios cuyo **propietario actual** es un usuario asignado con `(admin, usuario)`, incluidos su Espacio personal y sus `DeviceRoot` ([Q53](../research/05-preguntas-resueltas.md#q53), resuelta; [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)). Esta base solo vale en una Sesión `Pwa` del admin |
| **Base de la decisión** | Motivo de un `Allowed`: `Owner` (propietario del Espacio), `Superadmin`, `AdminAssignment` (admin con el Espacio entre sus Espacios asignados) o `Acl` |
| **Acceso privilegiado** | Acceso permitido con base `Superadmin` en un Espacio ajeno o con base `AdminAssignment`. Se audita (agregado, §8.3) |
| **Acciones sensibles** | `share`, `admin` y `token.issue`. Nunca las ejerce un Token, una Sesión `OAuthClient` ([Q26](../research/05-preguntas-resueltas.md#q26)) ni una Sesión `Device` ([Q49](../research/05-preguntas-resueltas.md#q49)), tampoco en su `DeviceRoot` |
| **Plantilla de permisos** | Conjunto con nombre de acciones (Lector, Editor, Gestor) que la PWA ofrece para rellenar una ACE. No es un permiso nuevo: la ACE guarda las acciones explícitas |

## 2. Modelo de datos

Esquema PostgreSQL `authorization` (ADR-0006, un esquema por módulo, migraciones propias). Fechas en UTC (`timestamptz`); identificadores `uuid` v7 generados en la aplicación. Los identificadores de usuario, Nodo y Espacio son los de Identity y Storage **sin clave foránea entre esquemas** (mismo criterio que Storage) **(decisión local)**.

### 2.1 Tablas

```
UserGroup(Id, Name, NormalizedName, ManagedByAdminUserId?, CreatedAt, CreatedByUserId, RowVersion)
     -- "Group" de la arquitectura §3; único NormalizedName
     -- ManagedByAdminUserId null = solo lo gestiona el superadmin

GroupMember(GroupId, UserId, AddedAt, AddedByUserId)
     -- PK (GroupId, UserId); índice (UserId); FK GroupId → UserGroup ON DELETE CASCADE

NodeAcl(NodeId PK, SpaceId, InheritanceCut, Version, UpdatedAt, UpdatedByUserId)
     -- existe si el Nodo tiene alguna ACE o la marca; Version sube en cada cambio (ETag)
     -- índice (SpaceId)

Ace(Id, NodeId, PrincipalType{User|Group}, UserId?, GroupId?, Allow, Deny,
    CreatedAt, CreatedByUserId, UpdatedAt, UpdatedByUserId)
     -- exactamente uno de UserId / GroupId según PrincipalType (CHECK)
     -- únicos (NodeId, UserId) y (NodeId, GroupId) (índices parciales)
     -- índices (UserId) y (GroupId); FK NodeId → NodeAcl ON DELETE CASCADE
     -- FK GroupId → UserGroup ON DELETE CASCADE
     -- Allow y Deny: máscaras de bits de NodeActions (§2.3); Allow ∩ Deny = ∅ y Allow ∪ Deny ≠ ∅

AdminAssignment(AdminUserId, TargetType{Space|User}, TargetId, AssignedAt, AssignedByUserId?,
                Origin{Manual|CreatedByAdmin})
     -- PK (AdminUserId, TargetType, TargetId); índice (TargetType, TargetId)
     -- AssignedByUserId null en las asignaciones automáticas (Origin = CreatedByAdmin)
```

Correspondencia con la [arquitectura §3](../research/03-arquitectura-propuesta.md#3-modelo-de-datos-núcleo):
- `Group(Id, Name)` se llama `UserGroup` en la tabla para no chocar con la palabra reservada `GROUP` de SQL; en el dominio y en la API es **grupo** **(decisión local)**.
- `Ace(NodeId, PrincipalType{User|Group|Device|Token}, …)`: por decisión del usuario y ADR-0007, el principal de una ACE solo puede ser **usuario o grupo**. Los Dispositivos y los Tokens no tienen ACEs propias: sus límites salen del `DeviceRoot`, de los Jobs y de los scopes. La arquitectura §3 se ha corregido en ese sentido ([Q51](../research/05-preguntas-resueltas.md#q51), resuelta).
- Se añaden `NodeAcl` (marca «sin herencia», versión para concurrencia optimista y `SpaceId` desnormalizado para limpiar al eliminar un Espacio), `AdminAssignment` y los campos de autoría **(decisión local)**. `SpaceId` es inmutable para un Nodo en E2 y E3. Mover entre Espacios se especifica en E5 ([Q38](../research/05-preguntas-resueltas.md#q38), resuelta), que tendrá que decidir cómo se actualiza `NodeAcl.SpaceId` del subárbol movido.

### 2.2 Reglas de dominio

| Regla | Dónde |
|---|---|
| Acciones: catálogo cerrado de ADR-0007 (`read`, `write`, `delete`, `restore`, `move`, `history`, `share`, `admin`, `backup.manage`, `token.issue`). Una acción desconocida es un error de programación en `AuthorizeAsync` y `400 invalid_action` en la API | `NodeActions` |
| **Permisos explícitos, sin implicaciones**: `write` no implica `read`, `admin` no implica `share`, etc. (decisión del usuario) | `NodeActions` |
| Una ACE tiene al menos una acción (`400 empty_ace`) y ninguna acción a la vez en `allow` y en `deny` (`400 conflicting_flags`) **(decisión local)**. Aun así, el evaluador aplica «`deny` gana» por defensa en profundidad | `Ace` |
| Como mucho una ACE por (Nodo, principal); como mucho `MaxAcesPerNode` ACEs por Nodo (`409 acl_too_large`) **(decisión local)** | `NodeAcl` |
| Principal de una ACE: usuario (existente y no `Deactivated`: `409 principal_not_active`) o grupo existente (`404 principal_not_found`) | `NodeAcl` + `IIdentityQueries` |
| La marca «sin herencia» solo en `Folder` o `DeviceRoot` (`400 not_a_folder`) y nunca en el Nodo raíz de un Espacio, que no tiene de quién heredar (`400 inheritance_not_applicable`) **(decisión local)** | `NodeAcl` |
| Un Nodo en la papelera no admite cambios de ACL (`409 node_in_trash`); un Espacio en `Deleting`, tampoco (`409 space_deleting`) **(decisión local)**. Su ACL se conserva y sigue aplicándose (p. ej. para restaurar) | Casos de uso |
| Grupos **planos**: un grupo no contiene grupos (decisión del usuario). Nombre: 1–64 caracteres tras NFC, sin caracteres de control, único sin distinguir mayúsculas (`400 invalid_group_name`, `409 group_name_taken`) **(longitud: decisión local)** | `UserGroup` |
| Un usuario puede pertenecer a varios grupos. Solo usuarios no `Deactivated` entran en un grupo (`409 user_not_active`) | `UserGroup` |
| `AdminAssignment`: el admin asignado tiene rol `admin` (`409 not_an_admin`); un usuario asignado tiene rol `user` (`409 target_not_assignable`); un Espacio asignado existe y no está en `Deleting`. Solo el `superadmin` crea o quita asignaciones manuales; un `admin` nunca se asigna nada a sí mismo ni crea otros admins (decisión del usuario) | `AdminAssignment` + casos de uso |
| Una asignación de un usuario que ya no tiene rol `admin`, o de un usuario objetivo que ya no tiene rol `user`, es **inerte**: el evaluador comprueba el rol en cada petición. El manejador de `UserRoleChanged` la borra (§7.9) | Evaluador + manejador |

### 2.3 Acciones, máscaras y plantillas

`NodeActions` es una enumeración `[Flags]` en `Authorization.Domain`. Los valores de bit son parte del esquema (no se reordenan) **(decisión local)**:

| Acción | Bit | Lector | Editor | Gestor |
|---|---|---|---|---|
| `read` | 1 | Sí | Sí | Sí |
| `write` | 2 | - | Sí | Sí |
| `delete` | 4 | - | Sí | Sí |
| `restore` | 8 | - | Sí | Sí |
| `move` | 16 | - | Sí | Sí |
| `history` | 32 | Sí | Sí | Sí |
| `share` | 64 | - | - | Sí |
| `admin` | 128 | - | - | Sí |
| `backup.manage` | 256 | - | - | Sí |
| `token.issue` | 512 | - | - | Sí |

Las plantillas (decisión del usuario: Lector, Editor, Gestor) son constantes de dominio que se sirven por `GET /api/acl/templates` para que la PWA (E5) y MCP (E8) usen los mismos conjuntos. Su contenido exacto es una **decisión local**. Al guardar, la ACE contiene las acciones explícitas, no el nombre de la plantilla.

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Authorization.Application`)

```csharp
public interface INodeAclRepository          // "IAclRepository" de la arquitectura §2
{
    Task<NodeAcl?> GetAsync(NodeId node, CancellationToken ct);
    // Lectura para el evaluador: marcas de corte y ACEs de los principales dados en los Nodos dados.
    Task<AclSlice> GetSliceAsync(IReadOnlyList<NodeId> path, UserId user, IReadOnlyCollection<GroupId> groups, CancellationToken ct);
    // Bloquea (FOR UPDATE) la fila NodeAcl; la crea vacía si no existe (INSERT … ON CONFLICT DO NOTHING).
    Task<NodeAcl> LockForUpdateAsync(NodeId node, SpaceId space, CancellationToken ct);
    Task SaveAsync(NodeAcl acl, CancellationToken ct);           // incrementa Version; borra la fila si queda vacía y sin marca
    Task<int> DeleteByNodesAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct);
    Task<int> DeleteBySpaceAsync(SpaceId space, CancellationToken ct);
    IAsyncEnumerable<NodeId> ListNodeIdsAsync(CancellationToken ct);
    // Reconciliación (§7.9), paginación por clave: hasta `take` NodeId (distintos, ordenados) mayores que `after` (0091).
    Task<IReadOnlyList<NodeId>> ListNodeIdsPageAsync(NodeId? after, int take, CancellationToken ct);
    Task<Page<SharedEntry>> ListSharedWithAsync(UserId user, IReadOnlyCollection<GroupId> groups, PageRequest page, CancellationToken ct);
}

public interface IGroupRepository
{
    Task<UserGroup?> GetAsync(GroupId id, CancellationToken ct);
    Task<bool> NameExistsAsync(NormalizedGroupName name, CancellationToken ct);
    Task<IReadOnlyList<GroupId>> ListGroupIdsOfUserAsync(UserId user, CancellationToken ct);
    Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct);       // todos o los de un admin
    Task<IReadOnlyList<UserId>> ListMembersAsync(GroupId id, CancellationToken ct);
    Task<UserGroup?> LockForUpdateAsync(GroupId id, CancellationToken ct);
    Task AddAsync(UserGroup group, CancellationToken ct);
    Task UpdateAsync(UserGroup group, CancellationToken ct);                          // concurrencia optimista por RowVersion
    Task<int> DeleteAsync(GroupId id, CancellationToken ct);                          // devuelve las ACEs borradas en cascada
    Task<bool> AddMemberAsync(GroupId id, UserId user, UserId by, DateTimeOffset at, CancellationToken ct);   // idempotente
    Task<bool> RemoveMemberAsync(GroupId id, UserId user, CancellationToken ct);      // idempotente
    Task<int> CountAcesAsync(GroupId id, CancellationToken ct);
}

public interface IAdminAssignmentRepository
{
    Task<bool> ExistsAsync(UserId admin, AssignmentTarget target, CancellationToken ct);
    Task<AdminScope> GetScopeAsync(UserId admin, CancellationToken ct);              // SpaceIds y UserIds
    Task<IReadOnlyList<UserId>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct);
    // Filas con origen y fecha (listados de §10.3). StoredAssignment(TargetType, TargetId, AssignedAt, Origin).
    Task<IReadOnlyList<StoredAssignment>> ListAsync(UserId admin, CancellationToken ct);
    // TargetAdminRow(AdminUserId, Origin).
    Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct);
    Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct);           // idempotente
    Task<bool> RemoveAsync(UserId admin, AssignmentTarget target, CancellationToken ct);
    Task<int> RemoveAllOfAdminAsync(UserId admin, CancellationToken ct);
    Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct);
    // Reconciliación (§7.9, 0091): página por posición, ordenada por (admin, tipo, objetivo). AssignmentRow(AdminUserId, TargetType, TargetId).
    Task<IReadOnlyList<AssignmentRow>> ListPageAsync(int skip, int take, CancellationToken ct);
}

public interface IAuthorizationUnitOfWork
{
    // Transacción SERIALIZABLE en el esquema authorization. Reintenta `work` entero ante 40001/40P01
    // (TransactionRetry, §9); agotados, AuthorizationBusyException (API: 503 authorization_busy con Retry-After).
    // `work` no tiene efectos fuera de la transacción y no llama a fachadas de otros módulos, salvo la doble lectura
    // de ancestros y propietario justo antes del commit en SetAce/RemoveAce/SetInheritance (§7.1, paso 4; §7.10).
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
    // Instantánea de solo lectura (REPEATABLE READ, READ ONLY) para el evaluador (§5.4).
    Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct);
}

public interface IAuthorizationRequestCache  // por ámbito de DI (petición); §5.5
{
    bool TryGet(DecisionKey key, out AuthorizationDecision decision);
    void Set(DecisionKey key, AuthorizationDecision decision);
    void Clear();
}

public interface IAuthorizationSettings { AuthorizationSettingsSnapshot Current { get; } }      // §9
// AuthorizationSettingsSnapshot (solo la sección `Authorization` de §9, que lee con IOptionsMonitor; no hay ajustes de negocio en Settings):
//   MaxAcesPerNode, MaxConcurrentAclMutations, AclMutationQueueTimeout, AncestorRecheckAttempts,
//   TransactionRetry (MaxAttempts, BaseDelay), SharedWithMePageMaxSize, Maintenance:ReconcileInterval.
// Los ajustes `Audit:*` (retención, ventanas de agregación, paginación) los lee el módulo Audit de su sección `Audit` de la configuración (0098), no este puerto.
public interface IAuthorizationEventPublisher { Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct); }
```

Además: `TimeProvider` y el `IAuditLog` de `Audit.Contracts`.

**Implementado (0076).** Los puertos de persistencia usan `Guid` en lugar de `NodeId`/`UserId`/`GroupId`/`SpaceId`: `Authorization.Domain` no puede referenciar los tipos de Storage ni de Identity. Los modelos que este apartado nombra (`AclSlice`, `GroupSummary`, `GroupQuery`, `SharedEntry`) viven en `Ports/Models.cs`. Las agregaciones guardan además `UpdatedAt`/`UpdatedByUserId` (ACL), `CreatedAt`/`CreatedByUserId` y un token optimista `xmin` (grupo, `AuthorizationConcurrencyException`) y `AssignedAt`/`AssignedByUserId` (asignación). `SaveAsync` persiste `max(Version, almacenada + 1)`. Un nombre de grupo repetido en `Add`/`Update` lanza `group_name_taken` (índice único sobre el nombre normalizado). El esquema `authorization` es palabra reservada de PostgreSQL: el SQL manual lo entrecomilla. Las migraciones se aplican al arrancar salvo `Authorization:ApplyMigrationsOnStartup=false` (mismo criterio que Storage).

### 3.2 `IAuthorizationService` (puerto definitivo, `DeviceCloud.Authorization.Contracts`)

El contrato nace en E2 (issue 0049, [storage.md §3.4](storage.md#34-puertos-y-fachadas-de-otros-módulos-que-usa-storage)). E3 **no cambia** la interfaz `IAuthorizationService` (mismo método, misma firma) ni el significado de `Allowed(bool AuditAsSuperadmin) | Denied(reason)`. Solo añade, de forma compatible:

```csharp
public interface IAuthorizationService
{
    // E2 (0049), sin cambios.
    Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct);
}

// E3: interfaz NUEVA y separada (0086, 0094), para no tocar IAuthorizationService ni sus fakes.
// La implementa el mismo servicio de Authorization.Application; la inyecta solo quien la necesita (E5, E8).
public interface IAuthorizationQueries
{
    // 0094: lote de decisiones; cada una coincide con AuthorizeAsync (misma evaluación, un solo recorrido de lecturas: ancestros en lote, un solo snapshot sobre la unión de caminos, ancestros en lote otra vez).
    Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);
    Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct);
}

public abstract record AuthorizationDecision
{
    // AuditAsSuperadmin: true solo con Basis = Superadmin (Sesión Pwa, ADR-0025), es decir, superadmin en un Espacio
    // que no es suyo: el llamante audita storage.superadmin.access. E3 añade Basis (propiedad init, valor por defecto Acl).
    public sealed record Allowed(bool AuditAsSuperadmin) : AuthorizationDecision { public DecisionBasis Basis { get; init; } = DecisionBasis.Acl; }
    public sealed record Denied(DenialReason Reason) : AuthorizationDecision;
}

public enum DecisionBasis { Owner, Superadmin, AdminAssignment, Acl }
public enum DenialReason
{
    NodeNotFound, SensitiveActionNotAllowed, OutOfTokenScope, OutOfDeviceReach,
    NotPermitted,   // política provisional de E2; el servicio real ya no la devuelve (se conserva para que compile E2)
    NoAce, DeniedByAce, NotGrantedByAce
}

// E3: excepción nueva y reintentable (§5.4, §3.1). No es una denegación.
// Vive en Authorization.Contracts. Code = "authorization_busy"; RetryAfter vale 1 s por defecto.
public sealed class AuthorizationBusyException(string message, Exception? inner = null, TimeSpan? retryAfter = null) : Exception(message, inner)
{ public const string Code = "authorization_busy"; public TimeSpan RetryAfter { get; } }

// Contracts también publica las acciones de auditoría que emite el servicio (no se duplica storage.access.denied):
public static class AuthorizationAuditActions { public const string AdminAccess = "authorization.admin.access"; }
// Se emite con DecisionBasis.AdminAssignment: SpaceId, acción, Nodo y Details.via = "space" | "owner" (con viaUserId si es "owner").
```

Si la implementación de 0049 ya usaba otro tipo para `reason`, E3 conserva ese tipo y le añade estos valores **(decisión local)**. Los llamantes de E2 traducen cualquier `Denied` a `403 node_action_denied`, como hasta ahora.

**Qué toca E3 fuera de Authorization, con exactitud** (§12): ninguna llamada a `AuthorizeAsync` cambia. Sí se añade la **traducción de `AuthorizationBusyException`** en dos sitios compartidos, no en cada llamante: el manejador de errores de `DeviceCloud.Api` (→ `503 authorization_busy` con `Retry-After`) y el envoltorio común de las fachadas de `IStorageIngestion` (→ resultado `Busy`, que E2 ya promete para los reintentos agotados) (issue 0077).

**Por qué una interfaz aparte y no métodos con implementación por defecto** **(decisión local)**: los métodos por defecto de interfaz meterían lógica en `Contracts` (contra [Q8](../research/05-preguntas-resueltas.md#q8)) y los dobles de NSubstitute/Moq devuelven un `Task` nulo si no se configuran. Con `IAuthorizationQueries` aparte, los fakes de `IAuthorizationService` de E1 y E2 no cambian y la lógica vive en `Authorization.Application`.

### 3.3 Fachadas públicas (`DeviceCloud.Authorization.Contracts`)

Decisión del usuario en [Q8](../research/05-preguntas-resueltas.md#q8) (resuelta): DTOs, fachadas que otros módulos pueden inyectar y eventos. Sin entidades ni puertos de salida.

```csharp
// Alcance del admin para Identity (gestión de usuarios) y Storage (operaciones globales sobre Espacios). §12.
public interface IAdministrationScope
{
    // Sesión interactiva y (superadmin, o admin con ese Espacio entre sus Espacios asignados: asignación
    // (admin, Espacio) o, de forma dinámica, propietario actual del Espacio asignado con (admin, usuario); Q53).
    Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct);
    // Sesión interactiva y (superadmin, o admin con una asignación (admin, usuario) a un usuario con rol user).
    // Las reglas de rol de Identity (un admin no gestiona admins, último superadmin…) se siguen aplicando en Identity.
    Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct);
    // Alcance de un admin para filtrar listados. Vacío si no es admin. SpaceIds = asignados explícitamente
    // ∪ Espacios cuyo propietario actual es un usuario asignado (calculado en la llamada; Q53). UserIds = asignados.
    Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct);
}

// Validación de scopes de un Token en su emisión (Q24). La llama IssueToken de Identity (0088).
public interface ITokenScopeValidator
{
    // Para cada scopeNodeId: el Nodo existe y está activo (si no, InvalidScope) y el principal tiene token.issue
    // sobre él (si no, Denied con el NodeId). Las acciones del Token no se comparan con las del usuario: la
    // intersección se aplica en cada uso (§5.1) (decisión local).
    Task<TokenScopeValidation> ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, CancellationToken ct);
}

// Punto de extensión para E4: raíces de subárbol adicionales que alcanza un Dispositivo (destinos de sus Jobs).
// Sin implementaciones en E3; el evaluador une sus resultados con los DeviceRoot del Dispositivo.
// E4 tampoco lo implementa: los destinos de los Jobs son DeviceRoot del propio Dispositivo, que ya devuelve
// ListDeviceRootIdsAsync (backup.md §2.2). Se conserva sin implementaciones.
public interface IDeviceReachContributor
{
    Task<IReadOnlyCollection<Guid>> GetReachRootsAsync(Guid deviceId, CancellationToken ct);
}

// Manejadores de eventos de Authorization (mecanismo de Q36).
public interface IAuthorizationEventHandler<in TEvent> where TEvent : IAuthorizationEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
```

Más las constantes `AuthorizationAuditActions` (§8.2) y los eventos de §8.1.

### 3.4 Fachadas de otros módulos que usa Authorization

| Fachada | Módulo (`Contracts`) | Uso | Quién la crea |
|---|---|---|---|
| `CurrentPrincipal` | Identity | Tipo, usuario, rol actual, scope del Token y `SessionKind` | E1 (0022) |
| `IIdentityQueries` | Identity | Existencia, rol y estado de usuarios (principales de ACE, miembros de grupo, asignaciones, explicar) | E2 (0048) |
| `IIdentityEventHandler<T>` + `UserCreated`, `UserRoleChanged` | Identity | Asignación automática y limpieza de asignaciones | E2 (0048) y E1 (0026) |
| `IStorageQueries` | Storage | Ubicación del Nodo (Espacio, propietario, tipo, estado), ancestros, subárbol, `DeviceRoot` de un Dispositivo, Espacios de unos propietarios | E2 (0049). E3 añade `GetAncestorIdsManyAsync` (0094) y `ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds)` para el alcance dinámico del admin (0079, Q53) **(decisión local)**. E3 añade `GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds)` (0084), nombres de los Nodos que existen, para la lista `inherited` de la ACL **(decisión local)** |
| `IStorageEventHandler<T>` + `SpaceCreated`, `SpaceDeleted`, `NodePurged` | Storage | Asignación automática y limpieza de ACL | E2 (0048, 0050, 0062, 0068). E3 añade `CreatedByUserId` a `SpaceCreated` (0081) |
| `IAuditLog` | Audit | Auditoría | E1 (0020); E3 lo amplía (0089, 0090, 0098) |

`Authorization.Application` referencia solo `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`. `Identity.Application` y `Storage.Application` referencian `Authorization.Contracts`. No hay ciclos de proyectos: los `Contracts` solo referencian otros `Contracts` (`Authorization.Contracts` y `Storage.Contracts` usan `CurrentPrincipal` de `Identity.Contracts`) y `Identity.Contracts` no referencia `Authorization.Contracts` ni `Storage.Contracts`. En tiempo de ejecución, la implementación de `IIdentityQueries` y la de `IStorageQueries` **no** pueden depender de fachadas de Authorization, para que no haya ciclos de constructores en DI (test de arquitectura en 0092).

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Authorization.Infrastructure` | `INodeAclRepository`, `IGroupRepository`, `IAdminAssignmentRepository`, `IAuthorizationUnitOfWork` | `AuthorizationDbContext`, esquema `authorization`. `GetSliceAsync` es una sola consulta SQL con `= ANY(@path)` |
| Servicio de autorización | `DeviceCloud.Authorization.Application` | `IAuthorizationService`, `IAuthorizationQueries` | Una sola clase implementa ambas interfaces; registro en DI de las dos |
| Caché por petición | `DeviceCloud.Authorization.Infrastructure` | `IAuthorizationRequestCache` | Diccionario registrado como *scoped*. Sin caché global ([Q56](../research/05-preguntas-resueltas.md#q56)) |
| Ajustes desde configuración | `DeviceCloud.Authorization.Infrastructure` | `IAuthorizationSettings` | `IOptionsMonitor` validado al arrancar (sección `Authorization`) |
| Publicador de eventos en proceso | `DeviceCloud.Authorization.Infrastructure` | `IAuthorizationEventPublisher` | Tras el commit, sin outbox ([Q36](../research/05-preguntas-resueltas.md#q36)) |
| Auditoría ampliada | `DeviceCloud.Audit.Infrastructure` | `IAuditLog`, `IAuditQueries`, `IAuditMaintenance` | §8.3–§8.5 |
| API REST | `DeviceCloud.Api` | casos de uso | Minimal APIs bajo `/api` (§10) |
| Trabajos | `DeviceCloud.Jobs` | casos de uso | Retención de auditoría y reconciliación de la ACL (`BackgroundService` + `PeriodicTimer`, como en E2) |

## 5. Algoritmo de resolución

### 5.1 Pasos

Entrada: `CurrentPrincipal p`, acción `a`, Nodo `n`. `U` = `p.UserId`, `R` = `p.Role` (rol **actual**, leído por Identity en cada petición). Los pasos se aplican en orden; el primero que decide termina:

1. **Caché por petición** (§5.5): si ya se decidió `(p, a, n)` en esta petición, se devuelve.
2. **Ubicación**: `IStorageQueries.GetNodeLocationAsync(n)`. Si no existe → `Denied(NodeNotFound)`.
3. **Filtros por tipo de principal** (se aplican **antes** que el rol, igual que en E2; corrigen la literalidad de la [arquitectura §4](../research/03-arquitectura-propuesta.md#4-autorización), que pone al superadmin primero):
   1. **Acciones sensibles**: si `a ∈ {share, admin, token.issue}` y el principal es un Token, una Sesión `OAuthClient` o una Sesión `Device` → `Denied(SensitiveActionNotAllowed)`. Tokens y `OAuthClient`: [Q26](../research/05-preguntas-resueltas.md#q26) (resuelta). `Device`, también en su `DeviceRoot`: [Q49](../research/05-preguntas-resueltas.md#q49) (resuelta, decisión del usuario).
   2. **Token**: `a ∈ ScopeActions` y `n` en el subárbol de algún `ScopeNodeIds` (`IStorageQueries.IsInSubtreeAsync`); si no → `Denied(OutOfTokenScope)`. Un `scopeNodeId` que ya no existe no concede nada.
   3. **Dispositivo**: `n` en el subárbol de alguno de sus `DeviceRoot` (`ListDeviceRootIdsAsync`) o de las raíces que aporten los `IDeviceReachContributor` (E4: destinos de sus Jobs); si no → `Denied(OutOfDeviceReach)`.
   4. Superados los filtros, el principal se evalúa **como su usuario** `U` (intersección, ADR-0007).
4. **Superadmin**: el principal es el **usuario en una Sesión `Pwa`** y `R = superadmin` → `Allowed(Basis = Superadmin)`, con `AuditAsSuperadmin = (U ≠ propietario del Espacio)`. Si es el propietario, `Basis = Owner`. Un Token, una Sesión `OAuthClient` o un Dispositivo del superadmin **no** usan esta base y se evalúan con la propiedad, la ACL y sus scopes, como los de cualquier usuario (decisión del usuario en [Q70](../research/05-preguntas-resueltas.md#q70), resuelta; [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)).
5. **Propietario del Espacio**: `U = OwnerUserId` → `Allowed(Owner)`. El propietario es **inmune a `deny`** en su Espacio (decisión del usuario en [Q50](../research/05-preguntas-resueltas.md#q50), resuelta; [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)).
6. **Admin asignado**: el principal es el **usuario en una Sesión `Pwa`** (no un Token, una Sesión `OAuthClient` ni un Dispositivo del admin, que se evalúan solo con sus ACEs, la propiedad y sus scopes: decisión del usuario en la revisión del PR #8, ADR-0023), `R = admin` y el Espacio está entre sus **Espacios asignados**: existe `AdminAssignment(U, Space, SpaceId)` **o**, de forma dinámica, existe `AdminAssignment(U, User, OwnerUserId)` y el propietario actual del Espacio tiene rol `user` ([Q53](../research/05-preguntas-resueltas.md#q53), resuelta; incluye el Espacio personal y sus `DeviceRoot`) → `Allowed(AdminAssignment)`. Se audita `authorization.admin.access` (agregado, §8.3) con `Details.via` = `space` o `owner` y, si es `owner`, `Details.viaUserId` **(decisión local)**; `via` forma parte de la clave de agregación (§8.3). Un admin asignado tampoco se ve afectado por `deny` (ADR-0007: «todo sobre sus espacios asignados»; ADR-0023).
7. **ACL** (ADR-0007), con `path` = ancestros de `n` desde el propio Nodo (profundidad 0) hasta la raíz:
   1. Se recorta `path` en el primer Nodo con la marca «sin herencia», **incluido**.
   2. `G` = grupos de `U`. El **Nodo decisor** es el primero de `path` con alguna ACE de `U` o de algún grupo de `G`. Si no hay → `Denied(NoAce)`.
   3. Si en el Nodo decisor hay ACE **del propio usuario**, decide ella sola (lo individual sobrescribe a lo de grupo): `a ∈ Deny` → `Denied(DeniedByAce)`; `a ∈ Allow` → `Allowed(Acl)`; si no la menciona → `Denied(NotGrantedByAce)`.
   4. Si solo hay ACEs de grupos, se unen sus `Allow` y sus `Deny`: `a ∈ ⋃Deny` → `Denied(DeniedByAce)`; `a ∈ ⋃Allow` → `Allowed(Acl)`; si no → `Denied(NotGrantedByAce)`.
8. En cualquier otro caso, denegado (paso 7.2). Un Espacio nace **sin ACEs**: solo el propietario, el superadmin y el admin asignado tienen acceso (privado por defecto, decisión del usuario).

`Denied` nunca se convierte en excepción: el llamante responde `403 node_action_denied` y audita la denegación (§8.3).

### 5.2 Tablas de verdad

**A. Filtros por tipo de principal** (paso 3). «Evaluar» = continuar con el paso 4 como el usuario propietario.

| Principal | `SessionKind` | `a` sensible | Alcance | Resultado |
|---|---|---|---|---|
| Usuario | `Pwa` | cualquiera | - | Evaluar |
| Usuario | `OAuthClient` | sí | - | `Denied(SensitiveActionNotAllowed)` |
| Usuario | `OAuthClient` | no | - | Evaluar |
| Dispositivo | `Device` | sí | - | `Denied(SensitiveActionNotAllowed)` (Q49, resuelta) |
| Dispositivo | `Device` | no | `n` fuera de `DeviceRoot` y destinos | `Denied(OutOfDeviceReach)` |
| Dispositivo | `Device` | no | `n` dentro | Evaluar |
| Token | - | sí | - | `Denied(SensitiveActionNotAllowed)` |
| Token | - | no, `a ∉ ScopeActions` | - | `Denied(OutOfTokenScope)` |
| Token | - | no, `a ∈ ScopeActions` | `n` fuera de `ScopeNodeIds` | `Denied(OutOfTokenScope)` |
| Token | - | no, `a ∈ ScopeActions` | `n` dentro | Evaluar |

Regla del dominio para todas las filas «Evaluar» (revisión del PR #8, ADR-0023; ampliada por [Q70](../research/05-preguntas-resueltas.md#q70), resuelta, y [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)): si el principal **no** es un usuario en Sesión `Pwa` (Token, Sesión `OAuthClient` o Dispositivo), los pasos 4 (superadmin) y 6 (admin asignado) se saltan aunque su usuario sea superadmin o un admin asignado; deciden la propiedad y la ACL. `AccessEvaluator` lo aplica con `SessionKind`, que ya recibe. El superadmin tiene la misma limitación que el admin: su control total solo vale en Sesiones `Pwa`.

**B. Usuario** (pasos 4 a 7). «ACL» = resultado de la tabla C. «Asignado al Espacio» = asignación `(admin, Espacio)` o propietario actual del Espacio asignado al admin con `(admin, usuario)` y con rol `user` (Q53). Las bases `Superadmin` y `AdminAssignment` solo se aplican a una Sesión `Pwa`; para un Token, una Sesión `OAuthClient` o un Dispositivo de un admin, la fila «asignado» se evalúa como «no asignado» (ACL), y para los de un superadmin que no es propietario, la fila es la de `superadmin` sin Sesión `Pwa` (Q70, ADR-0025).

| Rol de `U` | ¿Propietario del Espacio? | ¿Asignado al Espacio? | ACEs | Resultado | Base | Auditoría de acceso |
|---|---|---|---|---|---|---|
| `superadmin` (Sesión `Pwa`) | no | - | cualquiera (incluso `deny`) | `Allowed` | `Superadmin` | `storage.superadmin.access` (llamante, `AuditAsSuperadmin`) |
| `superadmin` (Token, `OAuthClient` o Dispositivo) | no | - | según ACL | ACL | `Acl` | - |
| `superadmin` | sí | - | cualquiera | `Allowed` | `Owner` | - |
| `admin` o `user` | sí | - | cualquiera (incluso `deny`) | `Allowed` | `Owner` | - |
| `admin` | no | sí | cualquiera (incluso `deny`) | `Allowed` | `AdminAssignment` | `authorization.admin.access` |
| `admin` | no | no | según ACL | ACL | `Acl` | - |
| `user` | no | (no aplica) | según ACL | ACL | `Acl` | - |

**C. ACL en el Nodo decisor** para la acción `a`.

| ACE individual de `U` | ACEs de sus grupos | Resultado |
|---|---|---|
| ningún Nodo de `path` tiene ACE de `U` ni de `G` | - | `Denied(NoAce)` |
| `a ∈ Deny` | cualquiera | `Denied(DeniedByAce)` |
| `a ∈ Allow` | cualquiera, incluso un grupo con `a ∈ Deny` | `Allowed` (lo individual sobrescribe) |
| existe pero no menciona `a` | un grupo con `a ∈ Allow` | `Denied(NotGrantedByAce)` (decide la individual) |
| no existe | algún grupo con `a ∈ Deny` | `Denied(DeniedByAce)` (`deny` gana entre grupos) |
| no existe | algún grupo con `a ∈ Allow` y ninguno con `a ∈ Deny` | `Allowed` |
| no existe | hay ACEs de grupo, ninguna menciona `a` | `Denied(NotGrantedByAce)` |

**D. Herencia** (con `F` ancestro de `n`).

| Situación | Resultado |
|---|---|
| ACE de `U` en `F`; ningún Nodo entre `n` y `F` tiene ACE de `U` ni de `G` | Decide la ACE de `F` (herencia) |
| ACE de `U` en `F` y ACE de un grupo de `U` en un Nodo más cercano a `n` | Decide la de grupo (el Nodo más cercano gana, aunque la de `F` sea individual) |
| ACE de `U` en `n` que no menciona `a`, y ACE de `U` en `F` con `a ∈ Allow` | `Denied(NotGrantedByAce)` (override total: el hijo decide) |
| Marca «sin herencia» en `M` (entre `n` y `F`), ACE solo en `F` | `Denied(NoAce)` |
| Marca «sin herencia» en `M` con ACE propia de `U` | Decide la ACE de `M` |
| Marca «sin herencia» en `M`; `U` es el propietario, superadmin o admin asignado | `Allowed` (la marca solo afecta a la ACL) |

### 5.3 Consecuencias del modelo (documentadas, no son errores)

- **Override total por Nodo**: la ACE más cercana decide todas las acciones, también las que no menciona. Para «añadir» una acción en una subcarpeta hay que repetir las heredadas. La PWA lo resuelve con las plantillas y con la explicación de permisos (§7.7).
- **Quitar a un usuario de un grupo puede darle acceso**: si una ACE de grupo con `deny` en un Nodo cercano era la decisora, al salir del grupo decide una ACE más lejana. Igual al borrar una ACE de grupo. Por eso las propiedades de §11 no incluyen «quitar de un grupo nunca concede».
- **Añadir flags `deny` a una ACE existente, o añadir una ACE sin `allow`, nunca concede**. **Cortar la herencia nunca concede** acceso por ACL (solo quita ACEs de ancestros) y nunca afecta al propietario, al superadmin ni al admin asignado.
- **Mover un Nodo cambia su herencia**: la marca «sin herencia» y las ACEs del propio Nodo y de su subárbol viajan con él (están ligadas al `NodeId`); lo heredado pasa a ser lo del nuevo destino. Quien tenga `move` sobre un Nodo y `write` en un destino donde tiene más permisos los obtiene sobre el Nodo movido. Riesgo aceptado y documentado (decisión del usuario en [Q54](../research/05-preguntas-resueltas.md#q54), resuelta): E3 mantiene la regla de E2 (`move` sobre el Nodo y `write` sobre el destino) y `move` se concede con cuidado; de las plantillas, solo Editor y Gestor lo incluyen (§2.3).
- **Enumeración**: E3 no cambia los listados de Storage. `ListChildren` exige `read` sobre la carpeta y muestra todos sus hijos, aunque alguno deniegue `read` o tenga la marca «sin herencia»; las migas de `GetNode` muestran los nombres de los ancestros aunque no se puedan leer. Si se filtran (con `IAuthorizationQueries.AuthorizeManyAsync`) y se recortan las migas lo decide E5 ([Q55](../research/05-preguntas-resueltas.md#q55), resuelta). Para llegar a lo compartido en Espacios ajenos sin `read` en su raíz, E3 ofrece `GET /api/me/shared` (§10.1). **Decidido en E5**: se filtran y se recortan ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)).

### 5.4 Consistencia de la lectura

Authorization no lee las tablas de Storage: los ancestros llegan por `IStorageQueries` en otra transacción. Para que la decisión corresponda a un estado que existió de verdad **(decisión local)**:
1. `path₁ = GetAncestorIdsAsync(n)`.
2. En **una** instantánea de solo lectura (`ReadSnapshotAsync`) del esquema `authorization`: grupos de `U`, asignaciones del admin (al Espacio y al propietario del Espacio) y `GetSliceAsync(path₁, U, G)` (marcas y ACEs).
3. `path₂ = GetAncestorIdsAsync(n)`. Si `path₂ ≠ path₁` (el Nodo se movió entre medias), se repite desde 1, como mucho `AncestorRecheckAttempts` veces; agotadas → `AuthorizationBusyException` (`503 authorization_busy`).

Si `path` no cambió entre 1 y 3, la ACL leída en 2 se aplicó sobre un camino que existía en ese instante. Riesgo residual aceptado: un Nodo que se mueve y vuelve a su sitio exactamente durante la evaluación (ABA, milisegundos y dos movimientos).

**Desde E5** un Nodo puede cambiar de Espacio ([storage.md §12.1](storage.md#121-mover-nodos-entre-espacios-q38)); como `path` incluye el Nodo raíz, un movimiento entre Espacios entre los pasos 1 y 3 cambia `path₂` y fuerza la repetición, y la ubicación (Espacio y propietario) se lee después de `path₁` (§14.2).

El propietario (paso 5) sale de la lectura del paso 2 de §5.1 y decide solo; la asignación (paso 6) no depende del camino, porque un Nodo no cambia de Espacio en E2 y E3: depende del Espacio y de su propietario, leídos en ese mismo paso, y del rol actual del propietario (`IIdentityQueries`) cuando la asignación es por usuario (Q53). Si el propietario cambia durante la evaluación, la decisión corresponde al propietario leído, como en §7.10.

### 5.5 Caché por petición

Decisión del usuario: **solo por petición**, sin caché global; una caché global solo si la medición de 0094 no cumple los objetivos ([Q56](../research/05-preguntas-resueltas.md#q56), resuelta con esa condición).
- `IAuthorizationRequestCache` es *scoped*: vive lo que la petición HTTP (o lo que una operación de un trabajo en segundo plano o una llamada MCP, que crean su propio ámbito). Guarda decisiones por `(PrincipalType, PrincipalId, SessionId, acción, NodeId)` y, como memoria auxiliar, los grupos de `U`, las asignaciones del admin (Espacios y usuarios, Q53) y los ancestros de cada Nodo **(decisión local)**.
- **Invalidación**: los casos de uso mutadores de Authorization (ACE, marca, grupos, asignaciones) llaman a `Clear()` tras el commit. Los cambios en otros módulos (mover, cambiar el propietario) no reutilizan decisiones dentro de la misma petición: cada caso de uso autoriza una vez, antes de mutar.
- **Ventana entre la decisión y la operación** (riesgo aceptado, **decisión local**): los llamantes autorizan **antes** de su transacción (p. ej. `MoveNode` autoriza `move` y `write` antes de `LockTreeAsync`). Si entre medias se revoca una ACE, o se mueve el Nodo o el destino a un sitio con otra ACL, la operación se aplica con la decisión del estado anterior: equivale a haberla ordenado justo antes del cambio. La ventana dura lo que tarde la petición en tomar sus bloqueos (milisegundos), solo la aprovecha quien controla a la vez las dos operaciones, y el resultado siempre corresponde a un estado que existió. Si E4/E5 necesitan cerrarla en una operación concreta, la opción es volver a autorizar tras tomar los bloqueos (sin cambiar el contrato).
- **Efecto de una revocación**: inmediato para toda evaluación que empiece después del commit de la revocación. Una operación ya autorizada y en curso (una descarga larga, una subida tus) no se interrumpe; E4 vuelve a autorizar `write` al confirmar la Versión (`CommitVersionAsync` ya autoriza).

## 6. Casos de uso

«Sesión interactiva» = principal `User` con `SessionKind = Pwa` (política `InteractiveSession` de E1). Los demás principales reciben `403 interactive_session_required` en todos los casos de uso de esta tabla salvo `Authorize`, `GetMyPermissions`, `ValidateTokenScopes` y los de sistema (manejadores y trabajos). Todos auditan lo indicado en §8.2. Los casos de uso comprueban los permisos aunque el endpoint ya tenga política (defensa en profundidad).

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `Authorize` (`IAuthorizationService`) | principal, acción, Nodo | `Allowed`/`Denied` | `authorization_busy` (503) | - (lo llaman los demás módulos) |
| `GetNodeAcl` | `nodeId` | ACEs propias, marca, `version` y ACEs heredadas hasta el corte | `node_not_found` | `share` o `admin` sobre el Nodo |
| `SetAce` | `nodeId`, principal (`user`/`group` + id), `allow[]`, `deny[]`, `ifMatch?` | `version`; creada o actualizada | `invalid_action`, `invalid_principal_type`, `empty_ace`, `conflicting_flags`, `node_not_found`, `principal_not_found`, `principal_not_active`, `node_in_trash`, `space_deleting`, `acl_too_large`, `acl_version_mismatch` (412), `share_exceeds_own_permissions`, `ace_affects_self`, `node_action_denied` | `share` sobre el Nodo + reglas de §7.1 |
| `RemoveAce` | `nodeId`, principal, `ifMatch?` | `version` | `ace_not_found`, `node_in_trash`, `space_deleting`, `acl_version_mismatch`, `share_exceeds_own_permissions`, `ace_affects_self`, `node_action_denied` | Igual que `SetAce` |
| `SetInheritance` | `nodeId`, `inherit` | - | `node_not_found`, `not_a_folder`, `inheritance_not_applicable`, `node_in_trash`, `space_deleting`, `node_action_denied` | `share` sobre el Nodo (comprobado antes de los `409`) |
| `ExplainPermissions` | `nodeId`, principal (`user`/`group` + id; por defecto el propio) | acciones efectivas con su base, Nodo decisor, ACEs que deciden y corte | `node_not_found`, `principal_not_found`, `invalid_principal_type`, `node_action_denied` | `share` o `admin` sobre el Nodo |
| `GetMyPermissions` | `nodeId` | acciones efectivas del principal actual | `node_not_found` | Cualquier principal (también Token y Dispositivo) |
| `ListAclTemplates` | - | plantillas | - | Sesión interactiva |
| `ListSharedWithMe` | `cursor?`, `limit?` | Nodos con ACE del usuario o de sus grupos que concede `read` | - | Sesión interactiva |
| `SearchPrincipals` | `q`, `type?` | usuarios no desactivados (id, `userName`, `displayName`) y grupos (id, nombre) | - | Sesión interactiva ([Q59](../research/05-preguntas-resueltas.md#q59), resuelta) |
| `CreateGroup` | `name`, `managedByAdminUserId?` | grupo | `invalid_group_name`, `group_name_taken`, `not_an_admin` | `superadmin`; `admin` (el grupo queda gestionado por él; no puede indicar otro) |
| `RenameGroup` / `DeleteGroup` | `groupId`, `name` / `confirm?` | - | `group_not_found`, `group_not_manageable`, `invalid_group_name`, `group_name_taken`, `confirmation_required` (borrar con ACEs, con `aceCount`) | `superadmin`; `admin` que lo gestiona |
| `ListGroups` / `GetGroup` | filtros / `groupId` | grupos / grupo con miembros | `group_not_found`, `group_not_manageable` | `superadmin` (todos); `admin` (los que gestiona) |
| `AddGroupMember` | `groupId`, `userId` | - (idempotente) | `group_not_found`, `group_not_manageable`, `user_not_found`, `user_not_active`, `user_not_manageable`, `cannot_add_self` | `superadmin`; `admin` que gestiona el grupo y tiene asignado al usuario. Nadie se añade a sí mismo, tampoco el superadmin ([Q61](../research/05-preguntas-resueltas.md#q61), resuelta) |
| `RemoveGroupMember` | `groupId`, `userId` | - (idempotente) | `group_not_found`, `group_not_manageable`, `cannot_remove_self` | `superadmin`; `admin` que gestiona el grupo. Nadie se quita a sí mismo, tampoco el superadmin ([Q68](../research/05-preguntas-resueltas.md#q68), resuelta) |
| `AssignToAdmin` / `UnassignFromAdmin` | `adminUserId`, Espacio o usuario | - (idempotentes) | `user_not_found`, `space_not_found`, `not_an_admin`, `target_not_assignable`, `space_deleting`, `assignment_not_found` (solo al quitar), `space_reachable_via_user` (409, al quitar un Espacio que el admin sigue alcanzando por su propietario, con `viaUserId`) | `superadmin` |
| `ListAdminAssignments` | `adminUserId` | Espacios y usuarios asignados | `user_not_found`, `not_an_admin` | `superadmin`; el propio admin (`GET /api/me/assignments`) |
| `ListAdminsOf` | Espacio o usuario | admins asignados | `space_not_found`, `user_not_found` | `superadmin` |
| `ValidateTokenScopes` (`ITokenScopeValidator`) | emisor, `scopeNodeIds` | `Valid` / `InvalidScope(nodeId)` / `Denied(nodeId)` | - | Lo llama `IssueToken` (Identity) |
| `HandleSpaceCreated` / `HandleUserCreated` | evento | asignación automática (§7.5) | - | Sistema |
| `HandleUserRoleChanged` / `HandleSpaceDeleted` / `HandleNodePurged` | evento | limpieza (§7.9) | - | Sistema |
| `ReconcileAcl` | - | ACEs y marcas de Nodos inexistentes y asignaciones inertes borradas | - | Sistema (trabajo programado) |
| `QueryAudit` (Audit) | filtros, `cursor?`, `limit?` | entradas | `invalid_audit_query` | Sesión interactiva: `superadmin` (todo); `admin` (su alcance, §8.4) |
| `PurgeExpiredAudit` (Audit) | - | nº de entradas borradas | - | Sistema (trabajo programado) |

## 7. Flujos

### 7.1 Conceder o modificar una ACE (`SetAce`)

1. `PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}` con `{allow, deny}` y, opcionalmente, `If-Match: "<version>"`.
2. **Fuera de transacción**: (a) ubicación del Nodo (`404 node_not_found`) y `path₁` de ancestros; (b) estado del Nodo y del Espacio (`409 node_in_trash`, `409 space_deleting`), que solo se informa tras pasar la comprobación de `share` del paso 3; (c) validación de la ACE (§2.2) y del principal con `IIdentityQueries` (usuario) o con el repositorio (grupo), y ancestros del Nodo.
3. **Permisos efectivos del actor** `E` sobre el Nodo (mismo evaluador, como usuario de una Sesión `Pwa`):
   - `share ∉ E` → `403 node_action_denied` (se comprueba **antes** de los estados del paso 2b, para no revelar a quien no tiene permiso si el Nodo está en la papelera).
   - **`share` limitado** (decisión del usuario, **sin excepciones**): nadie concede más de lo que tiene. `Allow ∪ Deny` de la ACE nueva **y** de la que sustituye deben estar en `E`; si no → `403 share_exceeds_own_permissions` con las acciones que sobran. Exigirlo también a `Deny` y a la ACE anterior impide gestionar permisos que el actor no tiene **(decisión local)**. Para el propietario, el superadmin y el admin asignado `E` contiene todas las acciones, así que la regla se cumple siempre; no hay exención.
   - **No modificar ACEs que le afecten** (decisión del usuario, **se aplica a todos**, también al superadmin, al admin asignado y al propietario): una ACE **afecta** al actor si su principal es el propio actor o un grupo del que es miembro → `403 ace_affects_self`. Así nadie se pone **a sí mismo** una ACE que sobreviva a perder la asignación, el rol o la propiedad. **Límite**: no cierra la vía del «usuario títere» (un admin da ACEs a un usuario que él controla y entra como él), riesgo aceptado en [Q62](../research/05-preguntas-resueltas.md#q62) (resuelta).
   - **Única excepción** (decisión del usuario en [Q60](../research/05-preguntas-resueltas.md#q60), resuelta; ADR-0023): el **propietario del Espacio** sí puede poner o quitar ACEs de **grupos** de los que es miembro en su propio Espacio (p. ej. compartir con «Familia» estando en «Familia»). Mientras sea propietario la ACE no cambia su acceso (es inmune) y su efecto es el que buscaba: dar acceso al resto del grupo. Las ACEs **individuales** del propio actor están prohibidas a todos sin excepción.
   - Consecuencia: una ACE **cuyo principal es el admin** solo puede haberla creado otro actor con `share` (propietario, superadmin u otro usuario dentro de sus límites), así que `UnassignFromAdmin` y `UserRoleChanged` no tienen ACEs propias del admin que borrar **(decisión local)**. Las ACEs que el admin haya dado a **otros** usuarios (incluido uno que controle) se conservan; riesgo aceptado en [Q62](../research/05-preguntas-resueltas.md#q62) (resuelta), mitigado con la auditoría (0090).
4. **Transacción** (`IAuthorizationUnitOfWork`, SERIALIZABLE), con el orden de bloqueo de §7.10: si el principal es un grupo, `FOR KEY SHARE` explícito sobre su fila `UserGroup` (así el bloqueo que tomaría la FK no llega tarde, después de `NodeAcl`); después bloquea la fila `NodeAcl` (la crea si no existe); si `If-Match` no coincide con `Version` → `412 acl_version_mismatch`; vuelve a leer, **dentro** de la transacción, la pertenencia del actor a grupos, su asignación y las ACEs de los ancestros de `path₁`, y repite las comprobaciones del paso 3; inserta o actualiza la `Ace`; `Version + 1`. **Justo antes del commit**, doble lectura de §5.4: vuelve a leer los ancestros (`path₂`) y la ubicación (propietario) con `IStorageQueries`; si el camino o el propietario cambiaron, deshace y repite desde el paso 2 (como mucho `AncestorRecheckAttempts`; agotados, `503 authorization_busy`). Es la **única** llamada a otro módulo con la transacción abierta: lecturas sin bloqueo y cortas (§7.10) **(decisión local)**.
5. Tras el commit: evento `AceChanged`, auditoría `authorization.ace.set` (antes y después), `IAuthorizationRequestCache.Clear()`. Respuesta `201` (creada) o `200` (actualizada) con la nueva `version` y `ETag`.

Un grupo borrado a la vez que se le concede una ACE: si el borrado confirmó antes, el `FOR KEY SHARE` del paso 4 no encuentra la fila → `404 principal_not_found`; si `SetAce` bloqueó antes, el borrado espera a su commit y después borra la ACE nueva en cascada. Como defensa, una violación de la FK `Ace.GroupId` (`23503`) también se traduce a `404 principal_not_found` (issue 0097).

### 7.2 Revocar una ACE (`RemoveAce`)

Igual que §7.1 (mismas restricciones sobre la ACE que se borra) con `DELETE`. Si la fila `NodeAcl` queda sin ACEs y sin marca, se borra. Auditoría `authorization.ace.removed`. Efecto: la siguiente evaluación ya no la ve (§5.5).

### 7.3 Cortar la herencia (`SetInheritance`)

1. `PUT /api/nodes/{id}/acl/inheritance` con `{inherit: false}` corta; con `{inherit: true}` la restablece. Idempotente.
2. Exige `share` sobre el Nodo (decisión del usuario), comprobado antes de informar de `409 node_in_trash` o `409 space_deleting`. **Restablecer** la herencia reactiva ACEs de ancestros y puede dar a terceros más de lo que tiene el actor (p. ej. `write` a un grupo cuando el actor solo tiene `read` y `share`); decisión del usuario en [Q63](../research/05-preguntas-resueltas.md#q63) (resuelta; ADR-0023), aplicada en 0085: se exige el `share` limitado sobre la unión de `Allow ∪ Deny` de las ACEs que se reactivarían (`403 share_exceeds_own_permissions`). Al **cortar** no hay restricción de «afecta a sí mismo» ni de `share` limitado: cortar nunca concede (§5.3) y el propietario, el superadmin y el admin asignado conservan el acceso. Si el actor pierde su propio acceso al cortar, puede recuperarlo quien administre el Espacio **(decisión local)**.
3. Solo `Folder` o `DeviceRoot`, nunca el Nodo raíz (§2.2).
4. Transacción: bloquea `NodeAcl`, fija `InheritanceCut`, `Version + 1`. Tras el commit: evento `InheritanceChanged`, auditoría `authorization.inheritance.cut` o `authorization.inheritance.restored`, `Clear()`.
5. **Sin cambio** (el Nodo ya está en el estado pedido): `204` sin auditoría, sin evento y sin cambio de `Version` **(decisión local)**. La unión de Q63 incluye las ACEs del propio Nodo decisor del corte superior, hasta el siguiente corte **(decisión local)**. Un cuerpo sin `inherit` da `400 invalid_request` **(decisión local)**. Mover el Nodo (PATCH) no toca Authorization: la marca viaja con el Nodo.
5. **Mover** un Nodo con la marca: la marca va con el Nodo (está ligada a su `NodeId`); en el destino sigue cortando. Un Nodo que entra en un subárbol cortado pasa a heredar solo hasta la marca. Storage no necesita saber nada de la marca.

### 7.4 Grupos

- Los crean y gestionan el `superadmin` y los `admin` (decisión del usuario). Un grupo creado por un admin queda gestionado por él (`ManagedByAdminUserId`); uno creado por el superadmin, solo por el superadmin, salvo que indique `managedByAdminUserId` **(decisión local)**.
- Un `admin` solo **añade** usuarios que tiene asignados (`403 user_not_manageable`). **Nadie puede añadirse a sí mismo a un grupo**, tampoco el `superadmin` (`403 cannot_add_self`, decisión del usuario en [Q61](../research/05-preguntas-resueltas.md#q61), resuelta; coherente con `ace_affects_self`); se comprueba antes que el resto de reglas de pertenencia. Puede **quitar** a cualquier otro miembro de un grupo que gestiona **(decisión local)**. **Nadie puede quitarse a sí mismo de un grupo**, tampoco el `superadmin` (`403 cannot_remove_self`, decisión del usuario en [Q68](../research/05-preguntas-resueltas.md#q68), resuelta): salir de un grupo con `deny` puede concederle acceso. Se comprueba antes que el resto de reglas. Límite aceptado y documentado (Q61): gestionar la pertenencia no pasa por el `share` limitado: el admin puede dar a sus usuarios el acceso que el grupo tenga por ACEs en Nodos que él no ve, y quitar a alguien de un grupo con `deny` puede concederle acceso (§5.3). Todo cambio de pertenencia se audita; las ACEs de un grupo las pone quien tiene `share`, que sabe quién gestiona el grupo.
- Borrar un grupo bloquea su fila (`FOR UPDATE`), después las filas `NodeAcl` afectadas en orden de `NodeId` y sube su `Version` (el `ETag` de esas ACL cambia), y borra en cascada sus miembros y sus ACEs. Si tiene ACEs, sin `confirm` responde `409 confirmation_required` con `aceCount` **(decisión local)**.
- Cada cambio de pertenencia es efectivo en la siguiente evaluación (sin caché global). Auditoría `authorization.group.*`; eventos `GroupMembershipChanged` y `GroupDeleted`.
- Concurrencia: `AddGroupMember` bloquea la fila del grupo (`FOR UPDATE`); el borrado del grupo la bloquea también, así que no puede quedar un miembro en un grupo borrado.

### 7.5 Asignaciones de admin

- Solo el `superadmin` las crea y las quita (`/api/admin/admins/{adminId}/assignments/…`). Idempotentes. Auditoría `authorization.admin_assignment.created` / `.removed` con `Details.origin`.
- **Asignación automática** (decisión del usuario en [Q52](../research/05-preguntas-resueltas.md#q52), resuelta): cuando un `admin` crea un usuario (`UserCreated` con `CreatedBy` admin y rol `user`) o un Espacio (`SpaceCreated` con `CreatedByUserId` admin), Authorization crea la asignación con `Origin = CreatedByAdmin`. Sin ella, el admin no podría gestionar lo que acaba de crear. Si el evento se pierde, no se repara por reconciliación (podría deshacer una retirada deliberada del superadmin): el superadmin asigna a mano y el fallo queda en el log **(decisión local)**.
- **Alcance** (decisión del usuario en [Q53](../research/05-preguntas-resueltas.md#q53), resuelta; [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)): asignar un usuario a un admin le permite gestionar ese usuario en Identity (alta de Invitaciones, restablecimiento, desbloqueo, desactivación, sus Dispositivos y Tokens), añadirlo a sus grupos **y le da acceso a los Espacios de ese usuario**: cuentan como Espacios asignados al admin, **de forma dinámica** (se calcula al autorizar, sin filas nuevas), los Espacios cuyo **propietario actual** es un usuario asignado, **incluidos su Espacio personal y los `DeviceRoot` de sus Dispositivos**. Cuentan para el acceso a sus Nodos (§5.1, paso 6, solo en Sesión `Pwa`) y para la administración global con `CanAdministerSpaceAsync` (cuota y eliminación de Espacios compartidos; §12.2), con dos límites decididos por el usuario en la revisión del PR #8: eliminar o reasignar el Espacio **personal** de un usuario desactivado lo hace **solo el superadmin** ([Q67](../research/05-preguntas-resueltas.md#q67), resuelta), y un admin no cambia el propietario ni reasigna hacia un usuario que tiene asignado (§7.6). El acceso se pierde al retirar la asignación del usuario, al cambiar el propietario del Espacio a alguien no asignado o si el usuario deja de tener rol `user` (asignación inerte). Un usuario desactivado sigue asignado **(interpretación del agente)**.
- **Interacciones** (Q53):
  - Con la asignación automática (Q52), un admin que crea un usuario accede a su Espacio personal desde que Storage lo crea (0051) y a los `DeviceRoot` de los Dispositivos que ese usuario vincule (0054).
  - Si además existe una asignación explícita `(admin, Espacio)` sobre un Espacio del usuario (p. ej. porque el admin lo creó, Q52), retirar la asignación del usuario no la quita: son independientes y el superadmin las ve por separado en `GET /api/admin/admins/{adminId}/assignments`. Al revés, retirar la asignación explícita de un Espacio que el admin **sigue alcanzando por su propietario** responde `409 space_reachable_via_user` con `viaUserId` y no cambia nada: el superadmin tiene que retirar antes la asignación de ese usuario (decisión del usuario en la revisión del PR #8).
  - **Blanqueo de acceso** (revisión del PR #8, decisión del usuario): si un admin pudiera nombrar propietario de un Espacio que le asignaron (o reasignarle Espacios) a un usuario que él tiene asignado, convertiría una asignación de Espacio, que el superadmin puede retirar, en un acceso por propietario que sobrevive a esa retirada. Por eso esas operaciones las hace el superadmin (`403 owner_change_requires_superadmin`, §7.6). Un admin tampoco puede nombrarse propietario ni ser destino de una reasignación (Q58).
  - Vía del «usuario títere» (Q62, resuelta: riesgo aceptado): el admin puede entrar **como** un usuario cuya contraseña controla (lo creó con la Invitación o se la restableció) y seguir haciéndolo tras perder la asignación. No se impide; se audita y se puede filtrar (`targetCreatedBy`, §8.4).
  - Los Espacios del `superadmin` y de otros admins no entran nunca por esta vía: solo se asignan usuarios con rol `user`.
- **Límite conocido**: con el restablecimiento de contraseña de E1 un admin puede tomar la cuenta de un usuario asignado y actuar como él; se audita, pero no se impide (riesgo aceptado en [Q62](../research/05-preguntas-resueltas.md#q62), resuelta; la PWA de E5 avisará al usuario).
- **Eliminación y reasignación del Espacio personal** (decisión del usuario en [Q67](../research/05-preguntas-resueltas.md#q67), resuelta): las hace **solo el superadmin**, aunque el admin acceda a ese Espacio por Q53 o lo tenga asignado explícitamente. Para un admin, `DeleteSpace` sobre un Espacio `Personal` y `ReassignUserSpaces` cuando el origen tiene Espacio personal responden `403 space_not_manageable`.
- **Cambio de rol**: si el admin deja de serlo, o el usuario asignado pasa a `admin`/`superadmin`, la asignación queda inerte (el evaluador mira el rol actual) y el manejador de `UserRoleChanged` la borra (§7.9). Si ese evento se pierde, o un `AssignToAdmin` se cruza con un cambio de rol, la **reconciliación** de §7.9 borra la asignación inerte para que no reviva si el usuario vuelve a ser admin.
- Cierra [Q19](../research/05-preguntas-resueltas.md#q19) (resuelta por E3) y el riesgo aceptado de [Q37](../research/05-preguntas-resueltas.md#q37): un `admin` deja de ver los Espacios de cualquier `user`; solo accede a lo asignado y ese acceso se audita.

### 7.6 Cambio de propietario del Espacio

Lo hace Storage (`ChangeSpaceOwner`, issue 0050, `PUT /api/spaces/{id}/owner`); E3 cambia **quién** puede (issue 0082):
1. Lo puede el `superadmin` o un admin con el Espacio entre sus Espacios asignados (`IAdministrationScope.CanAdministerSpaceAsync`, que incluye los Espacios de sus usuarios asignados por Q53); si no → `403 space_not_manageable`.
2. Para un admin, en este orden y **antes** que las validaciones del destino de E2 (`owner_not_found`, `owner_not_active`, `target_not_active`), para que no pueda enumerar usuarios con ellas (revisión del PR #8): (a) si el nuevo propietario es él mismo → `403 cannot_take_ownership` (Q58: ganaría inmunidad a `deny` y un acceso que sobrevive a que el superadmin le retire la asignación); (b) si el nuevo propietario es un usuario que **él tiene asignado** → `403 owner_change_requires_superadmin` (revisión del PR #8, decisión del usuario: evita el «blanqueo» de §7.5, porque con Q53 el admin seguiría alcanzando el Espacio por su propietario aunque le retiren la asignación del Espacio); (c) si no lo tiene asignado → `403 user_not_manageable`. **Consecuencia**: un admin nunca puede cambiar el propietario de un Espacio; lo hace el superadmin, que sí puede nombrarse propietario (control total, requisito 11), con auditoría. Las mismas reglas valen para el destino de la reasignación de 0069. Decisión del usuario en [Q58](../research/05-preguntas-resueltas.md#q58) (resuelta; ADR-0023). No cierra la vía **indirecta** de entrar como un «usuario títere», riesgo aceptado en [Q62](../research/05-preguntas-resueltas.md#q62) (resuelta).
   - **Escritura condicional** (revisión del PR #8, NB8): `ChangeSpaceOwner`, `DeleteSpace` y `ReassignUserSpaces` autorizan antes de su transacción con el propietario que leen; la escritura es condicional (`WHERE OwnerUserId = @propietarioLeído`, o por la versión del Espacio) y, si el propietario cambió entre medias, responden `409 space_owner_changed` y no aplican nada **(código: decisión local)**.
3. Se mantienen las reglas de E2: propietario existente y `Active`, Espacio personal con propietario fijo, uso de cuota sin cambios (storage.md §6.6, §6.11).
4. Efecto inmediato en la autorización: el propietario se lee en cada evaluación; el nuevo pasa a ser inmune a `deny` y el anterior solo conserva lo que le den las ACEs. No se crea ninguna ACE automática para el anterior ([Q58](../research/05-preguntas-resueltas.md#q58), resuelta). También cambia en ese momento qué admins acceden por asignación de usuario (Q53): los del nuevo propietario ganan el acceso y los del anterior lo pierden, salvo que tengan el Espacio asignado explícitamente.
5. Auditoría `storage.space.owner_changed` (Storage, sin cambios). Coordinación con E2: la reasignación de los Espacios de un usuario desactivado (0069) y la eliminación de Espacios (0068) usan la misma fachada (§12.2).

### 7.7 Explicar permisos efectivos

`GET /api/nodes/{id}/permissions?principalType=user|group&principalId=…` (sin parámetros: el propio actor). Lo puede usar quien tenga `share` o `admin` sobre el Nodo (decisión del usuario). Devuelve, para cada acción del catálogo, si está permitida y por qué, con el mismo evaluador (paso a paso, sin atajos):

```json
{
  "nodeId": "…", "principal": {"type": "user", "id": "…", "name": "pablo"},
  "basis": "acl",                               // owner | superadmin | admin_assignment | privileged | acl | none
  "inheritanceCut": false,                      // true si la búsqueda se detuvo en una marca «sin herencia»
  "inheritanceCutAt": "…",                      // Nodo con la marca que detuvo la búsqueda, o null
  "decidingNodeId": "…", "decidedBy": "individual",   // individual | groups | null
  "decidingEntries": [{"principal": {"type": "user", "id": "…"}, "allow": ["read"], "deny": []}],
  "actions": [{"action": "read", "allowed": true, "reason": "allowed_by_ace"},
              {"action": "write", "allowed": false, "reason": "not_granted_by_ace"}]
}
```

Razones: `owner`, `superadmin`, `admin_assignment`, `privileged` (solo para actores con base `Acl`), `allowed_by_ace`, `denied_by_ace`, `not_granted_by_ace`, `no_ace`. **Qué ve cada actor** **(decisión local)**: el superadmin, el propietario y el admin asignado ven la explicación completa. Un actor con base `Acl` ve `basis: "privileged"` (sin distinguir superadmin de admin asignado) cuando el principal explicado tiene acceso privilegiado; ve el `nodeId` y el nombre del Nodo decisor y del Nodo de corte solo si tiene `read` sobre ellos (si no, `decidingNodeId` e `inheritanceCutAt` son null y solo se informa `inheritanceCut: true`); en `decidingEntries` ve los principales y las acciones (necesarios para explicar), nunca ids de Nodos que no puede leer; así no revela qué usuarios son admin asignado ni la estructura de ancestros que no puede ver. Lo mismo vale para la lista `inherited` de `GET /api/nodes/{id}/acl`.

Para un **grupo** se evalúan solo sus ACEs (como si fuera un usuario sin ACE individual ni otros grupos). Tokens, Dispositivos y Sesiones `OAuthClient` no son principales de ACE: `400 invalid_principal_type` **(decisión local)**; E8 puede añadir la explicación de un Token.

`GET /api/nodes/{id}/permissions/mine` devuelve solo `{actions: [...]}` del principal actual (incluidos Token y Dispositivo, con sus filtros) para que la PWA muestre u oculte acciones. No exige permiso: un Nodo sin acceso devuelve la lista vacía **(decisión local)**.

**Implementado en el issue 0086** (`AclService.ExplainPermissionsAsync` y `GetMyPermissionsAsync`; `IAuthorizationQueries.GetEffectiveActionsAsync` la implementa `AuthorizationService`, con una sola pasada de `EvaluateAll` y la lectura de hechos de `AccessFactsReader`):
- Orden de comprobaciones de la explicación: parámetros (`400 invalid_principal_type`: un único parámetro informado, o un tipo distinto de `user`/`group`), Nodo (`404`), permiso `share` o `admin` (`403 node_action_denied` + `authorization.access.denied` con `Details.operation = explain_permissions`) y, por último, el principal (`404 principal_not_found`). Quien no puede explicar no averigua qué principales existen.
- `basis` y las razones salen de la traza de `EvaluateAll` (`decidingNodeId`, `decidedBy`, `decidingEntries` son los de la búsqueda, iguales para todas las acciones). Sin ACE decisora, `basis: "none"` y todas las razones `no_ace`.
- Auditoría: el admin por asignación deja `authorization.admin.access`; el superadmin en un Espacio ajeno, `authorization.superadmin.access` con `Details.operation = explain_permissions`. `GetMyPermissions` audita `authorization.admin.access` (acción `read`) como cualquier otra evaluación y no deja otra entrada.
- `GetMyPermissions` en un Nodo inexistente: `404 node_not_found`; el cambio a `404` sin acceso (Q90) y la exclusión de la Sesión `Device` son de los issues 0139 y 0217.

### 7.8 Emisión de Tokens (Q24)

`IssueToken` (Identity, issue 0030) llama, antes de crear el Token, a `ITokenScopeValidator.ValidateAsync(emisor, scopeNodeIds)` (issue 0088):
- Cada `scopeNodeId` debe existir y estar activo → si no, `400 invalid_scope` con el id.
- El emisor (siempre una Sesión interactiva, E1) debe tener `token.issue` sobre cada uno → si no, `403 node_action_denied` con el id, auditado como `identity.access.denied`.
- Las `scopeActions` no se recortan a los permisos del emisor: en cada uso se aplica la intersección (§5.1, filtro 3.2 + evaluación como usuario). Un Token nunca supera a su dueño.
- Cierra [Q24](../research/05-preguntas-resueltas.md#q24).
- **Implementado en el issue 0088**: `ITokenScopeValidator.ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, ct)` en `Authorization.Contracts` devuelve `TokenScopeValidation` (`Valid`, `InvalidScope(NodeId)`, `Denied(NodeId)`); `TokenScopeValidator` (Application) recorre los Nodos en orden y se detiene en el primero que falla: `GetNodeLocationAsync` no activo o inexistente da `InvalidScope`; `AuthorizeAsync(issuer, token.issue, nodeId)` denegado da `Denied`. `IssueToken` construye el emisor (usuario de la Sesión interactiva) y traduce `InvalidScope` a `400 invalid_scope` y `Denied` a `403 node_action_denied`, ambos con la extensión `nodeId` en el problema; `Denied` se audita como `identity.access.denied` con `TargetId` = Nodo y `Details.data.operation = token.issue`. No se crea el Token en ningún caso.

### 7.9 Limpieza y reconciliación

| Disparador | Efecto | Issue |
|---|---|---|
| `NodePurged(SpaceId, NodeIds)` | Borra `NodeAcl` (y en cascada sus ACEs) de esos Nodos | 0091 |
| `NodeMoved` con `OldSpaceId ≠ NewSpaceId` | Escribe en las `NodeAcl` del subárbol movido el Espacio que tiene ahora cada Nodo (§14.2) | 0144 |
| `SpaceDeleted(SpaceId)` | Borra las `NodeAcl` de ese `SpaceId` cuyo Nodo no existe o sigue en él, corrige las demás (§14.2) y borra las asignaciones `(admin, Space, SpaceId)` | 0091, 0144 |
| `UserRoleChanged` | Si el usuario deja de ser `admin`: borra sus asignaciones. Si deja de ser `user`: borra las asignaciones que lo tienen como objetivo. Auditoría con `Details.origin = role_changed` | 0091 |
| `UserDeactivated` | Nada: sus ACEs y pertenencias se conservan (no puede autenticarse) y la reactivación las recupera **(decisión local)** | - |
| `ReconcileAcl` (semanal) | (1) Recorre `NodeAcl` por lotes, borra las de Nodos que `IStorageQueries.GetNodeLocationsManyAsync` ya no encuentra (higiene: una ACE huérfana es inofensiva, los `NodeId` no se reutilizan) y corrige el `SpaceId` de las que no coincide con el del Nodo (0144). (2) Recorre `AdminAssignment` y borra las inertes: admin que ya no tiene rol `admin`, usuario objetivo que ya no tiene rol `user` o no existe, Espacio inexistente o en `Deleting` (`authorization.admin_assignment.removed`, `Details.origin = reconciled`). Repara los `UserRoleChanged`/`SpaceDeleted` perdidos y las carreras con `AssignToAdmin` (Q36). No crea asignaciones automáticas perdidas (§7.5) | 0091 |

Los manejadores son idempotentes (Q36). Una ACE puesta sobre un Nodo que se purga a la vez queda huérfana hasta la reconciliación.

- **Implementado en el issue 0091**: `NodePurgedHandler`, `SpaceDeletedHandler` y `UserRoleChangedHandler` (`Authorization.Application/Assignments`, registrados como manejadores de Storage e Identity) y `ReconcileAcl` (`RunAsync` devuelve `ReconcileAclResult(AclsDeleted, AssignmentsRemoved)`), ejecutado por `ReconcileAclJobService` (`DeviceCloud.Jobs`, servicio alojado: espera 1 minuto tras el arranque, pasa y repite cada `Authorization:Maintenance:ReconcileInterval`; un fallo se registra y no detiene el bucle). Los manejadores borran en una transacción y, tras confirmar, llaman a `Clear()` de la caché, auditan y publican. Cada asignación borrada audita `authorization.admin_assignment.removed` con principal `System`, `TargetId` = el admin y `Details.data` = `targetType` (`space`/`user`), `targetId` y `origin` (`space_deleted`, `role_changed` o `reconciled`; son cadenas de auditoría y de `AdminAssignmentChanged`, no valores del enum persistido) y publica `AdminAssignmentChanged(…, Assigned = false, origin)`. `ReconcileAcl` pagina las ACL por `NodeId` (lotes de 500, `ListNodeIdsPageAsync`), comprueba su existencia y su Espacio con el lote `IStorageQueries.GetNodeLocationsManyAsync` (los Nodos en la papelera cuentan como existentes) y audita `authorization.acl.reconciled` solo si borró o corrigió algo, con `Details.data.count` (borradas) y, si corrigió alguna, `Details.data.spaceCorrected` (0144); `ReconcileAclResult` añade `AclsMoved`; las asignaciones se recorren con `ListPageAsync` y se consideran inertes según la tabla de arriba (los resúmenes de usuario se memorizan por pasada). Todo es idempotente.

### 7.10 Concurrencia y orden de bloqueos

**Authorization no toma bloqueos en tablas de Storage ni de Identity** y no escribe `NodeClosure`, así que no participa en el orden global de [storage.md §6.4](storage.md#64-crear-mover-y-renombrar-nodos). Reglas **(decisión local)**:
- `AuthorizeAsync` no bloquea nada: lecturas MVCC (instantánea de §5.4). Se recomienda llamarlo **fuera** de la transacción del llamante; si se llama dentro, solo ocupa una conexión más del pool, sin riesgo de interbloqueo (las lecturas no esperan a bloqueos de fila).
- **Ventana residual y pool** **(decisión local)**: entre la lectura de `path₂` y el commit queda una ventana de milisegundos en la que un movimiento puede confirmarse; se acepta como la de §5.5 (equivale a ordenar el movimiento después). Cada mutación de ACL ocupa brevemente **dos** conexiones (la transacción y la doble lectura); para que muchas `SetAce` simultáneas no agoten el pool (lo que daría un *timeout*, no un `503`), un limitador en proceso (`Authorization:MaxConcurrentAclMutations`, 4 por defecto) las encola; si la espera supera `Authorization:AclMutationQueueTimeout` (5 s), responde `503 authorization_busy` con `Retry-After`.
- Las mutaciones de Authorization leen las fachadas de otros módulos **antes** de abrir su transacción. Única excepción: la doble lectura de ancestros y propietario justo antes del commit en `SetAce`, `RemoveAce` y `SetInheritance` (§7.1, paso 4), que son lecturas cortas sin bloqueo en otra conexión; ninguna otra llamada se hace con la transacción abierta (evita agotar el pool).
- Orden de bloqueo dentro del esquema `authorization`: 1) filas `UserGroup` (en orden de `Id`; `FOR KEY SHARE` explícito cuando solo se referencia el grupo, como en `SetAce`, para que la FK no lo tome después); 2) filas `NodeAcl` (en orden de `NodeId`); 3) filas `Ace`; 4) `AdminAssignment`. `DeleteGroup` sigue el mismo orden (grupo, `NodeAcl` afectadas, cascada). Las transacciones son SERIALIZABLE con reintento ante `40001`/`40P01` (`TransactionRetry`).

Intercalados revisados (los prueban los issues 0093 y 0097):

| Intercalado | Garantía |
|---|---|
| Conceder o revocar una ACE mientras se evalúa un permiso | La evaluación lee la ACL en una instantánea: ve el estado anterior o el posterior, nunca una mezcla. Toda evaluación que empieza tras el commit ve el cambio |
| Mover un Nodo mientras se evalúa | Doble lectura de ancestros (§5.4): si el camino cambió, se repite. Nunca se combina la ACL actual con un camino que no coincidió en el tiempo |
| Mover un Nodo con la marca «sin herencia» mientras se corta o restablece la herencia en otro Nodo | Independientes: la marca está en `NodeAcl` y el árbol en Storage; cada evaluación combina el camino y las marcas de un mismo instante |
| Quitar a un usuario de un grupo mientras usa una ACE del grupo para conceder (`SetAce`) | SERIALIZABLE: las dos transacciones tienen un orden serie válido (conceder antes de quitar). Si el orden fuera imposible, una aborta y se reintenta |
| Borrar un grupo mientras se le concede una ACE o se añade un miembro | Bloqueo de la fila del grupo y FK con cascada: o el grupo existe cuando se confirma la ACE o el miembro, o la operación falla con `404` |
| Retirar una asignación mientras el admin opera | La siguiente evaluación ya no la ve. Una operación ya autorizada termina (ventana de una petición) |
| Cambiar el propietario mientras se evalúa | El propietario se lee al principio de la evaluación; la decisión corresponde al propietario de ese instante, también para el acceso de un admin por asignación de usuario (Q53) |
| Dos actores modifican la ACL del mismo Nodo | Bloqueo de `NodeAcl` y, con `If-Match`, `412 acl_version_mismatch` al segundo |
| Mover el Nodo mientras se concede o se revoca una ACE (`SetAce`, `RemoveAce`, `SetInheritance`) | Doble lectura de ancestros y propietario justo antes del commit (§7.1, paso 4): si cambiaron, se deshace y se repite con el camino nuevo (issue 0097) |
| Mover el Nodo o el destino entre `AuthorizeAsync` y la transacción del llamante (p. ej. `MoveNode`) | Ventana aceptada de §5.5: la operación equivale a haberse ordenado antes del movimiento |
| Un Nodo entra en la papelera o su Espacio pasa a `Deleting` entre la comprobación de estado (fuera de la transacción, §7.1 paso 2) y el commit de `SetAce`, `RemoveAce` o `SetInheritance` **(decisión local)** | Equivale al orden «conceder y luego mandar a la papelera». Si la purga confirma antes de la doble lectura, `404 node_not_found`; si después, queda una ACE huérfana que la reconciliación de §7.9 borra |

## 8. Eventos de dominio y auditoría

### 8.1 Eventos

Publicados por Authorization (`DeviceCloud.Authorization.Contracts`), tras el commit:

| Evento | Datos | Consumidores previstos |
|---|---|---|
| `AceChanged` | NodeId, SpaceId, PrincipalType, PrincipalId, Removed | E5, E8, E10 (metadatos de ACL en el export) |
| `InheritanceChanged` | NodeId, SpaceId, InheritanceCut | E5, E10 |
| `GroupMembershipChanged` | GroupId, UserId, Added | E5 |
| `GroupDeleted` | GroupId | E5 |
| `AdminAssignmentChanged` | AdminUserId, TargetType, TargetId, Assigned, Origin | E5, E9 |

Los eventos implementan `IAuthorizationEvent` y sus consumidores `IAuthorizationEventHandler<in TEvent>` (Authorization.Contracts). La Application publica por el puerto `IAuthorizationEventPublisher.PublishAsync(IAuthorizationEvent, ct)`; el adaptador en proceso registra y no propaga los fallos de los manejadores. Las asignaciones dinámicas de Q53 no emiten evento.

Consumidos: de Identity, `UserCreated` y `UserRoleChanged`; de Storage, `SpaceCreated` (con `CreatedByUserId`, que añade 0081), `SpaceOwnerChanged` (0082), `NodeMoved` (0076, para `NodeAcl.SpaceId`), `SpaceDeleted` y `NodePurged`. Ningún consumidor necesita invalidar cachés: no hay caché global.

### 8.2 Catálogo de auditoría de Authorization

Constantes en `Authorization.Contracts` (`AuthorizationAuditActions`). Todas llevan principal, resultado, `NodeId`/`SpaceId` cuando aplica y `TargetId` (grupo, usuario o admin afectado).

| Acción | Cuándo | Principal |
|---|---|---|
| `authorization.ace.set` / `authorization.ace.removed` | Alta, cambio o baja de una ACE (`Details`: principal, `allow`/`deny` antes y después) | Usuario |
| `authorization.inheritance.cut` / `authorization.inheritance.restored` | Marca «sin herencia» | Usuario |
| `authorization.group.created` / `authorization.group.renamed` / `authorization.group.deleted` | Grupos (`deleted` con `aceCount`) | Superadmin / admin |
| `authorization.group.member_added` / `authorization.group.member_removed` | Pertenencia | Superadmin / admin |
| `authorization.admin_assignment.created` / `authorization.admin_assignment.removed` | Asignaciones (`Details.origin`: `manual`, `created_by_admin`, `role_changed`, `space_deleted`) | Superadmin / Sistema |
| `authorization.admin.access` | Acceso de un admin con base `AdminAssignment` (agregado, §8.3) | Admin (o su Token o Dispositivo) |
| `authorization.superadmin.access` | El superadmin lee la ACL (`GetNodeAcl`), la explica (`ExplainPermissions`) o la modifica en un Espacio ajeno: Authorization, como llamante, actúa ante `AuditAsSuperadmin` igual que Storage (`Details.operation`) | Superadmin |
| `authorization.access.denied` | `403` en un caso de uso de Authorization | Cualquiera |
| `authorization.acl.reconciled` | Pasada de `ReconcileAcl` con borrados o correcciones de `SpaceId` (agregada) | Sistema |
| `audit.retention.applied` | Pasada de retención de la auditoría (agregada). Constante de `Audit.Contracts` (`AuditAuditActions`), no de Authorization | Sistema |

Política de E3 (decisión del usuario): se auditan **las mutaciones, todas las denegaciones y los accesos del superadmin sobre datos ajenos**; las lecturas normales **no**. E3 añade el acceso del admin por asignación (cierra el riesgo de Q37). Las denegaciones de `AuthorizeAsync` las sigue auditando el llamante (`storage.access.denied`, `identity.access.denied`), como en E1 y E2: Authorization no duplica esas entradas.

### 8.3 Agregación de entradas repetidas

Decisión del usuario: todas las denegaciones se auditan, pero las repetidas del mismo principal, acción y Nodo en una ventana corta forman **una entrada con contador**. Implementación en el módulo Audit (issue 0089), transparente para los llamantes:
- Se agregan **solo** estas acciones (lista cerrada en `Audit.Infrastructure`): las denegaciones `identity.access.denied`, `storage.access.denied` y `authorization.access.denied`, las de E4 `backup.access.denied`, `ingest.access.denied`, `ingest.upload.hash_mismatch` e `ingest.upload.metadata_mismatch` (backup.md §8.2, ingest.md §7.4; issue 0128, mismo tratamiento y ventana que las denegaciones), los rechazos de prueba de reautenticación `identity.reauthentication.proof_rejected` (identity.md §15.10, ventana de las denegaciones), y los accesos privilegiados `storage.superadmin.access`, `authorization.superadmin.access` y `authorization.admin.access` **(decisión local)**, y las lecturas de contenido de una restauración `backup.restore.content_read` (E6, issue 0185; ventana de los accesos privilegiados). No se agregan los fallos de login (`identity.login.failed`) ni ninguna mutación: conservan una entrada por intento con su dirección de origen.
- **Clave**: `(Action, PrincipalType, PrincipalId, NodeId, TargetId, SourceAddress, Via)` para todas, donde `Via` es `Details.via` de `authorization.admin.access` (`space` u `owner`), `Details.reason` de `identity.reauthentication.proof_rejected` (para que un `expired` no tape un `other_session`) y vacío en las demás; en el primer caso, para que un acceso por propietario no se confunda con uno por asignación del Espacio (revisión del PR #8; `Details.viaUserId` se conserva en la entrada): la dirección de origen forma parte de la clave, así que no se pierden las direcciones de un atacante. Los accesos privilegiados se agregan **por Nodo** (no por Espacio), para que siempre conste qué Nodos leyó el superadmin o el admin (ADR-0007: «siempre auditado») **(decisión local)**.
- **Ventana fija** (`WindowStart` = `floor(At / ventana) · ventana`): `INSERT … ON CONFLICT (AggregationKey, WindowStart) WHERE AggregationKey IS NOT NULL DO UPDATE SET RepeatCount = RepeatCount + 1, LastAt = GREATEST(LastAt, excluded.LastAt)`: atómico y sin carreras (`GREATEST` hace inocuo un orden de llegada distinto al de `At`). Ventanas por defecto: `DenialAggregationWindow` 60 s y `PrivilegedAccessAggregationWindow` 15 min (§9). `AggregationKey` es el SHA-256 en hexadecimal (`varchar(64)`) de los campos de la clave unidos con `U+001F`; `WindowStart` se calcula en UTC desde la época Unix. Los detalles (`Details`) de una entrada agregada son los de la primera de la ventana: la acción intentada de las repeticiones (p. ej. `Details.data.action` de una denegación) no se conserva, solo el contador. Excepción: en `backup.restore.content_read`, `Details.data.count` y `Details.data.bytes` se **suman** con los de cada repetición (peticiones servidas y bytes que se empiezan a servir); la clave es la general, con el Dispositivo como principal y el `DeviceRoot` como Nodo.
- El contrato `IAuditLog` sigue sin operaciones de modificación ni borrado: el incremento del contador es interno del adaptador.

### 8.4 Consulta

- `GET /api/admin/audit` con filtros (`from`, `to`, `action` o prefijo `action=storage.*`, `principalType`, `principalId`, `nodeId`, `spaceId`, `targetId`, `outcome`, `approvalId`), orden por `At` descendente y paginación por cursor; `limit` ≤ `Audit:PageMaxSize`; el rango máximo por consulta es `Audit:QueryMaxRangeDays` (`400 invalid_audit_query`) **(decisión local)**.
- `approvalId` (GUID; otro valor es `400 invalid_audit_query`) devuelve las entradas cuyo `Details.data.approvalId` coincide (la llamada MCP, la solicitud y la acción ejecutada), con el índice parcial de expresión `IX_audit_entries_ApprovalId` (issue 0267).
- Solo **sesión interactiva** de `superadmin` o `admin` (decisión del usuario). El `superadmin` ve todo. El `admin` ve las entradas de su alcance ([Q57](../research/05-preguntas-resueltas.md#q57), resuelta, ampliada con Q53): `SpaceId` en sus Espacios asignados (los asignados explícitamente **y** los que tienen como propietario actual a un usuario asignado, con `IAdministrationScope.GetScopeAsync` en el momento de la consulta), o principal (`PrincipalUserId`) o `TargetId` entre sus usuarios asignados o él mismo. Las entradas de sistema sin Espacio solo las ve el superadmin. Como el alcance se calcula al consultar, el admin ve también las entradas anteriores a la asignación de esos Espacios o usuarios, igual que con una asignación de Espacio.
- Filtro `targetCreatedBy` ([Q62](../research/05-preguntas-resueltas.md#q62), resuelta): limita el resultado a entradas cuyo `TargetId` es un usuario creado por ese admin (`User.CreatedByUserId`, leído con `IIdentityQueries`), para revisar las acciones de un admin sobre los usuarios que él creó (p. ej. `principalId=<admin>&targetCreatedBy=<admin>`) **(nombre del parámetro: decisión local)**.
- Para filtrar así, Audit guarda `SpaceId` y `PrincipalUserId` (usuario propietario del principal) al escribir. Si el registro trae `NodeId` sin `SpaceId`, Audit lo resuelve con `IStorageQueries.GetNodeLocationAsync` en la escritura (las escrituras son mutaciones y denegaciones, no lecturas) **(decisión local)**. Implementado en 0089: `IAuditLog` es singleton e `IStorageQueries` es de ámbito, así que el adaptador resuelve la consulta en un ámbito por llamada (`ScopedSpaceResolver`); si Storage no está registrado o el Nodo no existe, la entrada se escribe con `SpaceId` nulo (nunca falla por ello). `PrincipalUserId` es el propio usuario, o `OnBehalfOfUserId` en Dispositivos y Tokens.
- Consultar la auditoría no se audita **(decisión local)**.
- **Implementado en el issue 0090**: `QueryAudit` (`Audit.Application/Queries`) y su puerto `IAuditQueries` (adaptador `EfAuditQueries`, una sentencia SQL parametrizada por consulta). Orden de comprobaciones: rol (`insufficient_role`, con `authorization.access.denied` y `data.operation = audit.query`), validación de parámetros (`invalid_audit_query`: fechas ISO, `from` ≤ `to`, rango ≤ `Audit:QueryMaxRangeDays`, GUID, `outcome` y `principalType` conocidos, `action` exacta o prefijo terminado en `.*`, `limit` entero ≥ 1), cursor (`invalid_cursor`) y visibilidad. El filtro y la visibilidad son condiciones del mismo `WHERE`: un filtro solo estrecha, de modo que filtrar por algo fuera del ámbito devuelve una página vacía y no revela que exista. Visibilidad del admin: `SpaceId` en su ámbito, o `PrincipalUserId` o `TargetId` en los usuarios de su ámbito (más él mismo). `principalId` casa con `PrincipalId`, `PrincipalUserId` o, en las entradas `Anonymous` (p. ej. `identity.login.failed`), con el `TargetId` **(decisión local)**. `targetCreatedBy` se resuelve con `IIdentityQueries.ListUsersAsync` (`CreatedByUserId`) y se aplica como `TargetId = ANY(...)`; un creador sin usuarios da una página vacía. Orden `(At, Id)` descendente con cursor de teclado sobre esa pareja; una entrada agregada conserva su `At` (solo cambian `LastAt` y `RepeatCount`), así que la paginación es estable. `limit` por defecto 100, acotado por `Audit:PageMaxSize` (500; rango 50–5000); un `from` ausente no acota el rango y un `to` ausente vale «ahora» **(decisión local)**. Ajustes `Audit:PageMaxSize` y `Audit:QueryMaxRangeDays` (1–3650) validados al arrancar. La consulta de 1 M de entradas no hace Seq Scan con los índices existentes (test de planes), sin índice nuevo.

### 8.5 Retención

`PurgeExpiredAudit` (diario, issue 0098) borra por lotes las entradas con `LastAt < ahora − Audit:RetentionDays` (365 días por defecto, configurable: decisión del usuario «retención configurable»; valor: decisión local) y deja una entrada agregada `audit.retention.applied`. El borrado usa un puerto interno de `Audit.Application` (`IAuditMaintenance`), no `IAuditLog`. Relación con [Q43](../research/05-preguntas-resueltas.md#q43) (resuelta: `storage.version.created` se audita por Versión): la retención acota el crecimiento; agregar por Ejecución solo se hará en E4 si las mediciones de volumen lo exigen.

**Implementado en el issue 0098**: `PurgeExpiredAudit` (`Audit.Application`) llama a `IAuditMaintenance.DeleteExpiredBatchAsync(cutoff, batchSize, ct)` (adaptador `EfAuditMaintenance`, una sentencia `DELETE … WHERE "Id" IN (SELECT … LIMIT @batchSize)`) en lotes de 5000 hasta que uno viene incompleto. La condición es `"At" < corte AND "LastAt" < corte` (como `At ≤ LastAt`, equivale a `LastAt < corte` y deja que el índice por `At` pode el recorrido; no hay índice por `LastAt`). Si borró algo, escribe una sola entrada `audit.retention.applied` (`AuditAuditActions.RetentionApplied`, principal `System`, `Details.data.deleted` y `Details.data.retentionDays`); si no borró nada, no escribe nada **(decisión local)**. `PurgeExpiredAuditJobService` (`DeviceCloud.Jobs`) espera 1 minuto tras el arranque y repite cada `Audit:Maintenance:RetentionInterval` (24 h por defecto, 1 h–7 días); un fallo se registra y no detiene el bucle. `Audit:RetentionDays` (365, 30–3650) y el intervalo se validan al arrancar con `AuditAggregationOptionsValidator` y nombran el ajuste. `IAuditMaintenance` no está en `Audit.Contracts` e `IAuditLog` sigue sin operaciones de borrado ni modificación (tests de arquitectura).

Esquema ampliado de `audit.audit_entries` **(decisión local)**: se añaden las columnas `Outcome`, `TargetId`, `SourceAddress` (antes dentro de `Details`, identity.md §3.3), `SpaceId`, `PrincipalUserId`, `AggregationKey?`, `WindowStart?`, `RepeatCount` (1 por defecto) y `LastAt`, con índices por `At`, `(SpaceId, At)`, `(PrincipalUserId, At)` y `(TargetId, At)`. La migración (`ExtendAuditEntries`) copia los valores de `Details` a las columnas nuevas (`Outcome` por defecto `Succeeded` si falta, `LastAt = At`, `PrincipalUserId` desde `onBehalfOfUserId` o el propio usuario; `SpaceId` queda nulo en las entradas anteriores) y crea un índice único parcial por `(AggregationKey, WindowStart)`. `Details` conserva su forma anterior (duplica las columnas). `AuditRecord` gana la propiedad opcional `SpaceId` (aditiva, `init`).

## 9. Ajustes

Leídos de configuración y validados al arrancar (un valor fuera de rango impide arrancar el Host con un mensaje que nombra el ajuste).

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `Authorization:MaxAcesPerNode` | 256 | 16–4096 | Decisión local |
| `Authorization:MaxConcurrentAclMutations` / `Authorization:AclMutationQueueTimeout` | 4 / 5 s | 1–64 / 1–60 s | Decisión local (§7.10) |
| `Authorization:AncestorRecheckAttempts` | 3 | 1–10 | Decisión local (§5.4) |
| `Authorization:TransactionRetry` (`MaxAttempts`, `BaseDelay`) | 3, 50 ms | 1–10, 10–1000 ms | Decisión local (mismo criterio que Storage) |
| `Authorization:SharedWithMePageMaxSize` | 200 | 50–1000 | Decisión local |
| `Authorization:Maintenance:ReconcileInterval` | 7 días | 1 h–30 días | Decisión local |
| `Audit:RetentionDays` | 365 | 30–3650 | Usuario (configurable); valor: decisión local |
| `Audit:DenialAggregationWindow` | 60 s | 10 s–1 h | Usuario (ventana corta); valor: decisión local |
| `Audit:PrivilegedAccessAggregationWindow` | 15 min | 1 min–24 h | Decisión local |
| `Audit:PageMaxSize` / `Audit:QueryMaxRangeDays` | 500 / 366 | 50–5000 / 1–3650 | Decisión local |
| `Audit:Maintenance:RetentionInterval` | 24 h | 1 h–7 días | Decisión local |

## 10. API REST

Prefijo `/api`. Errores en Problem Details (RFC 9457) con la extensión `code`. Sin sesión: `401`. Con sesión pero sin permiso: `403` con `code` y auditoría `authorization.access.denied`. Las rutas de gestión exigen sesión interactiva (`403 interactive_session_required`), salvo `GET /api/nodes/{id}/permissions/mine`. `503 authorization_busy` con `Retry-After` cuando se agotan los reintentos (§5.4, §3.1).

### 10.1 ACL de un Nodo

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/acl/templates` | - | `200 [{name: "reader"\|"editor"\|"manager", actions: []}]` | - |
| `GET /api/nodes/{id}/acl` | - | `200 {nodeId, version, inheritanceCut, entries: [{principal: {type, id, name}, allow, deny}], inherited: [{nodeId, name, entries}], inheritanceStopsAt?}` + `ETag` | `403 node_action_denied`, `404 node_not_found` |
| `PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}` | `{allow: [], deny: []}`, `If-Match?` | `201`/`200 {version}` + `ETag` | `400 invalid_action`, `400 invalid_principal_type`, `400 empty_ace`, `400 conflicting_flags`, `403 node_action_denied`, `403 share_exceeds_own_permissions`, `403 ace_affects_self`, `404 node_not_found`, `404 principal_not_found`, `409 principal_not_active`, `409 node_in_trash`, `409 space_deleting`, `409 acl_too_large`, `412 acl_version_mismatch` |
| `DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}` | `If-Match?` | `200 {version}` | `403 node_action_denied`, `403 share_exceeds_own_permissions`, `403 ace_affects_self`, `404 ace_not_found`, `409 node_in_trash`, `409 space_deleting`, `412 acl_version_mismatch` |
| `PUT /api/nodes/{id}/acl/inheritance` | `{inherit: bool}` | `204` | `400 invalid_request`, `400 not_a_folder`, `400 inheritance_not_applicable`, `403 node_action_denied`, `403 share_exceeds_own_permissions` (solo al restablecer), `404 node_not_found`, `409 node_in_trash`, `409 space_deleting` |
| `GET /api/nodes/{id}/permissions` | `?principalType=user\|group&principalId=` | `200 Explanation` (§7.7) | `400 invalid_principal_type`, `403 node_action_denied`, `404 node_not_found`, `404 principal_not_found` |
| `GET /api/nodes/{id}/permissions/mine` | - | `200 {actions: []}` | `404 node_not_found` |
| `GET /api/me/shared` | `?cursor=&limit=` | `200 {items: [{nodeId, spaceId, name, kind, via: {type, id, name}, actions}], nextCursor}` | - |
| `GET /api/directory/principals` | `?q=&type=user\|group` | `200 [{type, id, name, displayName?}]` (máx. 50) | - |

`principalType` en la ruta: `user` o `group`. Las acciones viajan con sus nombres del catálogo (`backup.manage`, `token.issue`).

### 10.2 Grupos

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/groups` | `?q=&cursor=&limit=` | `200 {items: [{id, name, managedByAdminUserId, memberCount}], nextCursor}` | `403` |
| `POST /api/admin/groups` | `{name, managedByAdminUserId?}` | `201 {id, name, managedByAdminUserId}` | `400 invalid_group_name`, `403`, `409 group_name_taken`, `409 not_an_admin` |
| `GET /api/admin/groups/{id}` | - | `200 {id, name, managedByAdminUserId, members: [{userId, userName, displayName}]}` | `403 group_not_manageable`, `404 group_not_found` |
| `PATCH /api/admin/groups/{id}` | `{name}` | `204` | `400 invalid_group_name`, `403 group_not_manageable`, `404 group_not_found`, `409 group_name_taken` |
| `DELETE /api/admin/groups/{id}` | `{confirm?}` | `204` | `403 group_not_manageable`, `404 group_not_found`, `409 confirmation_required` (`aceCount`) |
| `PUT /api/admin/groups/{id}/members/{userId}` | - | `204` | `403 cannot_add_self`, `403 group_not_manageable`, `403 user_not_manageable`, `404 group_not_found`, `404 user_not_found`, `409 user_not_active` |
| `DELETE /api/admin/groups/{id}/members/{userId}` | - | `204` | `403 cannot_remove_self`, `403 group_not_manageable`, `404 group_not_found` |

### 10.3 Asignaciones de admin

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/admins/{adminId}/assignments` | - | `200 {spaces: [{spaceId, name, origin, assignedAt, viaUserId?}], users: [{userId, userName, origin, assignedAt}]}`. `spaces` incluye los Espacios asignados de forma dinámica por su propietario (Q53) con `origin: "owner_assigned"`, `viaUserId` y sin `assignedAt` **(decisión local)**; `DELETE …/spaces/{spaceId}` sobre un Espacio que el admin alcanza por su propietario responde `409 space_reachable_via_user` con `viaUserId` (decisión del usuario): se quita antes la asignación del usuario | `403`, `404 user_not_found`, `409 not_an_admin` |
| `PUT /api/admin/admins/{adminId}/assignments/spaces/{spaceId}` | - | `204` | `403`, `404 user_not_found`, `404 space_not_found`, `409 not_an_admin`, `409 space_deleting` |
| `DELETE /api/admin/admins/{adminId}/assignments/spaces/{spaceId}` | - | `204` | `403`, `404 assignment_not_found`, `409 space_reachable_via_user` (`viaUserId`; también si existe la asignación explícita, que no se borra) |
| `PUT /api/admin/admins/{adminId}/assignments/users/{userId}` | - | `204` | `403`, `404 user_not_found`, `409 not_an_admin`, `409 target_not_assignable` |
| `DELETE /api/admin/admins/{adminId}/assignments/users/{userId}` | - | `204` | `403`, `404 assignment_not_found` |
| `GET /api/admin/assignments` | `?spaceId=` o `?userId=` | `200 [{adminUserId, userName, origin}]` | `403` |
| `GET /api/me/assignments` | - | `200` igual que el primero, del admin actual | `403` (no admin) |

Todas salvo la última exigen `superadmin`; las exige con sesión interactiva (un Token recibe `403 interactive_session_required`). Códigos: `403 superadmin_required` (admin o user en una ruta de superadmin, código común del proyecto; con auditoría `authorization.access.denied`), `403 insufficient_role` (solo `GET /api/me/assignments` por un no admin, mismo significado que en Identity) y `400 invalid_query` (`GET /api/admin/assignments` sin exactamente uno de `spaceId`/`userId`). Auditoría: `authorization.admin_assignment.created` / `.removed` con `Details.origin = manual`, solo cuando la fila cambia (PUT y DELETE son idempotentes en el efecto y en la auditoría). `AdministrationScopeSnapshot(IReadOnlyList<Guid> SpaceIds, IReadOnlyList<Guid> UserIds)` es el resultado de `GetScopeAsync`.

### 10.4 Auditoría

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/audit` | `?from=&to=&action=&principalType=&principalId=&nodeId=&spaceId=&targetId=&targetCreatedBy=&outcome=&approvalId=&cursor=&limit=` | `200 {items: [{id, at, lastAt, repeatCount, principal: {type, id, userId}, action, outcome, nodeId, spaceId, targetId, sourceAddress, details}], nextCursor}` | `400 invalid_audit_query`, `403` |

**Implementado en el issue 0090**: `AuditEndpoints` (`DeviceCloud.Api/Audit`), con `RequireInteractiveSession("audit.query")` (un Token recibe `403 interactive_session_required`). `StatusOf`: `invalid_audit_query` e `invalid_cursor` son `400`; `insufficient_role`, `403`. `details` es el documento JSON guardado (los detalles de Authorization cuelgan de `data`; los de Storage no). `nextCursor` es nulo en la última página.

### 10.5 Cambios en rutas existentes (sin cambiar sus contratos)

| Ruta (módulo) | Cambio en E3 |
|---|---|
| `GET/PATCH /api/admin/users…`, invitaciones, restablecimiento, desbloqueo, desactivación (Identity) | Un `admin` solo ve y gestiona sus usuarios asignados: los demás no aparecen en el listado y responden `403 user_not_manageable` (0080) |
| `GET /api/devices?userId=`, `GET /api/tokens?ownerId=`, revocaciones (Identity) | Igual: ajenos no asignados → `403 user_not_manageable` (0080) |
| `POST /api/tokens` (Identity) | Valida `scopeNodeIds` con `ITokenScopeValidator`: `400 invalid_scope`, `403 node_action_denied` (0088) |
| `POST /api/spaces`, `PUT /api/spaces/{id}/quota`, `PUT /api/spaces/{id}/owner`, `DELETE /api/spaces/{id}`, `/api/admin/users/{id}/quota`, `/api/admin/users/{id}/spaces/reassign` (Storage) | `StorageAdministrationPolicy` usa `IAdministrationScope` (0081, 0082). `PUT /api/spaces/{id}/owner` añade `403 cannot_take_ownership`, `403 owner_change_requires_superadmin`, `403 user_not_manageable` y `409 space_owner_changed`; `POST /api/admin/users/{id}/spaces/reassign` añade esos mismos cuatro y `403 space_not_manageable`; `DELETE /api/spaces/{id}` añade `409 space_owner_changed`. `409 space_owner_changed` puede aparecer aunque la autorización no dependiera del propietario (p. ej. para el superadmin): la escritura condicional se aplica siempre (§7.6) |

MCP: E3 no expone tools. `set_acl` (ADR-0009) se especifica en E8 y, por [Q26](../research/05-preguntas-resueltas.md#q26) y [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), solo se ejecuta tras aprobación humana fuera de banda.

## 11. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio | Validación de ACE (vacía, conflicto, catálogo), nombres de grupo, asignaciones; **tablas de verdad A–D completas** (§5.2) como tests parametrizados, con el admin asignado por Espacio y por propietario (Q53: asignación de usuario, propietario con otro rol, cambio de propietario); plantillas | `tests/Unit` |
| Propiedades (dominio) | Con árboles, grupos, ACEs y marcas aleatorios (CsCheck): el evaluador coincide con un **oráculo ingenuo** (recorrido literal de ADR-0007); el propietario siempre tiene todo; añadir `deny` a una ACE existente, o una ACE sin `allow`, nunca concede; cortar la herencia nunca concede; Token ⊆ (usuario ∩ scopes); Dispositivo ⊆ usuario; las acciones sensibles nunca se conceden a Token, `OAuthClient` ni `Device`; un Token, una Sesión `OAuthClient` o un Dispositivo de un admin nunca obtienen base `AdminAssignment`, ni los de un superadmin base `Superadmin` (Q70); el resultado no depende del orden de las ACEs | `tests/Unit` |
| Aplicación | Cada caso de uso con fakes: camino feliz, cada código de error, permiso denegado, `share` limitado, `ace_affects_self`, auditoría y eventos emitidos, `Clear()` de la caché | `tests/Unit` |
| Contrato del puerto | Suite abstracta `AuthorizationServiceContract` (issue 0092): la tabla de verdad de 0049 (comportamiento de E2 que se conserva) más la de E3, heredada por la implementación real con PostgreSQL. Los fakes de `IAuthorizationService` de otros módulos (`FakeAuthorization`) heredan una versión reducida (sin ámbito de Token ni acciones sensibles); además, en `tests/Integration`, una propiedad CsCheck contra PostgreSQL (`DC_PROPERTY_CASES`, `DC_PROPERTY_SEED`) compara `AuthorizeAsync` y `GetEffectiveActionsAsync` con una copia del oráculo de 0075 | `tests/Contracts` |
| Integración | Repositorios y migraciones con PostgreSQL (Testcontainers); el evaluador SQL coincide con el oráculo en memoria sobre árboles generados; flujos HTTP con `WebApplicationFactory`; manejadores de eventos; agregación y retención de auditoría | `tests/Integration` |
| Concurrencia | Intercalados de §7.10 con decoradores de prueba que detienen al evaluador en una llamada exacta (sin esperas) y 20 repeticiones (issue 0093): `AuthorizationConcurrencyTests`; el borrado de grupo contra `AddGroupMember` ya lo cubre `GroupHttpTests`; los de edición de ACL, 0097 | `tests/Integration` |
| Rendimiento | Árbol de profundidad `MaxNodeDepth` (128), 100 000 Nodos, 10 000 ACEs, 50 grupos: `AuthorizeAsync` p95 ≤ 10 ms y `AuthorizeManyAsync` de 500 hijos p95 ≤ 100 ms en el contenedor de CI (objetivos de [Q56](../research/05-preguntas-resueltas.md#q56), **decisión del usuario**; si no se cumplen, se registra la medición en Q56) (issue 0094) | `tests/Integration` (rasgo `Category=Performance`; los tests se **omiten** salvo que exista la variable de entorno `DC_RUN_PERFORMANCE=1`, así la CI actual, que ejecuta `tests/Integration` sin filtro, no los corre) |
| Arquitectura | `Authorization.Domain` sin EF Core ni ASP.NET Core; Authorization solo usa `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`; Identity y Storage solo usan `Authorization.Contracts`; las implementaciones de `IIdentityQueries` e `IStorageQueries` no dependen de fachadas de Authorization | `tests/Architecture.Tests` |
| E2E | Pantallas de grupos y asignaciones (0095). El diálogo de compartir y la explicación de permisos son de E5 | `tests/E2E` (Playwright) |

- **Implementado en el issue 0094**: `AuthorizeManyAsync` real (`AuthorizationService` + `AccessFactsReader.ReadPwaFactsManyAsync`): `IStorageQueries.GetNodeLocationsManyAsync` y `GetAncestorIdsManyAsync` (una sola orden cada una), un único snapshot de grupos y ACL sobre la unión de los caminos, y la segunda lectura de ancestros en lote; los Nodos cuyo camino cambió se repiten (`AncestorRecheckAttempts`). Devuelve una decisión por id (los ids se deduplican), cachea cada decisión en la caché de petición y reaudita el acceso del admin como `AuthorizeAsync`. Test de rendimiento `AuthorizationPerformanceTests` (`Category=Performance`, omitido salvo `DC_RUN_PERFORMANCE=1`; cuenta las órdenes con un `ActivityListener` sobre la fuente «Npgsql», solo las del flujo asíncrono de la evaluación): 100 000 Nodos, profundidad 128, 10 000 ACEs, 50 grupos (usuario en 25), carga con COPY binario (~71 s, `session_replication_role=replica` solo en la conexión de carga). Medición en Intel Xeon @ 2.30 GHz, 4 núcleos, PostgreSQL en Testcontainers, sin caché: `AuthorizeAsync` (10 000 llamadas) p50 5,7 / p95 7,7-7,9 / p99 8,9-9,1 ms, como máximo 6 órdenes por evaluación (location, ancestros antes, `SET TRANSACTION READ ONLY`, grupos, tramo de ACL y ancestros después); `AuthorizeManyAsync` de 500 hijos a profundidad 120 (30 llamadas) p50 53-56 / p95 75-99 / p99 107-113 ms (dos ejecuciones, con la comprobación de que el lote decide como las evaluaciones individuales; el p95 tiene margen escaso y varía entre ejecuciones), como máximo 6 órdenes. Se cumplen los objetivos de Q56 sin caché global. Hallazgo: con el plan por defecto la lectura de ancestros en lote tardaba ~90 ms, de los cuales ~70 eran compilación JIT de PostgreSQL; la orden lleva `SET LOCAL jit = off` y calcula el array por Nodo con una subconsulta correlacionada.

## 12. Cambios en otros módulos

### 12.1 Identity (issues 0080 y 0088)
- `UserManagementPolicy` añade la condición «asignado» con `IAdministrationScope.CanManageUserAsync`, sin cambiar los contratos REST (Q19). Las reglas de rol de E1 siguen igual.
- `ListUsers` para un `admin` devuelve solo sus usuarios asignados. `ListDevices`, `ListTokens`, `RevokeDevice` y `RevokeToken` sobre usuarios ajenos, igual.
- `IssueToken` llama a `ITokenScopeValidator` (§7.8).
- `Identity.Application` pasa a referenciar `Authorization.Contracts` (test de arquitectura).
- **Implementado en el issue 0080**: `UserManagementPolicy.Evaluate` gana el parámetro `targetAssigned` (por defecto `true`) y la operación `View` (el propio usuario puede verse). Los casos de uso de Identity (`ReissueActivationInvitation`, `IssuePasswordReset`, `UnlockUser`, `GetUser`, `UpdateUserProfile`, `DeactivateUser`, `ReactivateUser`, `ListDevices`, `RenameDevice`, `RevokeDevice`, `ListTokens`, `RevokeToken`) reciben `IAdministrationScope` y, solo para un `admin` que actúa sobre otro usuario, pasan `CanManageUserAsync` a la política; sin asignación es `403 user_not_manageable` y `identity.access.denied` (`Denied`). `ListUsers` filtra por `GetScopeAsync(admin).UserIds`; el superadmin no consulta el ámbito. No hay códigos de error ni contratos REST nuevos.
- **Implementado en el issue 0082**: `SpaceUseCases.ChangeOwnerAsync` sustituye la política por rol por el ámbito (`StorageAdministrationGate`). Orden: Espacio (`404`), rol y Sesión interactiva, Espacio en el ámbito (`403 space_not_manageable`/`interactive_session_required`) y, solo para un admin, el destino: él mismo `cannot_take_ownership`, un usuario asignado `owner_change_requires_superadmin` y cualquier otro (inexistente, desactivado sin asignar o vacío) `user_not_manageable`, de modo que no se enumeran usuarios. Cada denegación se audita como `storage.access.denied` con `operation = owner` contra el Espacio. Después, `space_deleting`, `personal_space_owner_fixed`, las comprobaciones de E2 del destino (`invalid_owner`, `owner_not_found`, `owner_not_active`) y una escritura condicional: bajo `FOR NO KEY UPDATE` el propietario debe seguir siendo el leído; si no, `409 space_owner_changed` sin auditoría ni evento. El superadmin puede nombrarse. El efecto sobre la autorización es inmediato sin reacción a `SpaceOwnerChanged`: el propietario se lee en cada evaluación (inmune al deny) y los admins del propietario anterior pierden el Espacio por Q53.
- **Implementado en el issue 0083**: `GroupService` (`CreateGroup`, `RenameGroup`, `DeleteGroup`, `ListGroups`, `GetGroup`, `AddGroupMember`, `RemoveGroupMember`) y `GroupEndpoints` (`/api/admin/groups`, `/{id}`, `/{id}/members/{userId}`). Solo `superadmin` y `admin` operan (otro rol: `403 insufficient_role`); un admin gestiona los grupos con `ManagedByAdminUserId` propio y un grupo que crea queda a su nombre (nombrar a otro gestor: `403 group_not_manageable`). Orden de comprobaciones al añadir: rol, `cannot_add_self`, grupo (`404`/`403`), ámbito del usuario (solo admin, `403 user_not_manageable`), existencia (`404 user_not_found`) y estado (`409 user_not_active`). Quitar un miembro no exige ámbito sobre el usuario y no se puede quitar a uno mismo (`403 cannot_remove_self`). Altas y bajas de miembro son idempotentes (`204`); solo la que cambia algo se audita y publica. Toda mutación bloquea la fila del grupo (`LockForUpdateAsync`), confirma y después audita, publica y llama a `Clear()` de la caché de petición. `DELETE` de un grupo con ACE exige `{confirm:true}` (`409 confirmation_required` con `aceCount`). Cada `403` genera `authorization.access.denied`. `GroupQuery` gana `NameContains` (filtro `?q=` sobre el nombre normalizado) y se añaden los eventos `GroupMembershipChanged(GroupId, UserId, Added)` y `GroupDeleted(GroupId)`. Un cursor mal formado es `400 invalid_cursor`.
- **Asignación automática (Q52)**: `Authorization.Application/Assignments/UserCreatedHandler` (`IIdentityEventHandler<UserCreated>`) crea la `AdminAssignment` con origen `created_by_admin` cuando el creador es un `admin` y el nuevo usuario tiene rol `user`; es idempotente, audita `authorization.admin_assignment.created` (principal = el admin, `Details.data.origin = created_by_admin`) y publica `AdminAssignmentChanged`.

- **Implementado en el issue 0084**: `AclService` (`Authorization.Application/Acl`: `ListAclTemplates`, `GetNodeAclAsync`, `SetAceAsync`, `RemoveAceAsync`) y `AclEndpoints` (§10.1, todas las rutas con `RequireInteractiveSession`; un Token recibe `403 interactive_session_required`). Los códigos viajan como constantes `AclErrors` y el resultado como `AclResult<T>` (con `excessActions` en `share_exceeds_own_permissions`). Orden: validación de la petición (`invalid_action`, `empty_ace`, `conflicting_flags`, `invalid_principal_type`), Nodo, permiso (`share`, o `share`/`admin` para leer), estado (`node_in_trash`, `space_deleting`), principal (`principal_not_found`, `principal_not_active`), `ace_affects_self` (el propio usuario o un grupo del que es miembro; excepción Q60: el propietario del Espacio con los grupos a los que pertenece, en su Espacio) y compartición limitada (§7.1 paso 3: Allow ∪ Deny de la ACE nueva y de la que sustituye o quita ⊆ permisos efectivos del actor). Una pasada sin bloqueos decide los rechazos; la mutación repite las comprobaciones dentro de la transacción SERIALIZABLE tras `LockForKeyShareAsync` del grupo (puerto nuevo en `IGroupRepository`, `404 principal_not_found` si no existe) y `LockForUpdateAsync` de la ACL. Después de confirmar: `Clear()` de la caché, auditoría `authorization.ace.set`/`ace.removed` (`Details` con `allowBefore`, `denyBefore`, `allowAfter`, `denyAfter`), `authorization.superadmin.access` (con `operation`) si el superadmin actúa en un Espacio ajeno y el evento nuevo `AceChanged(NodeId, SpaceId, PrincipalType, PrincipalId, Removed)`. Cada `403` de permiso genera `authorization.access.denied` con `Details.operation` (`get_acl`, `set_ace`, `remove_ace`) y `Details.reason`. `inherited` aplica §7.7: un ancestro que el actor no puede leer conserva sus entradas pero con `nodeId` y `name` nulos; `inheritanceStopsAt` solo se muestra si es legible. `If-Match` y el `412 acl_version_mismatch` se implementaron en 0097 (abajo); el endpoint de herencia es 0085.
- **Implementado en el issue 0097** (concurrencia de la edición de la ACL): El limitador en proceso `AclMutationLimiter` (singleton) toma un hueco de `Authorization:MaxConcurrentAclMutations` antes de abrir la transacción y lo libera al terminar; si la espera supera `Authorization:AclMutationQueueTimeout` responde `503 authorization_busy` con `Retry-After`. `SetAceAsync`, `RemoveAceAsync` y `SetInheritanceAsync` aceptan `long? ifMatch` (las firmas antiguas delegan con `null`). `AclEndpoints` lee `If-Match` (comillas y `W/` se quitan; `*` o ausente = sin condición; ilegible = `-1`, que nunca coincide, o sea `412`) y `StatusOf` mapea `acl_version_mismatch` a `412`. La comparación con `Version` se hace dentro de la transacción, con la fila `NodeAcl` bloqueada y **después** de las comprobaciones de permiso (un actor sin permiso recibe `403` aunque el `If-Match` esté obsoleto). La doble lectura (`ReadPathAsync`/`EnsurePathUnchangedAsync`: `GetAncestorIdsAsync` y propietario de `GetNodeLocationAsync`) se toma antes de las comprobaciones y se repite justo antes del commit; si difiere, se deshace y se repite el intento (`AncestorRecheckAttempts` intentos en total), y al agotarse lanza `AuthorizationBusyException` (`503 authorization_busy`). `NodeAclRepository.SaveAsync` convierte la violación de FK `23503` al insertar una ACE de grupo en `principal_not_found` (última barrera si el grupo se borra entre la comprobación y el insert). `IGroupRepository.BumpAclVersionsAsync` bloquea (`FOR UPDATE`, por `NodeId`) las `NodeAcl` con ACEs del grupo y sube su `Version`; `DeleteGroupAsync` lo llama entre el bloqueo del grupo y el borrado en cascada. Para forzar los entrelazados en las pruebas existe el puerto `IAclMutationHook` (`InsideTransaction` al empezar la transacción, `BeforeCommit` tras guardar y antes de la doble lectura; `NoAclMutationHook` por defecto, como `IStorageLockHook`).
- **Implementado en el issue 0087**: `DirectoryService` (`Authorization.Application/Directory`: `SearchPrincipalsAsync`, `ListSharedWithMeAsync`) y `DirectoryEndpoints`, ambas rutas con `RequireInteractiveSession` (Token: `403 interactive_session_required`). El directorio (Q59) devuelve usuarios activos (coincidencia por subcadena, sin distinguir mayúsculas, sobre nombre y nombre visible; `IIdentityQueries.ListUsersAsync` con `Status=Active`, filtrado en memoria sobre los 500 primeros por nombre) y grupos (`GroupQuery.NameContains`), usuarios primero y 50 como máximo; `type` distinto de `user`/`group` da `400 invalid_principal_type`. «Compartido conmigo» pagina con `ListSharedWithAsync` (cursor = `NodeId`; `400 invalid_cursor`; `limit` acotado por `SharedWithMePageMaxSize`) y, para cada candidato, evalúa el permiso efectivo con los mismos hechos que `AuthorizationService`: descarta Nodos en la papelera, Espacios propios y cualquier Nodo cuyo `read` efectivo no venga de una ACE (deny individual, corte de herencia). Como se filtra después de paginar, una página puede traer menos elementos que `limit` con `nextCursor` presente. `via` es la ACE individual si concede `read`; si no, el primer grupo que lo concede. `kind` es `folder`, `file` o `deviceroot`; `actions` son todas las efectivas.

### 12.2 Storage (issues 0081 y 0082)
- `StorageAdministrationPolicy` (storage.md §5.1) pasa de «`admin` sobre Espacios y usuarios cuyo propietario tiene rol `user`» a `IAdministrationScope`: `CanAdministerSpaceAsync` para cuota, propietario y eliminación del Espacio; `CanManageUserAsync` para la cuota de usuario; `CreateSpace` exige que el propietario sea el propio admin (un Espacio nuevo y vacío no da acceso a datos ajenos) o un usuario asignado.
- `ReassignUserSpaces` (0069), coherente con `ChangeSpaceOwner`: para un admin exige `CanManageUserAsync` sobre el origen **y** `CanAdministerSpaceAsync` sobre **cada** Espacio que se reasigna (`403 space_not_manageable`); el destino nunca es el propio admin (`403 cannot_take_ownership`) y, si es un usuario que tiene asignado, `403 owner_change_requires_superadmin` (revisión del PR #8); si no lo tiene asignado, `403 user_not_manageable`. El Espacio personal solo lo reasigna o lo elimina (0068) el superadmin ([Q67](../research/05-preguntas-resueltas.md#q67), resuelta). En la práctica, la reasignación la hace siempre el superadmin. Escritura condicional sobre el propietario leído (`409 space_owner_changed`, §7.6).
- `ChangeSpaceOwner` (0082): un admin no puede nombrarse propietario (`403 cannot_take_ownership`) ni nombrar a un usuario que tiene asignado (`403 owner_change_requires_superadmin`), §7.6. `CreateSpace` no es un cambio de propietario: un admin puede crear un Espacio del que él mismo sea propietario. `DeleteSpace` de un Espacio `Personal` es solo del superadmin (Q67).
- `SpaceCreated` añade `CreatedByUserId` (aditivo).
- Ninguna llamada a `IAuthorizationService` cambia. Se añade la traducción de `AuthorizationBusyException` en el manejador de errores de la API y en el envoltorio de `IStorageIngestion` (→ `Busy`), §3.2.

### 12.3 Audit (issues 0089, 0090 y 0098)
Columnas, agregación, retención y consulta de §8.3–§8.5. `IAuditLog` mantiene su firma; `AuditRecord.SpaceId` es aditivo. 0089 (hecho): columnas, migración, agregación y las ventanas `Audit:DenialAggregationWindow` y `Audit:PrivilegedAccessAggregationWindow` (`AuditAggregationOptions`, validadas al arrancar aunque no haya base de datos). `Audit.Application` referencia `Storage.Contracts` (solo `IStorageQueries`). Una consecuencia asumida: las denegaciones repetidas sobre el mismo Nodo se cuentan sumando `RepeatCount`, no contando filas.

- **Implementado en el issue 0090**: consulta con alcance por rol (§8.4 y §10.4): `QueryAudit`, `IAuditQueries`/`EfAuditQueries`, `AuditEndpoints` y los ajustes `Audit:PageMaxSize` y `Audit:QueryMaxRangeDays` en `AuditAggregationOptions`. Sin migración ni índice nuevos.

- **Implementado en el issue 0096**: cobertura de auditoría de Authorization (`tests/Integration/Authorization/AuthorizationAuditCoverageTests.cs` y `tests/Architecture.Tests/AuthorizationAuditCoverageTests.cs`). Las rutas se descubren del Host y se comparan con la lista de §10.1 a §10.4 (canario); cada mutación escribe su acción del catálogo (§8.2); cada 403 propio escribe `authorization.access.denied` (3 llamadas en la ventana, con reloj parado, agregan `RepeatCount` 3); el riesgo aceptado de E2 (Q37) queda cerrado (un admin sin asignación recibe `403 node_action_denied` en los endpoints de Nodo de Storage; con asignación, `authorization.admin.access` agregado por Nodo); las lecturas normales no se auditan y ninguna entrada lleva secretos. Sin cambios de código de producción.

## 13. Dependencias abiertas

| Pregunta | Efecto en E3 |
|---|---|
| [Q25](../research/05-preguntas-resueltas.md#q25) / [Q26](../research/05-preguntas-resueltas.md#q26) | Acciones sensibles denegadas a Tokens y `OAuthClient`; con qué principal se ejecuta una acción aprobada lo decide E8 |
| [Q38](../research/05-preguntas-resueltas.md#q38) | Resuelta: mover entre Espacios se permitirá y se especifica en E5 (las ACE propias viajan con el subárbol); E5 tendrá que actualizar `NodeAcl.SpaceId` del subárbol movido |
| [Q43](../research/05-preguntas-resueltas.md#q43) | Resuelta: auditoría por Versión; la retención acota el volumen y el resumen por Ejecución solo llegará en E4 si las mediciones lo exigen |
| [Q49](../research/05-preguntas-resueltas.md#q49) | Resuelta: la Sesión `Device` no ejerce acciones sensibles, tampoco en su `DeviceRoot` (regla firme, 0078) |
| [Q50](../research/05-preguntas-resueltas.md#q50)–[Q63](../research/05-preguntas-resueltas.md#q63) | Resueltas por el usuario (2026-11-04). Las reglas de modelo están en [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md). Q53 cambia lo especificado: la asignación de un usuario da acceso dinámico a sus Espacios (§5.1, §7.5) |
| [Q67](../research/05-preguntas-resueltas.md#q67) | Resuelta: eliminar o reasignar el Espacio personal de un usuario desactivado lo hace solo el superadmin (§7.5, §12.2) |
| [Q68](../research/05-preguntas-resueltas.md#q68) | Resuelta: nadie se quita a sí mismo de un grupo (`403 cannot_remove_self`), superadmin incluido (§7.4) |
| [Q70](../research/05-preguntas-resueltas.md#q70) | Resuelta ([ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)): la base `Superadmin` solo vale en Sesiones `Pwa`; los Tokens, Sesiones `OAuthClient` y Dispositivos del superadmin se evalúan con la propiedad, la ACL y sus scopes (§5.1 paso 4, tabla A y tabla B; issues 0075, 0077, 0078 y 0092) |
| [Q38](../research/05-preguntas-resueltas.md#q38), [Q55](../research/05-preguntas-resueltas.md#q55) | Aplicadas en E5 (§14) |
| [Q86](../research/05-preguntas-resueltas.md#q86), [Q87](../research/05-preguntas-resueltas.md#q87), [Q90](../research/05-preguntas-resueltas.md#q90) | Resueltas (2026-11-07): regla anti-blanqueo confirmada; `delete` sobre el origen al mover entre Espacios; `404` sin `read` confirmado (§14.2 y §14.2 bis) |

## 14. Ampliaciones de E5

> **Ampliado por E5** (issues [0139](../../issues/05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md), [0144](../../issues/05-pwa/0144-mantener-la-acl-coherente-al-mover-entre-espacios.md), [0162](../../issues/05-pwa/0162-compartir-y-explicar-permisos-desde-la-pwa.md) y [0166](../../issues/05-pwa/0166-consultar-la-auditoria-desde-la-pwa.md)). Sin cambios en `IAuthorizationService` ni en el algoritmo de §5.1.

### 14.1 Filtrado de listados (Q55)
Storage filtra los hijos, la búsqueda, el ZIP y las migas con `IAuthorizationQueries.AuthorizeManyAsync` (0094) y con la base de la decisión sobre la carpeta (`Allowed.Basis`) para el atajo de [storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55). La enumeración de §5.3 deja de ser una consecuencia aceptada: lo que no se puede leer no aparece por su nombre.

### 14.2 Movimiento entre Espacios (Q38)
- **Acciones**: mover entre Espacios exige `move` **y `delete`** sobre el Nodo y `write` sobre el destino (decisión del usuario en [Q87](../research/05-preguntas-resueltas.md#q87), resuelta, 2026-11-07); dentro de un Espacio sigue la regla de §5.3 (`move` y `write`, Q54). Storage pide las dos decisiones con `IAuthorizationService` sin cambios en su contrato.
- **Base de la decisión**: Storage usa `Allowed.Basis` de las decisiones de `move` y de `delete` para la regla anti-blanqueo (storage.md §12.1, regla 3; [Q86](../research/05-preguntas-resueltas.md#q86), resuelta: confirmada la regla del mismo propietario actual, comprobada otra vez bajo el bloqueo).
- **`NodeAcl.SpaceId`** (desnormalizado en 0076): el manejador de `NodeMoved` con `OldSpaceId ≠ NewSpaceId` actualiza el `SpaceId` de las filas `NodeAcl` del subárbol, que obtiene por páginas con `IStorageQueries.ListSubtreeNodeIdsAsync` (aditivo, storage.md §12.8). Es idempotente; si el evento se pierde (Q36, sin outbox), `ReconcileAcl` (§7.9) compara `NodeAcl.SpaceId` con `IStorageQueries.GetNodeLocationAsync` y lo corrige.
- **Limpieza al eliminar un Espacio** (0091): mientras `NodeAcl.SpaceId` pueda estar desfasado, la limpieza por `SpaceDeleted` borra solo las filas cuyo Nodo ya no existe o sigue en ese Espacio según `GetNodeLocationAsync` (comprobación por lotes), nunca por el `SpaceId` desnormalizado a secas. Así no se pierde una ACE (y menos una con `deny`) de un subárbol que acaba de salir del Espacio eliminado **(decisión local)**.
- **Implementado en el issue 0144**: `NodeMovedHandler` no hace nada si `OldSpaceId = NewSpaceId`; si no, recorre `ListSubtreeNodeIdsAsync` por páginas de 500, pide `GetNodeLocationsManyAsync` y escribe en una transacción por página el Espacio **actual** de cada Nodo (no el `NewSpaceId` del evento, que puede llegar tarde), y limpia la caché si cambió alguna fila. `INodeAclRepository` cambia `DeleteBySpaceAsync` por `ListNodeIdsBySpacePageAsync`, `DeleteByNodesInSpaceAsync` (borra solo las filas que aún tienen ese `SpaceId`) y `SetSpaceAsync` (bloquea en orden de `NodeId`, §7.10; no toca `Version`). `SpaceDeletedHandler` trata primero las ACL y después las asignaciones; si la lectura de ubicaciones falla, no borra nada.
- **Consistencia de la lectura** (§5.4): la ubicación se lee después de `path₁` y la igualdad de `path₂`, que incluye el Nodo raíz, garantiza que el Nodo sigue en el mismo Espacio.
- **Concurrencia**: Authorization no toma bloqueos de Storage (§7.10). Un `SetAce` concurrente con un movimiento entre Espacios ya lo cubre la doble lectura de §7.1 (paso 4): si el camino cambió, se repite con el nuevo.

### 14.2 bis Regla del `404` en las rutas de Authorization (revisión del PR #12, N4)
- `GET /api/nodes/{id}/permissions/mine` sin ningún permiso sobre el Nodo responde `404 node_not_found` en lugar de la lista vacía de §7.7, para no distinguir «existe sin acceso» de «no existe» ([Q90](../research/05-preguntas-resueltas.md#q90)).
- `GET /api/nodes/{id}/acl`, `PUT`/`DELETE …/acl/entries/…`, `PUT …/acl/inheritance` y `GET …/permissions`: sin `read` sobre el Nodo, `404 node_not_found`; con `read` y sin `share` ni `admin`, `403 node_action_denied` como hasta ahora.
- Lo aplica el traductor común de denegaciones de `DeviceCloud.Api` (issue 0139); el contrato de `IAuthorizationService` no cambia.

### 14.3 Auditoría
- `storage.node.moved` (Espacio de origen) y `storage.node.moved_in` (Espacio de destino) hacen que el movimiento entre Espacios lo vean en la consulta (§8.4) los admins de los dos Espacios.
- El visor de la PWA (0166) usa `GET /api/admin/audit` sin cambios.
- `Audit:RetentionDays` **no** pasa a Settings: sigue siendo solo de configuración, con reinicio (decisión del usuario D1, 2026-11-07, revisión del PR #12; [settings.md §2](settings.md#2-catálogo-de-ajustes)).

## 15. Ampliaciones de E6

> **Revisado en E6** (2026-11-09): el **algoritmo** de §5 no cambia. Esta sección registra el análisis que pedía la decisión del usuario sobre la restauración desde el agente ([ADR-0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)) y un **cambio de contrato de las rutas REST** que decidió el usuario en la revisión del PR #14 (U1): las rutas de Authorization sobre Nodos se cierran a las Sesiones `Device`.

- **Qué permite hoy una Sesión `Device`** (§5.1): paso 3.1, nunca `share`, `admin` ni `token.issue` (Q49); paso 3.3, solo Nodos del subárbol de sus `DeviceRoot` (`ListDeviceRootIdsAsync`, en todos los Espacios) o de las raíces de `IDeviceReachContributor`, que **sigue sin implementaciones**; después se evalúa como su usuario (propiedad y ACL), sin las bases `Superadmin` ni `AdminAssignment` (ADR-0025). `read` e `history` no son sensibles: un Dispositivo ya puede leer y descargar cualquier Versión de sus `DeviceRoot` si su usuario puede. Es exactamente el alcance que pidió el usuario para `restore`; una credencial robada no alcanza el resto de Espacios.
- **Qué añade E6** (fuera de Authorization): los endpoints de restauración de Backup comprueban **además** que el Nodo está bajo un `DeviceRoot` activo del propio Dispositivo antes de autorizar ([backup.md §15.4](backup.md#154-restauración-desde-el-agente)), para que el límite de `restore` no dependa de que `IDeviceReachContributor` siga vacío.
- **Qué cambia (decisión del usuario U1, 2026-11-09, revisión del PR #14)**: la API REST de Nodos y Storage se **cierra** a las Sesiones `Device`. Un Dispositivo solo puede usar el protocolo de backup (E4) y el de restauración (E6), más `/connect/token`, `/connect/revoke`, `POST /api/devices/me/unlink` y el catálogo de versiones del agente. En Authorization afecta a `/api/nodes/{id}/acl`, `…/permissions` y `…/permissions/mine` (§10): una Sesión `Device` recibe `403 session_kind_not_allowed` antes de resolver el Nodo (no revela si existe, coherente con Q90), auditado como `authorization.access.denied` (agregado). Lo implementa el issue [0217](../../issues/06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md); las rutas de Storage están en [storage.md §13.1](storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1).
- **Qué no cambia**: `IAuthorizationService` sigue evaluando una Sesión `Device` como hasta ahora (pasos 3.1 y 3.3), porque las fachadas que llaman Backup, Ingest y Storage con el principal del Dispositivo (alta de Versiones, papelera de `propagate`, lecturas de la restauración) lo necesitan. Los escenarios de 0078 y 0092 sobre el servicio siguen igual. Con U1, lo que garantiza ADR-0032 es que una credencial robada solo sube backups por el protocolo y lee sus `DeviceRoot`.
- **Si una épica futura implementa `IDeviceReachContributor`** (por ejemplo, destinos fuera de los `DeviceRoot`), tendrá que decidir si la restauración del agente se amplía también; con E6 no se amplía.
- **Ampliación de E9** (decisión del usuario U3, 2026-11-14, revisión del PR #20; [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)): la lista de rutas que admite una Sesión `Device` gana las dos del *feed* de avisos del canal Android de su Dispositivo (`GET /api/notifications/device-feed` y `POST /api/notifications/device-feed/ack`, [notifications.md §9](notifications.md#9-canal-android)). No pasan por `IAuthorizationService` (no hay Nodos): el caso de uso solo devuelve las entregas del canal ligado al `dc_device` de la Sesión. Las demás rutas de Notifications responden a una Sesión `Device` con `403 session_kind_not_allowed`, como las de Storage y Authorization. La prueba de tabla de rutas de 0217 la amplía 0334.

### 15.1 Error por tipo de Sesión (D2)

Decisión del usuario D2 de la [auditoría de coherencia del 2026-11-24](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones) ([Q136](../research/05-preguntas-resueltas.md#q136)), regla única para todos los módulos:

| Quién llama | A qué ruta | Respuesta |
|---|---|---|
| Sesión `Device` | Cualquier ruta que no admite Sesiones `Device`: las que exigen Sesión `Pwa` (política `InteractiveSession`), la API REST de Nodos y Storage (U1 de E6, issue 0217) y las que solo admiten credenciales de IA | `403 session_kind_not_allowed` |
| Token (`dc_ak_`, `dc_ai_`) o Sesión `OAuthClient` | Ruta que exige Sesión `Pwa` | `403 interactive_session_required` |
| Sesión `Pwa` | Ruta que solo admite credenciales de IA (`RequestApproval`, [approvals.md §6](approvals.md)) | `403 interactive_session_not_allowed` (decisión del usuario: se conserva para este caso) |
| Sesión `Pwa`, Token u `OAuthClient` | Ruta que solo admite Sesiones `Device` (protocolo de backup, restauración y export del agente, *feed* de Android) | `403 device_session_required` (sin cambios) |

- La aplica la política `InteractiveSession` de E1 (issue 0023, [identity.md §5](identity.md)), así que todas las rutas que la usan quedan alineadas sin tocar cada caso de uso. Los casos de uso que lo vuelven a comprobar (defensa en profundidad) devuelven el mismo código.
- La lista de rutas que **sí** admiten una Sesión `Device` no cambia: protocolo de backup y restauración (E4 y E6), `/connect/token`, `/connect/revoke`, `POST /api/devices/me/unlink`, catálogo de versiones, *feed* de avisos de Android (ADR-0039) y export en el PC (ADR-0041).
- Los escenarios de E1, E4, E5, E6, E8 y E10 que esperaban `interactive_session_required` para una Sesión `Device` se corrigieron en el PR 2 de la auditoría (0023, 0025, 0028, 0029, 0039, 0109, 0121, 0131, 0133, 0135, 0146, 0179, 0217, 0271, 0303 y 0358).

## 16. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issues [0262](../../issues/08-mcp/0262-aplicar-el-alcance-de-la-concesion-en-authorization.md), [0267](../../issues/08-mcp/0267-auditar-toda-llamada-mcp-con-el-contexto-de-auditoria.md) y [0287](../../issues/08-mcp/0287-pedir-cambios-de-acl-por-aprobacion.md)). `IAuthorizationService` no cambia de firma. Cambia el paso 3.2 de §5.1 para las Sesiones `OAuthClient` (decisión del usuario sobre [Q25](../research/05-preguntas-resueltas.md#q25), [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)) y se resuelve con qué principal se ejecuta una acción aprobada ([Q26](../research/05-preguntas-resueltas.md#q26), [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md)).

### 16.1 Alcance de las Sesiones `OAuthClient`
- **Paso 3.2 ampliado**: se aplica a un **Token** y a una **Sesión `OAuthClient`**. Para la Sesión, `ScopeNodeIds` y `ScopeActions` son los de su concesión, que llegan en `CurrentPrincipal.Scope` ([identity.md §15.4](identity.md#154-principal-de-una-credencial-de-ia)). Si `a ∉ ScopeActions` o `n` no está en el subárbol de algún `ScopeNodeIds` → `Denied(OutOfClientGrant)` (valor nuevo de `DenialReason`, aditivo).
- Una Sesión `OAuthClient` con `Scope = null` (no debería existir: Identity no la construye) → `Denied(OutOfClientGrant)` para todo Nodo: **falla cerrada** **(decisión local)**.
- El paso 3.1 (acciones sensibles) no cambia y se evalúa antes. Superados los filtros, la Sesión se evalúa como su usuario sin las bases `Superadmin` ni `AdminAssignment` (ADR-0023, ADR-0025), como hasta ahora.
- Tabla A de §5.2, filas nuevas:

  | Principal | `SessionKind` | `a` sensible | Alcance | Resultado |
  |---|---|---|---|---|
  | Usuario | `OAuthClient` | no, `a ∉ ScopeActions` de la concesión | - | `Denied(OutOfClientGrant)` |
  | Usuario | `OAuthClient` | no, `a ∈ ScopeActions` | `n` fuera de `ScopeNodeIds` | `Denied(OutOfClientGrant)` |
  | Usuario | `OAuthClient` | no, `a ∈ ScopeActions` | `n` dentro | Evaluar |
  | Usuario | `OAuthClient` sin concesión | cualquiera | - | `Denied(OutOfClientGrant)` |

  Sustituyen a la fila «Usuario · `OAuthClient` · no · - · Evaluar».
- `IAuthorizationQueries` (`AuthorizeManyAsync`, `GetEffectiveActionsAsync`) aplica el mismo filtro. El atajo de los listados de E5 ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)) sigue valiendo: la carpeta ya pasó el filtro y el alcance es un subárbol.
- Los llamantes traducen `OutOfClientGrant` como cualquier `Denied`: `403 node_action_denied`, o `404` sin `read` (Q90).
- La validación del alcance al consentir usa `ITokenScopeValidator` sin cambios (`token.issue` sobre cada Nodo, Q24).

### 16.2 Principal de una acción aprobada (Q26)
- Decisión del usuario (2026-11-11): la acción aprobada se ejecuta con el `CurrentPrincipal` del **aprobador** en su Sesión `Pwa`, que es siempre el dueño de la credencial de IA que la pidió. Authorization **no** necesita un principal nuevo ni una excepción al paso 3.1: el aprobador es un usuario en Sesión `Pwa` y se evalúa como tal (con sus bases, auditadas).
- Approvals comprueba además, con el principal **actual** de la credencial de IA (`GetAiCredentialPrincipalAsync`), que cada Nodo objetivo sigue en su alcance y le es legible (`read`), al pedir y al aprobar ([approvals.md §6.2](approvals.md#62-aprobar)).
- **`set_acl` por aprobación** (0287): la operación `authorization.set_ace` / `authorization.remove_ace` llama a `SetAce` / `RemoveAce` con el aprobador; aplican el `share` limitado y la regla de ACEs propias (ADR-0023, reglas 5 y 6). El principal de la ACE (`{type, name}`) se resuelve con el directorio en `DescribeAsync` y `ExecuteAsync` (aprobador), nunca en `PrepareAsync` (IA), para no revelar a la IA si un usuario o un grupo existen **(decisión local)**. La marca «sin herencia» no se expone a la IA.
- **Parámetros** (0287): `{nodeId, principal:{type: user|group, name}, allow?, deny?}`; `authorization.remove_ace` no admite `allow` ni `deny` (`invalid_request`). Ambas son `ApprovalOnly` y sensibles (piden la contraseña). Pedirlas solo exige que la credencial lea la carpeta (`node_not_found` si no). Una acción repetida en una lista es `invalid_action`; el resto de reglas usan los códigos de `SetAce`. `set_ace` sustituye la ACE entera.
- **Huella y ejecución** (0287): huella `(nodeId, versión de la ACL)`; la versión viaja como `If-Match` al caso de uso y `acl_version_mismatch` se informa como `approval_target_changed`. Un nombre que no existe se ejecuta con un id de nadie, para que las comprobaciones sobre la carpeta y el aprobador respondan igual exista o no. El resultado público es solo `{nodeId}`. La vista enseña la ACE actual únicamente a quien tiene `share` sobre la carpeta; avisa si se le quita acceso o una denegación y, al quitar la ACE, de que pasarán a valer los permisos heredados. El destino lleva la `path` completa (con `…` donde el aprobador no puede leer) y los miembros de un grupo van en `details`. Un fichero se rechaza al pedir con `not_a_folder`. `principal_not_found`, `principal_not_active`, `ace_affects_self`, `share_exceeds_own_permissions`, `ace_not_found` y `acl_too_large` dependen del principal y son solo para el aprobador: el resultado público dice `execution_failed`.
- Confirmado el commit, `SetAce` y `RemoveAce` escriben auditoría y publican `AceChanged` aunque la petición se cancele.

### 16.3 Contexto de auditoría
- Interfaz nueva en `Audit.Contracts` (aditiva): `IAuditContext` (una sola instancia sobre `AsyncLocal`, no *scoped*: los valores fluyen con la llamada asíncrona que los puso y lo llamado desde ella) con `Set(string key, string value)` y `Remove(string key)` para un conjunto cerrado de claves: `client`, `mcpCallId`, `approvalId`, `approvalOperation`, `requesterKind`, `requesterId`. El adaptador de `IAuditLog` copia esas claves a `Details` de **toda** entrada escrita en el mismo flujo asíncrono, sin pisar las que ya trae el registro **(decisión local)**.
- Lo rellenan el adaptador MCP (cada llamada) y Approvals (la ejecución de una solicitud). Así `storage.node.trashed`, `authorization.ace.set` o `backup.job.created` llevan el `approvalId` y el cliente sin que cada módulo lo pase a mano.
- `authorization.admin.access` y `storage.superadmin.access` de una ejecución aprobada llevan también el `approvalId` (siguen agregándose por su clave de §8.3, que no cambia).
- La consulta de §8.4 admite el filtro `approvalId` (sobre `Details`, con un índice de expresión) **(decisión local)**.

### 16.4 Auditoría
- Acciones nuevas de otros módulos visibles en la consulta: `mcp.*` ([mcp.md §9](mcp.md#9-auditoría)) y `approvals.*` ([approvals.md §9.2](approvals.md#92-catálogo-de-auditoría-approvalsauditactions)). Se agregan (§8.3) `mcp.access.denied`, `mcp.rate_limited`, `approvals.access.denied` y `approvals.superadmin.access` (revisión del PR #18, N17); `mcp.tool.called` **no** se agrega (una entrada por llamada, decisión de ADR-0009).
- El alcance del admin en la consulta (§8.4) no cambia: ve las entradas MCP de sus Espacios asignados y de sus usuarios asignados.

### 16.5 Lectores nuevos de un destino (U5)
Decisión del usuario U5 (2026-11-11, revisión del PR #18): `move_node` desde una IA pide confirmación si el destino es más compartido que el origen ([mcp.md §5.6](mcp.md#56-destino-más-compartido-u5)). Consulta nueva en `IAuthorizationQueries` (aditiva):

```csharp
// Usuarios que tendrían read sobre el Nodo en destParentId y no lo tienen hoy en su sitio. Sin efectos.
Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct);
// NewReadersResult(IReadOnlyList<NewReader> NewReaders, bool Truncated)   NewReader(Guid UserId, string UserName, string DisplayName)   // Truncated → tratar como «hay lectores nuevos»
```

- **Candidatos**: usuarios con una ACE propia, o miembros de un grupo con una ACE, que incluya `read` en `allow` en algún Nodo de la cadena de herencia de `destParentId` (hasta la raíz o el primer corte de herencia, incluido), activos. Se excluyen el propietario del Espacio, los admins asignados y los superadmins: el movimiento es dentro del mismo Espacio (Q110), así que su acceso no cambia **(decisión local)**.
- **Decisión exacta por candidato**: `read` efectivo como ese usuario en Sesión `Pwa` (el algoritmo de §5.1, con los `deny` y los cortes) sobre `destParentId` y sobre el Nodo en su posición actual. Es lector nuevo si lo tiene en el destino y no en el origen. Un usuario que en el origen solo lee por una ACE propia del Nodo movido (que viaja con él) no cuenta como nuevo.
- **Acotado**: como mucho `maxCandidates` (`Mcp:SharingDelta:MaxPrincipals`, 200); si hay más, `Truncated = true`. Una sola consulta de ACEs de la cadena (`GetSliceAsync`) y la evaluación en lote de 0094 con la caché por petición.
- **Conservador**: ante cualquier duda (truncado, tiempo límite, `AuthorizationBusyException`), el llamante pide confirmación.
- Implementado en 0302. Una consulta de las ACE de las dos cadenas (`INodeAclRepository.GetPathAcesAsync`), sin consulta por candidato. «En el destino» es la unión de leer `destParentId` y leer el Nodo ya colocado en él (conservador). Los descendientes de una carpeta movida no se recorren porque no hace falta: con el Nodo decisor de §5.1, el que no tiene ACE propia ni corte sigue siempre a la carpeta movida, y el que los tiene no cambia.

## 17. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0357](../../issues/10-export-disco/0357-evaluar-permisos-como-el-usuario-sin-bases-privilegiadas.md), [0365](../../issues/10-export-disco/0365-confirmar-la-ejecucion-con-manifiesto-volcado-y-kit-de-recuperacion.md) y [0374](../../issues/10-export-disco/0374-abrir-a-la-sesion-device-los-destinos-y-volumenes-del-export.md)). El **algoritmo** de §5 no cambia y `IDeviceReachContributor` sigue sin implementaciones ([ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)). Cambios aditivos.

### 17.1 Evaluar como el usuario sin bases privilegiadas

Decisión del usuario: el dueño de un PC exporta solo lo que puede leer, con el filtrado de E3 y E5, y **los admins no tienen un permiso especial de export**; las bases del superadmin solo valen en Sesión `Pwa` (ADR-0025). En `IAuthorizationQueries` (aditivo):

```csharp
// Evalúa action ∈ {read, history} como el usuario userId en una Sesión no interactiva: pasos 1, 2, 5, 7 y 8 de §5.1
// (propiedad y ACL), sin los pasos 4 (Superadmin) y 6 (AdminAssignment) ni los filtros por tipo de principal.
// Otra acción → ArgumentException. Usuario no Active → Denied(UserInactive).
Task<AuthorizationDecision> AuthorizeAsUserAsync(Guid userId, string action, Guid nodeId, CancellationToken ct);
Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsUserAsync(Guid userId, string action,
                                                                               IReadOnlyCollection<Guid> nodeIds, CancellationToken ct);
```

- Es la misma evaluación que recibe hoy un Dispositivo de ese usuario **dentro** de sus `DeviceRoot` (§15), sin el filtro de alcance: el alcance lo comprueba Replication de forma explícita (Destino, Ejecución e inventario).
- Solo la usa Replication (test de arquitectura). No audita `authorization.admin.access` ni `storage.superadmin.access` (no hay bases privilegiadas); las denegaciones las audita el llamante.
- **`Denied(UserInactive)`**: valor nuevo de `DenialReason` (aditivo), para un usuario que no está `Active` (desactivado o pendiente de activación). Los llamantes lo traducen como cualquier `Denied` (`404` en las lecturas, Q90).
- **Caché** (§5.5): la clave lleva el **modo** de evaluación (`AsUserWithoutBases`) además del usuario, la acción y el Nodo, de modo que una decisión «como el usuario sin bases» nunca se reutiliza para su Sesión `Pwa` ni al revés. En los trabajos sin petición HTTP (el inventario del PC, en `DeviceCloud.Jobs`), el ámbito de la caché es **un nivel del recorrido** (se crea y se descarta por lote), no la Ejecución entera, para que un cambio de ACL a mitad de un inventario largo se vea en el nivel siguiente **(decisión local)**.
- La evaluación en lote reutiliza la de 0094.

### 17.2 ACL en el manifiesto del servidor

Fachada nueva `IAuthorizationExportReads.ReadAclEntriesAsync(IReadOnlyCollection<Guid> spaceIds, string? cursor, int limit)` → `(NodeId, PrincipalType, PrincipalId, PrincipalName, Allow, Deny, InheritanceCut)`, sin principal: la usa solo Replication para el manifiesto de los Destinos del **servidor** (informativa; la ACL exacta viaja en el volcado). Los Destinos del PC no llevan ACL.

### 17.3 Rutas y Sesión `Device`

- **Ampliación de U1 de E6** (ADR-0041): la lista de rutas que admite una Sesión `Device` gana las de `/api/replication/device/*` ([replication.md §10.2](replication.md#102-protocolo-del-agente-sesión-device)). Las de `/api/exports/*` le responden `403 session_kind_not_allowed`, como las de Storage, Authorization y Notifications. La prueba de tabla de rutas de 0217 la amplía 0374.
- Las tablas de Authorization no tienen secretos: no aporta exclusiones al volcado ni pasos de reinicio. Su aportación (vacía) y la de Audit, que declara como **columna permitida** `audit_entries.AggregationKey` (C2: clave de agregación, §8.3), las prueba 0359 ([ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3)).
