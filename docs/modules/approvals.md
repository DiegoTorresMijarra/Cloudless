# Módulo Approvals

Épica: **E8 MCP** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0009](../adr/0009-servidor-mcp.md), [0017](../adr/0017-estrategia-testing.md), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md), [0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md), [0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) · Issues: [08-mcp](../../issues/README.md#e8-mcp-08-mcp) (0269–0274, 0283, 0286, 0292, 0300, 0304–0307) · Documento hermano: [mcp.md](mcp.md)

> Este documento es el contrato del módulo Approvals para la épica E8. **Approvals ya figura entre los once módulos** de [ADR-0022](../adr/0022-once-modulos-con-notifications-y-settings.md) (y entre los diez de ADR-0002), con su proyecto `DeviceCloud.Approvals.*` creado vacío en la Fase 0: no hace falta un ADR para añadirlo. Las decisiones sobre su comportamiento (quién aprueba, con qué principal se ejecuta, caducidad) son del usuario (2026-11-11) y se registran en [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md). Lo que no sale de ellas está marcado como **(decisión local)**; las cifras propias, como **propuesta local**.

> **Resoluciones del usuario del 2026-11-11** (después del PR #18): **Q113**, el superadmin puede **rechazar** solicitudes ajenas como freno de emergencia, sin poder aprobarlas (§5, §6.3; issue [0305](../../issues/08-mcp/0305-permitir-al-superadmin-rechazar-solicitudes-ajenas.md)); ADR-0036 la marcaba como provisional y no se edita. **Q117**, aprobar las operaciones sensibles exige una prueba de reautenticación con la contraseña ([ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md); §3.2, §6.2; issue [0304](../../issues/08-mcp/0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md)). **Q114**, si el cliente soporta la extensión Tasks de MCP, una solicitud se devuelve como una tarea cuyo estado es el de la solicitud (§6.7; issue [0307](../../issues/08-mcp/0307-devolver-las-aprobaciones-como-tareas-mcp.md)). **Q109** se confirma sin cambios.

## 1. Responsabilidad y límites

**Approvals** guarda y resuelve las peticiones de una IA que necesitan a un humano. Gestiona:
- Las **solicitudes de aprobación**: alta con el principal de la IA, deduplicación, límites, consulta, aprobación o rechazo por el dueño, cancelación por la propia credencial, caducidad y ejecución.
- La **ejecución** de la acción aprobada con el principal del aprobador en su Sesión `Pwa`, a través de las **operaciones aprobables** que registra cada módulo.
- Los **tokens de confirmación** de MRTR: emisión firmada y canje de un solo uso (capa 1 de ADR-0009).
- Sus eventos (para Notifications, E9) y su auditoría.

**No** hace (y dónde se hace):

| Fuera de Approvals | Dónde |
|---|---|
| Qué hace cada operación, sus validaciones y sus permisos | El módulo dueño, con una implementación de `IApprovalOperation` que llama a sus casos de uso (§3.2) |
| Evaluar permisos | Authorization (`IAuthorizationService`) |
| Tools MCP y protocolo MRTR | Adaptador MCP ([mcp.md](mcp.md)) |
| Saber si una credencial sigue vigente | Identity (`IIdentityQueries`, [identity.md §15.4](identity.md#154-principal-de-una-credencial-de-ia)) |
| Bandeja de aprobaciones | PWA ([pwa.md §16](pwa.md#16-ampliaciones-de-e8)) |
| Avisos por Web Push y webhooks | Notifications (E9) |

### Términos del módulo

| Término | Definición |
|---|---|
| **Solicitud de aprobación** (*ApprovalRequest*) | Petición persistente de una credencial de IA para ejecutar una operación con unos parámetros, que su dueño aprueba o rechaza en la PWA |
| **Operación aprobable** | Acción con nombre estable (`storage.trash_node`, `authorization.set_ace`…) que un módulo sabe validar, describir y ejecutar (§3.2) |
| **Credencial solicitante** | El Token de IA o la concesión de cliente que pidió la solicitud. Su **dueño** es el único que puede aprobarla |
| **Huella de parámetros** | SHA-256 del JSON canónico (RFC 8785) de los parámetros. Identifica lo que se aprueba |
| **Huella de objetivos** | Estado de los Nodos (u otros objetos) afectados al pedir la solicitud: id, padre, nombre normalizado, estado y Versión actual. Si cambia antes de aprobar, la ejecución se aborta |
| **Token de confirmación** | Valor firmado y de un solo uso que liga una confirmación MRTR a una tool, unos parámetros y una credencial (§6.6) |

## 2. Modelo de datos

Esquema PostgreSQL `approvals` (ADR-0006, migraciones propias).

### 2.1 Tablas

```
ApprovalRequest(Id uuid v7, OwnerUserId, RequesterKind{Token|ClientGrant}, RequesterCredentialId,
                RequesterSessionId?, ClientId?, RequesterLabel,
                Operation, ParamsJson jsonb, ParamsHash, TargetsJson jsonb, TargetNodeIds uuid[],
                Summary, AiTextJson jsonb?, Status, CreatedAt, ExpiresAt,
                DecidedAt?, DecidedByUserId?, DecidedSessionId?, ExecutingSince?, ExecutingInstanceId?, FinishedAt?,
                ResultJson jsonb?, FailureCode?, McpCallId?, Version int,
                DecidedBySuperadmin bool, OwnerAcknowledgedAt?, Reauthenticated bool, DeliveredAsTask bool)
     -- DecidedBySuperadmin: la rechazó el superadmin sin ser el dueño (Q113); OwnerAcknowledgedAt: el dueño vio el aviso
     -- Reauthenticated: la aprobación presentó una prueba de reautenticación válida (Q117)
     -- DeliveredAsTask: se devolvió a la IA como tarea de la extensión Tasks (Q114, §6.7)
     -- AiTextJson: texto libre escrito por la IA ([{label, value}], saneado), que la PWA muestra aparte (N5)
     -- ExecutingInstanceId: id de la instancia del proceso que ejecuta (generado al arrancar el Host) (N7)
     -- RequesterCredentialId: TokenId o ClientGrantId. RequesterLabel: nombre del Token o del cliente (tal cual; se sanea al mostrar)
     -- ParamsJson canónico; ParamsHash = SHA-256 hexadecimal de ParamsJson (RFC 8785)
     -- TargetsJson: huella de objetivos (§1); TargetNodeIds para filtrar y auditar
     -- Summary: texto generado por el servidor con nombres saneados (mcp.md §5.5)
     -- ResultJson: resultado REDACTADO (sin secretos) que ve la IA
     -- índice único parcial (RequesterCredentialId, Operation, ParamsHash) WHERE Status = 'Pending'  (deduplicación)
     -- índices (OwnerUserId, Status, CreatedAt), (Status, ExpiresAt), (Status, ExecutingSince)

ConfirmationNonce(Jti uuid PK, CredentialId, ExpiresAt)
     -- tokens de confirmación ya canjeados (§6.6); se purgan al caducar
```

### 2.2 Estados

```
Pending ──aprobar──▶ Executing ──▶ Succeeded
   │                    │      └──▶ Failed(code)
   │                    └──(caída o plazo vencido)──▶ Interrupted ──(llega el resultado)──▶ Succeeded | Failed
   ├──rechazar──▶ Rejected
   ├──cancelar (credencial)──▶ Cancelled
   ├──credencial no vigente──▶ Cancelled(requester_revoked)
   └──ExpiresAt vencido──▶ Expired
```

- Solo `Pending` admite decisiones. Las transiciones desde `Pending` son **actualizaciones condicionales** (`WHERE Id = @id AND Status = 'Pending' AND Version = @v [AND ExpiresAt > @ahora]`), de modo que dos decisiones concurrentes nunca ganan las dos.
- `Failed` lleva `FailureCode`: `approval_target_changed`, `requester_revoked`, `out_of_requester_scope`, `node_action_denied`, `quota_exceeded`, `name_conflict`, `busy`… o el código del caso de uso.
- `Interrupted`: `Executing` de una instancia del proceso que ya no existe (al arrancar, el Host marca así las de otras instancias), o de cualquier instancia sin terminar durante más de `Approvals:ExecutingStaleAfter` (10 min, **propuesta local**). El resultado es desconocido; la PWA lo dice así. Si después llega el resultado de esa ejecución (solo de la instancia que la ejecutaba), pasa a `Succeeded` o `Failed` (revisión del PR #18, N7).
- **Aviso de solicitud equivalente**: si al pedir una solicitud existe otra de la misma credencial, operación y hash en `Interrupted` en las últimas 24 h (o en `Executing` desde hace más que `ExecutionTimeout` y empezada en esas 24 h; `similarInterrupted.at` es entonces cuando empezó), la nueva lleva `similarInterruptedId` y la PWA avisa «Una solicitud igual quedó interrumpida el …; comprueba si ya se hizo antes de aprobar» (N7).
- `FailureCode` guarda también el motivo de `Cancelled` (`requester_revoked`; vacío si la cancela la propia credencial). `FinishedAt` se rellena en todos los estados sin decisión pendiente, incluido `Interrupted` (el resultado tardío lo sustituye), para que la retención les aplique.
- El JSON canónico de los parámetros rechaza, además de lo que excluye RFC 8785, claves repetidas, sustitutos sueltos, `U+0000` (no cabe en `jsonb`) enteros que un `double` IEEE 754 convertiría en otro y más de 64 niveles de anidamiento. `ResultJson` se canonicaliza igual.
- Las solicitudes terminadas se purgan a los `Approvals:RetentionDays` (90 días, **propuesta local**); la auditoría las conserva según su propia retención.

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Approvals.Application`)

```csharp
public interface IApprovalRepository
{
    Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct);
    Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct);
    Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);
    Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct);      // false si choca con el índice de deduplicación
    // Transición condicional; false si el estado, la versión o la caducidad no son los esperados.
    // El cierre (Succeeded | Failed) se condiciona por Status ∈ {Executing, Interrupted} y ExecutingInstanceId, sin versión (§6.2 paso 8).
    Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct);
    Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct);   // por dueño o todas (superadmin), estado, cursor
    Task<int> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct);
    Task<int> MarkInterruptedAsync(DateTimeOffset executingBefore, int batch, CancellationToken ct);
    Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct);
    Task LockOwnerAsync(Guid ownerUserId, CancellationToken ct);              // pg_advisory_xact_lock por dueño: límites y deduplicación
    Task<IReadOnlyList<Guid>> ExpirePendingOfOwnerAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct);
    Task<DateTimeOffset?> FindNextExpiryAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct);
    Task<Guid?> FindRecentInterruptedAsync(Guid credentialId, string operation, string paramsHash, DateTimeOffset since, CancellationToken ct);
}

public interface IRequesterLabelSource               // nombre del Token o displayName del cliente; null → etiqueta genérica
{
    Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct);

public interface IConfirmationNonceStore
{
    Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct); // INSERT … ON CONFLICT DO NOTHING
    Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IConfirmationProtector              // Data Protection, propósito "Approvals.Confirmation.v1"
{
    string Protect(ConfirmationPayload payload, TimeSpan lifetime);
    UnprotectedConfirmation? Unprotect(string token);  // null si la firma no vale; la caducidad viaja dentro
}

public interface IApprovalsSettings { ApprovalsSettingsSnapshot Current { get; } }
public interface IApprovalsEventPublisher { Task PublishAsync(IApprovalsEvent @event, CancellationToken ct); }
public interface IApprovalsUnitOfWork { Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct); }

// Ejecuta una solicitud ya guardada en Executing, con el principal del aprobador (§6.2, pasos 6 a 8).
public interface IApprovalExecutor
{
    Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct);
}
public sealed record ApprovalOutcome(ApprovalStatus Status, JsonElement? Result = null, string? FailureCode = null, JsonElement? ShownOnce = null);
```


`ApprovalQuery(OwnerUserId?, Status?, After?, Limit)` pide la lista en el orden de la sección 10; sin `OwnerUserId` cubre las de todos (quién puede pedirlo lo decide el caso de uso). `ApprovalPage(Items, NextCursor?)` devuelve un cursor opaco (`ApprovalCursor`).

Además: `TimeProvider`, `IAuditLog` (Audit.Contracts), `IIdentityQueries` e `IReauthenticationVerifier` (Identity.Contracts; el segundo, para Q117: [identity.md §15.10](identity.md#1510-reautenticación-para-aprobar-q117)).

### 3.2 Operaciones aprobables

Contrato en `DeviceCloud.Approvals.Contracts`. Cada módulo implementa las suyas en su `Application` (llaman a sus casos de uso) y las registra en DI, igual que `ISettingCatalogContribution` **(decisión local)**. Approvals no referencia ningún otro módulo para ejecutarlas.

```csharp
public interface IApprovalOperation
{
    string Operation { get; }                          // "storage.trash_node", "authorization.set_ace", "backup.create_job"…
    ApprovalOperationKind Kind { get; }                // TwoLayer (también admite MRTR) | ApprovalOnly
    bool RequiresReauthentication => false;            // Q117 / ADR-0037: true en las sensibles (aditivo, miembro por defecto)

    // Límite de pendientes por credencial propio de la operación y el código al superarlo (miembros por defecto: ninguno).
    // RequestApproval lo comprueba bajo el bloqueo del propietario, después de deduplicar y de los límites generales
    // (§6.1): una solicitud caducada no cuenta y una idéntica que se reutiliza no cuenta como nueva.
    int? MaxPendingPerCredential => null;
    string? TooManyPendingCode => null;
    (int Max, TimeSpan Window)? UnsuccessfulLimit => null; // tope de terminadas sin éxito (canceladas, rechazadas, caducadas, fallidas, interrumpidas) en la ventana
    // campos del resultado que la solicitante no recibe (el dueño sí); se pregunta justo antes de ejecutar
    Task<IReadOnlyList<string>> WithheldFromRequesterAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    // Con el principal de la IA, al pedirla: valida los parámetros, comprueba que la IA puede pedirla
    // (en TwoLayer, que tiene la acción; en ApprovalOnly, que cada objetivo está en su alcance y le es legible)
    // y devuelve la huella de objetivos y el resumen. Nunca revela lo que la IA no puede ver.
    Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct);

    // Con el principal del aprobador (Sesión Pwa): estado ACTUAL para la pantalla de detalle
    // (rutas recortadas, principal resuelto en set_acl…), sin ejecutar nada.
    Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct);

    // Huella actual de los objetivos, para compararla con la guardada antes de ejecutar.
    Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct);

    // Con el principal del aprobador: ejecuta con los casos de uso de la PWA, en UNA transacción o con UN único
    // caso de uso que haga todos los pasos (p. ej. UpdateJob con enabled), con Approvals:ExecutionTimeout (N7).
    // Public: resultado que verá la IA (sin secretos). ShownOnce: secretos que solo ve el aprobador en esta respuesta.
    Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct);
    // Por defecto llama a ExecuteAsync. `shown` es lo que la vista aprobada dejó en el servidor (ApprovalView.Shown, nunca sale
    // de él): la usa la operación cuyas consecuencias pueden crecer sin que cambie la huella (storage.move_node).
    Task<ApprovalExecution> ExecuteShownAsync(CurrentPrincipal approver, JsonElement parameters, JsonElement? shown, CancellationToken ct);
}

// ApprovalPreparation = Ok(IReadOnlyList<Guid> targetNodeIds, JsonElement targets, string summary, AiText? aiText) | Rejected(code)
//   PrepareAsync se llama al pedir Y OTRA VEZ al aprobar, con el principal ACTUAL de la credencial (N1).
// ApprovalView incluye ViewHash: SHA-256 de lo que se muestra al aprobador (para detectar una vista obsoleta, N6).
// ApprovalExecution   = Succeeded(JsonElement Public, JsonElement? ShownOnce) | Failed(code, JsonElement? details)
// Failed.HiddenFromRequester (init; cierto por defecto en principal_not_found y user_not_found): el resultado
//   público es execution_failed y el código real solo lo ve quien aprueba. IApprovalOperation.HidesTargetChange
//   (falso por defecto) hace lo mismo con approval_target_changed.
// Rejected.TargetChanged (init; falso): el rechazo dice que el objetivo ya no es el de la solicitud (p. ej. la
//   `revision` de update_job, o una Ejecución que ya terminó en cancel_run). Al pedir se responde `code`; al aprobar, approval_target_changed.
// Rejected.Details (init; opcional): lo que puede saber quien pide además del código, nunca un valor que no escribió
//   (p. ej. `reason` de invalid_client_path). Pasa igual a RequestApprovalResult.Rejected.Details.
```

Operaciones de E8:

| Operación | Módulo | Clase | Tool |
|---|---|---|---|
| `storage.trash_node`, `storage.delete_version`, `storage.purge_trashed_node`, `storage.write_inline_file`, `storage.restore_version`, `storage.move_node` | Storage | `TwoLayer` | `delete_node`, `delete_version`, `purge_trash`, `write_file` (reemplazo sin versionado o expulsión de Versiones), `restore_version` (expulsión), `move_node` (destino más compartido) |
| `authorization.set_ace`, `authorization.remove_ace` | Authorization | `ApprovalOnly` | `set_acl` |
| `identity.issue_token`, `identity.manage_user` | Identity | `ApprovalOnly` | `issue_token`, `manage_user` |
| `backup.create_job`, `backup.update_job`, `backup.delete_job`, `backup.cancel_run` | Backup | `ApprovalOnly` | `create_backup_job`, `update_backup_job`, `delete_backup_job`, `cancel_backup_run` |
| `replication.configure` | Replication | `ApprovalOnly` | `configure_replication` (**E10/E11**; E8 solo deja el contrato) |

**Reautenticación** ([Q117](../research/05-preguntas-resueltas.md#q117), [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): devuelven `RequiresReauthentication = true` `authorization.set_ace`, `authorization.remove_ace`, `identity.issue_token`, `identity.manage_user`, `replication.configure` y, por **decisión del usuario del 2026-11-11** (revisión del PR #19, D1), `backup.create_job` y `backup.update_job`; las demás (incluidas `backup.delete_job` y `backup.cancel_run`), `false`. Un test de catálogo con esta **lista cerrada** (0304) falla si una operación de la lista no la exige o si una de las otras la exige sin estar en la lista.

**Operaciones confirmables** (issue 0284): una operación `TwoLayer` que un adaptador puede además ejecutar tras preguntar a la persona (MRTR) implementa `IConfirmableOperation : IApprovalOperation`, con `PreviewAsync(requester, parameters)` → `Ok(question, shown)` | `Rejected(code)`. Aplica los rechazos de `PrepareAsync`; `question` y el resumen de la solicitud salen de la misma función (la pregunta dice «contiene N» y el resumen «contenía N … al pedirlo») y `shown` (pregunta, ruta, recuentos y huella) es lo que firma el token de confirmación. Las implementan `storage.trash_node`, `storage.delete_version` y `storage.purge_trashed_node`.

### 3.3 Fachada pública (`DeviceCloud.Approvals.Contracts`)

```csharp
public interface IApprovalsFacade      // la usan el adaptador MCP y la API REST
{
    Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
                                             string? mcpCallId, CancellationToken ct, bool deliverAsTask = false, // deliverAsTask: Q114, §6.7
                                             Func<CancellationToken, Task>? beforePrepare = null); // pasados duplicado y límites, sin bloqueo (mcp.md §6.3)
    // RequestApprovalResult = Created(ApprovalSummary) | Existing(ApprovalSummary, deliveredAsTask) | Rejected(code) | TooMany(retryAfter)
    Task<RequesterApproval?> GetForRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct);
    // RequesterApproval = {approvalId, operation, status, fechas, result redactado, failureCode, deliveredAsTask}; null si no es suya
    // CancelResult = Cancelled | NotPending | NotFound
    Task<CancelResult> CancelByRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct);
    Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct);
    Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
                                                         string token, CancellationToken ct);
}
```

Más los eventos de §9 y su interfaz de manejadores `IApprovalsEventHandler<T>` (mecanismo de Q36).

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Approvals.Infrastructure` | `IApprovalRepository`, `IConfirmationNonceStore`, `IApprovalsUnitOfWork` | `ApprovalsDbContext`, esquema `approvals` |
| Firma de tokens de confirmación | `DeviceCloud.Approvals.Infrastructure` | `IConfirmationProtector` | `IDataProtector` con la caducidad dentro del contenido protegido, anillo de Data Protection en PostgreSQL (Q28); sin dependencias nuevas |
| Ajustes desde configuración | `DeviceCloud.Approvals.Infrastructure` | `IApprovalsSettings` | `IOptionsMonitor` validado al arrancar (§11) |
| Publicador de eventos en proceso | `DeviceCloud.Approvals.Infrastructure` | `IApprovalsEventPublisher` | Tras el commit, sin outbox (Q36) |
| API REST | `DeviceCloud.Api` | casos de uso | §10 |
| Trabajos | `DeviceCloud.Jobs` | casos de uso | Caducidad, interrumpidas, credenciales no vigentes y purga (§6.5) |

## 5. Casos de uso

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `RequestApproval` | operación, parámetros, `mcpCallId?` | solicitud nueva o la pendiente igual | `unknown_operation`, los de `PrepareAsync`, `too_many_pending_approvals` | Credencial de IA (Token `Ai` o Sesión `OAuthClient` con concesión). Una Sesión `Pwa` → `403 interactive_session_not_allowed` **(decisión local: la PWA ejecuta directamente)**; una Sesión `Device` → `403 session_kind_not_allowed` (decisión del usuario sobre D2, auditoría de coherencia del 2026-11-24; [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)) |
| `GetApprovalForRequester` | `approvalId` | resumen con resultado redactado | `approval_not_found` | La misma credencial solicitante |
| `CancelApproval` | `approvalId` | - | `approval_not_found`, `approval_not_pending` | La misma credencial solicitante |
| `ListApprovals` | `status?`, `scope` (`mine` \| `all`), `cursor?` | página | `superadmin_required` (con `all`) | Sesión `Pwa`; `all` solo superadmin |
| `GetApprovalSummaryCount` | - | `{pending, rejectedBySuperadmin}` (`rejectedBySuperadmin`: las suyas rechazadas por el superadmin sin aviso visto, Q113) | - | Sesión `Pwa` (las suyas) |
| `GetApproval` | `approvalId` | detalle con `DescribeAsync` del aprobador, `viewHash`, `aiText`, `version`, `paramsHash`, `requiresReauthentication` (Q117), `canDecide`, `canReject` | `approval_not_found` | Sesión `Pwa`: el dueño; el superadmin, de cualquiera (sin poder aprobar las ajenas, solo rechazarlas; auditado `approvals.superadmin.access`, N17) |
| `ApproveRequest` | `approvalId`, `version` (`If-Match`), `paramsHash`, `viewHash`, `reauthProof?` | `{status, result, shownOnce?}` | `approval_not_found`, `approval_owner_only` (superadmin sobre una ajena), `approval_version_mismatch` (412), `approval_version_required` (428), `approval_params_mismatch`, `approval_stale` (la vista cambió: hay que revisar de nuevo), `reauthentication_required` y `reauthentication_invalid` (403, Q117), `approval_not_pending`, `approval_expired`, y como resultado `Failed`: los de §7 | Sesión `Pwa` del **dueño**; en las operaciones con `RequiresReauthentication`, además una prueba de reautenticación válida (ADR-0037) |
| `RejectRequest` | `approvalId`, `version` (`If-Match`) | - | `approval_not_found`, `approval_version_mismatch` (412), `approval_version_required` (428, falta `If-Match`), `approval_not_pending`, `approval_expired` | Sesión `Pwa` del dueño, o del **superadmin** sobre cualquier solicitud (freno de emergencia, Q113). Nunca pide reautenticación |
| `AcknowledgeApprovalNotice` | `approvalId` | - (fija `OwnerAcknowledgedAt` si la rechazó el superadmin; si no, no hace nada) | `approval_not_found` | Sesión `Pwa` del dueño (Q113) |
| `IssueConfirmation` / `RedeemConfirmation` | tool, `paramsHash`, token | token / `Valid` \| `Invalid(reason)` | - | Credencial de IA |
| `ExpireApprovals`, `MarkInterruptedApprovals`, `CancelApprovalsOfInactiveCredentials`, `PurgeApprovals`, `PurgeConfirmationNonces` | - | estadísticas | - | Sistema (trabajos) |

Reglas transversales:
- Un `admin` no ve ni decide las solicitudes de los usuarios que gestiona (no son suyas) **(decisión local)**; la auditoría de E3 sí le muestra las entradas de su alcance.
- El superadmin **ve** las de otros y puede **rechazarlas** como freno de emergencia, pero nunca aprobarlas (**decisión del usuario del 2026-11-11, resuelve [Q113](../research/05-preguntas-resueltas.md#q113)**). Rechazar no ejecuta nada. Solo en su Sesión `Pwa` ([ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)); se audita `approvals.request.rejected_by_superadmin` y el dueño ve el aviso en su bandeja (§6.3). Para cortar del todo a una IA ajena sigue teniendo la desactivación del usuario y la deshabilitación del cliente OAuth. ADR-0036 decía «tampoco las rechaza (provisional, Q113)»; no se edita, y esta resolución lo concreta.
- Un `admin` sigue sin ver ni rechazar las solicitudes de los usuarios que gestiona: el freno es solo del superadmin **(decisión local, como hasta ahora)**.
- Una solicitud ajena responde `404 approval_not_found` (regla del `404`), salvo al superadmin, que la ve, puede rechazarla y recibe `403 approval_owner_only` si intenta aprobarla.

## 6. Flujos

### 6.1 Solicitar
1. El adaptador MCP llama a `RequestAsync` con el principal de la IA.
2. Se canonicalizan los parámetros (RFC 8785) y se calcula `ParamsHash`.
3. **Deduplicación**: si la credencial ya tiene una `Pending` con la misma operación y el mismo hash, se devuelve esa (`Existing`).
4. **Límites**: `Approvals:MaxPendingPerCredential` (10) y `Approvals:MaxPendingPerUser` (50), **propuestas locales** → `too_many_pending_approvals` con `retryAfterSeconds` (hasta la caducidad más cercana). Además, como mucho 2 `storage.write_inline_file` pendientes por credencial (`write_too_many_pending`, [mcp.md §6.3](mcp.md#63-write_file-decisión-del-usuario), N9). Si hay una equivalente en `Interrupted` en las últimas 24 h, se marca `similarInterruptedId` (§2.2).
5. `PrepareAsync` de la operación con el principal de la IA: valida y devuelve huella de objetivos y resumen, o `Rejected(code)` con la regla del `404`.
6. Inserta con `ExpiresAt = ahora + Approvals:Lifetime` (**1 hora**, decisión del usuario). Si choca con el índice de deduplicación (carrera), relee y devuelve la existente.
7. Audita `approvals.request.created` y publica `ApprovalRequested` (E9 avisará).

### 6.2 Aprobar
1. La PWA muestra el detalle (`GetApproval`, con `DescribeAsync` del aprobador: estado actual de los objetivos, rutas recortadas) y el `paramsHash`.
2. `POST /api/approvals/{id}/approve` con `If-Match: "<version>"` y `{paramsHash, viewHash}`. Comprueba Sesión `Pwa` y que el aprobador es el **dueño**.
3. `paramsHash` distinto del guardado → `409 approval_params_mismatch` (la pantalla mostraba otra cosa).
4. **Vista obsoleta** (N6): se recalcula `DescribeAsync` con el aprobador; si su `viewHash` no coincide con el enviado (p. ej. cambió el número de ficheros de la carpeta objetivo), `409 approval_stale` con la vista nueva; la solicitud sigue `Pending` y el humano la revisa otra vez.
4 bis. **Reautenticación** (decisión del usuario del 2026-11-11, resuelve [Q117](../research/05-preguntas-resueltas.md#q117); [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): si la operación tiene `RequiresReauthentication`, el cuerpo tiene que traer `reauthProof`, que la PWA obtuvo con `POST /api/auth/reauthenticate` ([identity.md §15.10](identity.md#1510-reautenticación-para-aprobar-q117)) con `purpose = approval` y `targetId` = el id de la solicitud. Sin ella → `403 reauthentication_required`. Con ella, `IReauthenticationVerifier.ConsumeAsync(aprobador, "approval", id, proof)`: si no vale (desconocida, caducada, ya usada, de otra Sesión o de otra solicitud) → `403 reauthentication_invalid` con `reason`. En los dos casos la solicitud sigue `Pending` y no se ejecuta nada. La prueba se consume aquí, justo antes de la transición: si después la transición falla (`409`, `412`), la PWA tiene que pedir la contraseña otra vez **(decisión local: consumir antes de transicionar evita que una prueba sirva dos veces)**. Las operaciones sin `RequiresReauthentication` ignoran `reauthProof`. Los nombres de la lista cerrada (§3.2) exigen la contraseña aunque la operación registrada diga `false`, para que un olvido falle cerrado. Las marcas en las operaciones reales y el test de catálogo quedan para sus issues.
5. **Transición condicional** `Pending → Executing` (con `ExecutingInstanceId` de esta instancia) con la versión y `ExpiresAt > ahora`. Si no afecta a ninguna fila, se relee: caducada → la marca `Expired` y `409 approval_expired`; otro estado → `409 approval_not_pending`; otra versión → `412`.
6. **Revalidación** (§7, issue 0300): credencial solicitante vigente; **`PrepareAsync` otra vez con su principal actual**, que tiene que dar `Ok` (revalida la acción, el alcance y `scope_exceeds_requester`, N1); la huella actual (`FingerprintAsync`) coincide con la guardada. Si algo falla → `Failed(code)`, sin ejecutar, y la respuesta `200 {status: "failed", failureCode}`.
7. **Ejecución** con `ExecuteAsync(approver)` dentro del contexto de auditoría con `approvalId` (§8), en una transacción o un único caso de uso y con `Approvals:ExecutionTimeout` (N7). El resultado `Public` se guarda en `ResultJson`; `ShownOnce` solo viaja en esta respuesta y nunca se guarda ni se audita.
8. `Executing → Succeeded | Failed` (condicional por `Status ∈ {Executing, Interrupted}`). Audita `approvals.request.approved` (con `Details.reauthenticated`) y `approvals.request.executed` o `approvals.request.failed`; publica `ApprovalDecided`.

**Límites de la ejecución (issue 0300).**
- La desconexión del navegador no cancela nada; solo corta `ExecutionTimeout`, que termina en `Failed(timeout)`. Una excepción de la operación termina en `Failed(execution_failed)`.
- El código de todo fallo de ejecución se escribe en `ResultJson.failureCode`, que es lo único que lee el solicitante (nunca el código interno de la solicitud). Si el código diría a la IA algo que no puede saber (que un usuario existe o no), la operación lo marca `HiddenFromRequester` (§3.2) y se guarda `execution_failed`. La vista de la PWA no repite en `result` el código que ya da en `failureCode`.
- La ejecución corre fuera de la petición, con un ámbito de servicios propio que vive hasta que la operación termina. La respuesta espera el límite más un margen (el menor entre el propio límite y 5 s); pasado eso dice `executing`. La ejecución sigue y, cuando termina, guarda el desenlace, lo audita y publica `ApprovalDecided` (§2.2: también desde `Interrupted`, si §6.5 la marcó entretanto). Lo que solo se enseña una vez se pierde.
- Desde el commit, la operación usa `CancellationToken.None` y solo propaga una cancelación si no ha guardado nada: `Failed(timeout)` afirma que no se hizo.
- Al apagarse, el servidor espera a las ejecuciones en marcha dentro del plazo de apagado del Host. La que no termine sigue en `Executing` y el siguiente arranque la marca `Interrupted`, aunque su efecto pueda estar guardado.
- Un fallo del publicador de eventos no quita la respuesta al aprobador. Un cierre que se guardó aunque el intento fallara se relee y se anuncia.
- Si la operación se ejecutó y su resultado no se puede guardar (JSON no canónico o demasiado grande), queda `Succeeded` con `{"unavailable":"result_not_storable"}` y un aviso en el log sin el contenido.
- Guardar el cierre se intenta 3 veces. Si no se consigue, la solicitud sigue `Executing` hasta que la recoja §6.5 y no se publica el evento; un éxito se responde como `succeeded` (con `ShownOnce`) y un fallo como `executing`.
- En la auditoría `approvals.request.failed` el código va en `Details.reason`, porque el saneador rechaza claves que contienen `code`.

### 6.3 Rechazar
`POST /api/approvals/{id}/reject` con `If-Match`: `Pending → Rejected`, auditado y con evento. Mismos errores que aprobar, salvo los de reautenticación (rechazar nunca la pide).

**Freno de emergencia del superadmin** (decisión del usuario del 2026-11-11, resuelve [Q113](../research/05-preguntas-resueltas.md#q113); issue [0305](../../issues/08-mcp/0305-permitir-al-superadmin-rechazar-solicitudes-ajenas.md)):
- El superadmin, en su Sesión `Pwa`, puede rechazar una solicitud `Pending` de cualquier usuario con la misma transición condicional (`If-Match`). Rechazar nunca ejecuta nada. Aprobarla sigue respondiendo `403 approval_owner_only`.
- La fila guarda `DecidedByUserId` = el superadmin y `DecidedBySuperadmin = true`. Se audita **`approvals.request.rejected_by_superadmin`** (principal: el superadmin; `Details`: dueño, operación, credencial solicitante y cliente) en lugar de `approvals.request.rejected`, y se publica `ApprovalDecided` con `DecidedBySuperadmin = true` (E9 podrá avisar al dueño por Web Push).
- **Aviso al dueño en su bandeja**: `GET /api/approvals/summary` cuenta en `rejectedBySuperadmin` las suyas rechazadas por el superadmin con `OwnerAcknowledgedAt` nulo; la lista y el detalle dicen «Rechazada por el superadmin «nombre» el …». Al abrir el detalle, la PWA llama a `POST /api/approvals/{id}/acknowledge` (idempotente), que fija `OwnerAcknowledgedAt`.
- La IA ve `status: rejected` en `get_approval` (o la tarea terminada, §6.7), sin saber quién la rechazó **(decisión local: no revela la intervención del superadmin a la IA)**.
- Si el superadmin es el dueño, es un rechazo normal (`approvals.request.rejected`, sin aviso).
- Carreras: gana la primera transición, como entre dueño e IA (§7).

### 6.4 Cancelar desde la IA
`cancel_approval`: `Pending → Cancelled` si la credencial es la solicitante; si no, `approval_not_found`.

### 6.5 Trabajos periódicos (`DeviceCloud.Jobs`)
- `ExpireApprovals` cada minuto: `Pending` con `ExpiresAt ≤ ahora` → `Expired` (también se hace al leer); evento `ApprovalExpired`.
- `MarkInterruptedApprovals`: **al arrancar**, todo `Executing` cuyo `ExecutingInstanceId` no es el de la instancia actual → `Interrupted` (el proceso es único, ADR-0002, así que esa instancia murió); y cada 5 min, `Executing` de **cualquier instancia** más antiguo que `ExecutingStaleAfter` → `Interrupted` (N7).
- `CancelApprovalsOfInactiveCredentials` cada 5 min y al recibir `TokenRevoked`, `ClientGrantRevoked`, `UserDeactivated` u `OAuthClientDisabled` de Identity: `Pending` cuya credencial ya no está vigente → `Cancelled(requester_revoked)`. La reconciliación periódica cubre los eventos perdidos (sin outbox, Q36).
- `PurgeApprovals` y `PurgeConfirmationNonces` diarios.
Todos idempotentes y por lotes.

Cómo quedó (issue 0274):
- Lotes de 100. `ExpireApprovals`, `MarkInterruptedApprovals` y la cancelación dejan una entrada de auditoría por pasada con `Details.count` (la de cancelación, además, `reason`), principal Sistema; nada si no cambian ninguna fila. La cancelación por credencial no publica evento. `MarkInterruptedApprovals` publica `ApprovalDecided` con `Status = Interrupted` (§14).
- Periodos: caducar, `Approvals:Maintenance:Interval`; interrumpidas, al arrancar (reintentado hasta que funcione) y cada 5 min; credenciales, cada 5 min; purgas, a diario (la primera a los 5 min).
- La reconciliación pregunta a `GetAiCredentialPrincipalAsync` por cada credencial con pendientes. Un error de Identity no cancela: la credencial se vuelve a mirar en la pasada siguiente. Los manejadores de eventos cancelan sin preguntar; el de `UserDeactivated`, todas las pendientes del dueño.
- La pasada periódica no mira la instancia (desviación aceptada de la letra inicial, issue 0274): con dos procesos solapados en un despliegue (el diseño supone uno, ADR-0002), lo que el anterior empiece después de la pasada de arranque del nuevo y no termine también acaba en `Interrupted`. El nuevo puede marcar además una ejecución viva del anterior al arrancar; en ambos casos un resultado tardío la cierra (la transición final admite `Interrupted` de la instancia que la ejecutaba) y no hay doble ejecución porque aprobar es una actualización condicionada.
- Cancelar por credencial no vigente no publica evento: Notifications retira el aviso en su reconciliación (issue 0346).

**`IAuditContext`** (adaptador en `Audit.Application`): una sola instancia (*singleton*) sobre `AsyncLocal`, no un servicio *scoped*. Los valores puestos con `Set` llegan a lo que se llama después desde ese flujo asíncrono, no suben al llamador de un método `async`, y `Remove` los quita. Solo admite las claves de `AuditContextKeys`; al escribir una entrada no pisa los `Details` que ya trae.

### 6.6 Token de confirmación de MRTR
- `IssueConfirmation(requester, tool, paramsHash)`: `ConfirmationPayload(Jti = uuid v4, CredentialId, Tool, ParamsHash, IssuedAt)` protegido con `IConfirmationProtector` y vida `Mcp:Confirmation:Lifetime` (5 min, **propuesta local**). Es el `requestState` de `InputRequiredException`. Se audita dentro de `mcp.tool.called` (`outcome = confirmation_requested`).
- `RedeemConfirmation`: firma y caducidad (`Unprotect`); misma credencial (el mismo Token o la misma concesión), misma tool y mismo `ParamsHash` que la llamada actual; y `TryConsumeAsync(Jti)` (un solo uso, también tras reiniciar el proceso). Cualquier fallo → `Invalid(reason)` con `reason` ∈ `bad_signature`, `expired`, `other_credential`, `other_tool`, `params_changed`, `replayed`.
- No sirve para operaciones `ApprovalOnly`: el adaptador nunca pide confirmación MRTR para ellas.

### 6.7 Solicitudes como tareas de MCP (Q114)
Decisión del usuario del 2026-11-11 (resuelve [Q114](../research/05-preguntas-resueltas.md#q114)); el protocolo está en [mcp.md §5.7](mcp.md#57-aprobaciones-como-tareas-extensión-tasks-q114) e issue [0307](../../issues/08-mcp/0307-devolver-las-aprobaciones-como-tareas-mcp.md).
- **El estado de la tarea es la propia solicitud**: no hay tabla de tareas. El id de la tarea es el `Id` de la solicitud y su estado se deriva de `Status` en cada consulta. `DeliveredAsTask` marca las que se entregaron así (para la auditoría y para que `tasks/get` solo responda por ellas) **(decisión local)**.
- Approvals no sabe nada de MCP: el adaptador usa `IApprovalsFacade` (`RequestAsync` con `deliverAsTask: true`, `GetForRequesterAsync`, `CancelByRequesterAsync`). `RequestAsync` gana ese parámetro de forma aditiva.
- La solicitud se confirma en la base de datos antes de devolver la tarea (la consistencia fuerte que pide el SDK a un almacén de tareas), y sus transiciones ya son condicionales e idempotentes en los estados finales.
- El aislamiento lo da la credencial: en modo sin estado no hay sesión MCP que separe las tareas, así que una tarea solo la ve la credencial que la pidió (la misma regla que `get_approval`).

Cómo quedó (issue 0283, parte de Approvals):
- `Unprotect` devuelve `UnprotectedConfirmation(Payload, ExpiresAt)`: la caducidad va dentro del contenido protegido y la comprueba el caso de uso, para distinguir `expired` de `bad_signature`.
- El canje comprueba, en este orden, firma, caducidad, credencial, tool y parámetros; solo si todo coincide consume el nonce, que se guarda 1 minuto más que la vida del token.
- `Mcp:Confirmation:Lifetime` la enlaza el Host con `ConfirmationOptions` de Approvals (de 1 a 30 minutos, validado al arrancar); Approvals no referencia el adaptador MCP.
- `IssueConfirmationAsync` lanza `InvalidOperationException` si quien la pide no es una credencial IA.
- El adaptador MCP lo usa con el ayudante `McpConfirmation`, que audita `mcp.confirmation.rejected` ([mcp.md §5.2](mcp.md#52-capa-1-mrtr)).

## 7. Concurrencia y cambios entre la solicitud y la aprobación

| Caso | Qué pasa |
|---|---|
| **Doble aprobación** (dos pestañas o dos dispositivos del dueño) | La transición condicional deja ganar a una; la otra recibe `409 approval_not_pending` (o `412` si la versión cambió). La operación se ejecuta una sola vez |
| Aprobar y rechazar a la vez | Igual: gana la primera transición |
| **Aprobar algo caducado** | `ExpiresAt > ahora` está en la condición; `409 approval_expired`. Aunque la PWA tenga la pantalla abierta desde antes, no se ejecuta |
| Aprobar mientras la IA cancela | Gana la primera transición; la IA ve `approval_not_pending` o la aprobación ve `approval_not_pending` |
| **Objetivos cambiados** (movidos, renombrados, enviados a la papelera, nueva Versión actual) | La huella no coincide → `Failed(approval_target_changed)`; la IA tiene que pedirla otra vez con el estado nuevo. Evita aprobar «borrar X» y borrar lo que ahora ocupa su lugar |
| **Parámetros distintos de los vistos** | `approval_params_mismatch` (§6.2 paso 3) |
| Credencial revocada, concesión retirada, Token caducado o dueño desactivado | `Failed(requester_revoked)` al aprobar; las pendientes se cancelan por el trabajo de §6.5 |
| El objetivo salió del alcance de la IA (concesión reducida, ACE retirada) | `PrepareAsync` repetido con el principal actual da `Rejected` → `Failed(out_of_requester_scope)` (N1) |
| La IA perdió la acción que pedía (concesión reducida) o, en `issue_token`, una acción que pedía para el Token nuevo | `PrepareAsync` repetido → `Failed(node_action_denied)` o `Failed(scope_exceeds_requester)` (N1) |
| Cambió lo que se mostró pero no la identidad ni el sitio de los objetivos (nº de ficheros de una carpeta, tamaños) | `409 approval_stale`; sigue `Pending` hasta que el humano la revise otra vez (N6), y entonces se puede aprobar: los recuentos y tamaños no están en la huella, sino en `viewHash` ([Q154](../research/04-handoff-especificador.md#q154), decisión provisional) |
| El aprobador perdió el permiso | El caso de uso deniega → `Failed(node_action_denied)` (o el código del caso de uso) |
| Caída del proceso durante la ejecución | `Interrupted` (§2.2) |
| Dos solicitudes iguales a la vez | Índice único parcial: una se inserta, la otra devuelve la existente |

La comprobación de la huella y la ejecución no son atómicas entre sí (la ejecución usa los bloqueos y las comprobaciones de cada caso de uso, que vuelven a autorizar bajo bloqueo); la huella evita aprobar algo que ya cambió, y el caso de uso evita ejecutar algo que deja de estar permitido **(decisión local)**.

## 8. Ejecución con el principal del aprobador ([Q26](../research/05-preguntas-resueltas.md#q26))

Decisión del usuario (2026-11-11), [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md):
- La operación se ejecuta con el `CurrentPrincipal` del aprobador tal como llega a la API: usuario, Sesión `Pwa`, su rol actual. Los casos de uso son los mismos que usa la PWA, con sus reglas (share limitado, `UserManagementPolicy`, Q74…). Si no tiene permiso, falla.
- **Nadie gana permisos que no tenía**: la IA no ejecuta, y el humano solo hace lo que podía hacer en la PWA. Además, los objetivos están acotados por el alcance de la credencial solicitante (§6.2, paso 5).
- La auditoría de la acción la firma el aprobador (principal `User`, Sesión `Pwa`) y lleva en `Details` el `approvalId`, la operación, el tipo de credencial solicitante y su id, y el cliente, gracias al contexto de auditoría ([authorization.md §16.3](authorization.md#163-contexto-de-auditoría)). La entrada `approvals.request.executed` enlaza las dos.
- Un superadmin o un admin asignado que aprueba lo que pidió su propia IA usa sus bases en Sesión `Pwa` (auditadas como siempre), pero solo sobre objetivos que su IA podía ver.

## 9. Eventos y auditoría

### 9.1 Eventos (`DeviceCloud.Approvals.Contracts`)

| Evento | Datos | Consumidores |
|---|---|---|
| `ApprovalRequested` | ApprovalId, OwnerUserId, Operation, ExpiresAt | E9 (aviso al dueño) |
| `ApprovalDecided` | ApprovalId, OwnerUserId, Status, DecidedBySuperadmin (aditivo, Q113) | E9 |
| `ApprovalExpired` | ApprovalId, OwnerUserId | E9 |

### 9.2 Catálogo de auditoría (`ApprovalsAuditActions`)

| Acción | Cuándo | Principal |
|---|---|---|
| `approvals.request.created` | Alta (`Details`: `approvalId`, operación, `paramsHash`, credencial, cliente, `mcpCallId`) | La credencial de IA |
| `approvals.request.approved` / `approvals.request.rejected` | Decisión (`Details.approvalId`; `approved` lleva `Details.reauthenticated`, Q117) | El dueño (Sesión `Pwa`) |
| `approvals.request.rejected_by_superadmin` | El superadmin rechaza una solicitud ajena (Q113; `Details`: `approvalId`, dueño, operación, credencial, cliente) | Superadmin (Sesión `Pwa`) |
| `approvals.request.executed` / `approvals.request.failed` | Fin de la ejecución (`failureCode`) | El dueño |
| `approvals.request.cancelled` | Por la credencial (`Details.approvalId`) o por credencial no vigente (`reason`; agregado por pasada, sin `approvalId`) | La credencial o Sistema |
| `approvals.request.expired` / `approvals.request.interrupted` | Trabajos (agregado por pasada; no se encadenan por `approvalId`) | Sistema |
| `approvals.access.denied` | `403`/`404` en la API de aprobaciones (agregado) | Cualquiera |
| `approvals.superadmin.access` | El superadmin lee el detalle o la lista con `scope=all` de solicitudes ajenas (agregado por solicitud y ventana, como `storage.superadmin.access`; N17) | Superadmin |

`SpaceId` y `NodeId` se rellenan con el primer objetivo, para que la consulta de E3 muestre la solicitud al admin del Espacio **(decisión local)**. Nunca se auditan secretos ni `ShownOnce`.

## 10. API REST

Prefijo `/api`, Problem Details con `code`. Todas exigen **Sesión `Pwa`** (`403 interactive_session_required` a Tokens y Sesiones `OAuthClient`, que usan MCP; `403 session_kind_not_allowed` a una Sesión `Device`, regla D2 de [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)).

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/approvals` | `?status=&scope=mine\|all&cursor=` | `200 {items: [ApprovalListItem], nextCursor}` | `403 superadmin_required` (con `all`) |
| `GET /api/approvals/summary` | - | `200 {pending, rejectedBySuperadmin}` | - |
| `GET /api/approvals/{id}` | - | `200 ApprovalDetail` + `ETag: "<version>"` | `404 approval_not_found` |
| `POST /api/approvals/{id}/approve` | `If-Match`, `{paramsHash, viewHash, reauthProof?}` | `200 {status, result?, failureCode?, shownOnce?}` + `Cache-Control: no-store` | `403 approval_owner_only`, `403 reauthentication_required`, `403 reauthentication_invalid` (con `reason`), `404`, `409 approval_params_mismatch`, `409 approval_stale` (con la vista nueva), `409 approval_not_pending`, `409 approval_expired`, `412 approval_version_mismatch`, `428 approval_version_required` |
| `POST /api/approvals/{id}/reject` | `If-Match` | `204` | `404`, `409 approval_not_pending`, `409 approval_expired`, `412 approval_version_mismatch`, `428 approval_version_required` (el superadmin puede rechazar las ajenas, Q113) |
| `POST /api/approvals/{id}/acknowledge` | - | `204` (idempotente) | `404 approval_not_found` (solo el dueño) |

`ApprovalListItem`: `{id, operation, status, summary, requester: {kind, label, clientId?}, createdAt, expiresAt, rejectedBySuperadmin, owner?: {userName, displayName}}` **(decisión local)**. `requester.kind` es `token` o `clientGrant`; `requester.label` es el nombre del Token o el `displayName` del cliente con el que se pidió (`IIdentityQueries.GetAiCredentialLabelAsync`), guardado tal cual y saneado con `DisplayText` al mostrarlo. `owner` solo va en las respuestas al superadmin: en la lista con `scope=all`, en todos los elementos. `ApprovalDetail` lleva el mismo `owner?` cuando la solicitud es ajena, y `decidedBy` siempre que la haya decidido una persona. `status` es `pending`, `executing`, `succeeded`, `failed`, `interrupted`, `rejected`, `expired` o `cancelled`, igual en la lista, el detalle, la respuesta de aprobar y el filtro `?status=`; una `pending` vencida se lee como `expired`. La lista va en páginas de 50. Con `status=pending`, por `expiresAt` ascendente; sin filtro, primero las pendientes en ese orden y luego el resto de la más reciente a la más antigua; con otro estado, de la más reciente a la más antigua. El cursor conserva el instante de la primera página para que una solicitud que deja de estar pendiente entre páginas no se repita (puede faltar).

Las formas reales de `summary`, `aiText` y `view` de cada operación están en `tests/Unit/Approvals/approval-shapes.json`. Lo genera la prueba de contrato común (`ApprovalShapeContractTests`), que recorre las operaciones del contenedor y falla si una no tiene caso; se regenera con `UPDATE_APPROVAL_SHAPES=1`, que falla si `CI` está definida.

`ApprovalDetail`: `{id, operation, status, summary, aiText?: [{label, value}], requester: {kind, label, clientId?}, createdAt, expiresAt, decidedAt?, decidedBy?: {userName, displayName, isSuperadmin}, rejectedBySuperadmin, view: <DescribeAsync>, viewHash, similarInterrupted?: {id, at}, result?, failureCode?, paramsHash, version, canDecide, canReject, requiresReauthentication}`. `canDecide` es `true` solo para el dueño con la solicitud `Pending`; `canReject`, para el dueño y para el superadmin (Q113); `requiresReauthentication` dice a la PWA que pida la contraseña al aprobar (Q117). `summary`, `aiText`, `label` y los nombres de `view` son texto plano que la PWA nunca interpreta como HTML; `aiText` se muestra aparte, rotulado «texto proporcionado por la IA» (N5).

## 11. Ajustes

Configuración (sección `Approvals`), validada al arrancar:

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `Approvals:Lifetime` | 1 h | 5 min–24 h | Usuario (1 hora); rango: decisión local |
| `Approvals:MaxPendingPerCredential` / `Approvals:MaxPendingPerUser` | 10 / 50 | 1–100 / 1–1000 | Propuesta local |
| `Approvals:ExecutingStaleAfter` | 10 min | 1–60 min | Propuesta local |
| `Approvals:ExecutionTimeout` | 2 min | 10 s–10 min | Propuesta local. El Host no arranca si no es como mucho la mitad de `ExecutingStaleAfter` (N7) |
| `Approvals:RetentionDays` | 90 | 7–3650 | Propuesta local |
| `Approvals:Maintenance:Interval` | 1 min | 10 s–10 min | Propuesta local |

## 12. Seguridad

- **Escalada por aprobación**: el aprobador es el dueño de la credencial y los objetivos están acotados por el alcance de la IA (§6.2, §8). Un usuario con más permisos no puede aprobar la solicitud de la IA de otro.
- **TOCTOU**: parámetros inmutables con hash, `If-Match`, huella de objetivos y revalidación de la credencial (§7).
- **Spam en la bandeja**: límites de pendientes y deduplicación (§6.1); caducidad de 1 hora.
- **Inyección en la bandeja**: el resumen lo genera el servidor con nombres saneados ([mcp.md §5.5](mcp.md#55-textos-de-confirmación-y-resúmenes)); `RequesterLabel` y los nombres se muestran escapados; la PWA no usa `[innerHTML]` (0152).
- **Secretos**: `ShownOnce` solo en la respuesta de la aprobación, con `Cache-Control: no-store`; nunca en `ResultJson`, en la auditoría ni en los logs.
- **Confirmación MRTR**: un solo uso aunque se reinicie el proceso (nonce en BD), firma con Data Protection, ligada a tool, parámetros y credencial (§6.6).
- **Sesiones `Pwa` robadas**: para aprobar una operación sensible (`set_acl`, `issue_token`, `manage_user`, `configure_replication`, y crear o editar Jobs por D1) hace falta además la contraseña, con una prueba de reautenticación de un solo uso ligada a la Sesión y a la solicitud (decisión del usuario del 2026-11-11, resuelve [Q117](../research/05-preguntas-resueltas.md#q117); [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)). Las demás aprobaciones no la piden: lo que ejecutan ya lo podía hacer directamente esa Sesión desde la PWA. El segundo factor queda como evolución futura.
- **Freno de emergencia**: el superadmin puede rechazar las solicitudes de cualquiera sin poder aprobarlas (Q113); rechazar nunca ejecuta nada, se audita y el dueño lo ve en su bandeja.

## 13. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Issue |
|---|---|---|
| Dominio | Máquina de estados (tabla de transiciones permitidas y prohibidas), caducidad, huella de parámetros (propiedad: dos JSON equivalentes dan el mismo hash; cualquier cambio de valor, otro) | 0269 |
| Aplicación | Cada caso de uso con fakes: dueño, superadmin, admin, otra credencial; límites; deduplicación; revalidación (cada fila de §7) | 0271–0274 |
| Integración | Repositorio y transiciones condicionales con PostgreSQL; carreras reales (dos aprobaciones, aprobar y caducar, aprobar y cancelar) con tareas concurrentes; tokens de confirmación con reinicio del proceso | 0270, 0272, 0283 |
| Contrato MCP | Aprobación de extremo a extremo desde una tool; solicitudes como tareas con un cliente con Tasks | 0295, 0307 |
| Aplicación e integración | Reautenticación: prueba ausente, caducada, usada, de otra Sesión o de otra solicitud; catálogo de `RequiresReauthentication` | 0304 |
| Aplicación e integración | Rechazo del superadmin, aviso al dueño y carrera con la aprobación del dueño | 0305 |
| E2E | Bandeja de la PWA, contraseña al aprobar y aviso de rechazo del superadmin | 0297, 0306 |

## 14. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issue [0317](../../issues/09-notificaciones/0317-avisar-de-aprobaciones-pendientes-y-de-su-resultado.md)). Notifications ([notifications.md](notifications.md)) avisa al **dueño** de las solicitudes pendientes (`ApprovalRequested`) y de su resultado cuando no lo decidió él: rechazo del superadmin (Q113), caducidad (`ApprovalExpired`) e interrupción.

- **Cambio aditivo**: `MarkInterruptedApprovals` (§6.5) publica `ApprovalDecided` con `Status = Interrupted` por cada solicitud que marca. Los demás eventos no cambian.
- **Consulta para la reconciliación** (decisión del usuario U1, 2026-11-14, revisión del PR #20; issue [0346](../../issues/09-notificaciones/0346-reconciliar-los-avisos-con-el-estado-vigente-de-los-modulos.md)): `IApprovalsQueries.ListPendingAsync(createdAfter)` en `Approvals.Contracts` (aditiva) → `(ApprovalId, OwnerUserId, Operation, CreatedAt, ExpiresAt)` de las solicitudes `Pending`. Sin parámetros, resumen ni datos de la IA. Notifications la usa para recrear los avisos `approval.pending` perdidos ([notifications.md §7.5](notifications.md#75-reconciliación)).
- El aviso nombra la operación con una etiqueta de un catálogo cerrado de Notifications; **nunca** `Summary`, `AiTextJson`, `RequesterLabel` ni parámetros. El enlace lleva a `/approvals/{id}` y **no permite aprobar** (ADR-0020): aprobar sigue exigiendo la Sesión `Pwa` del dueño y, en las sensibles, la contraseña (ADR-0037).
- La bandeja y su contador (pwa.md §16.2) no cambian; el centro de avisos suma su contador al de la bandeja en la navegación.

## 15. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0359](../../issues/10-export-disco/0359-catalogar-las-tablas-con-secretos-y-excluirlas-del-volcado.md), [0372](../../issues/10-export-disco/0372-definir-los-pasos-de-reinicio-y-reiniciar-identity-y-approvals.md) y [0385](../../issues/10-export-disco/0385-configurar-destinos-del-pc-por-aprobacion-con-configure-replication.md)). El único cambio de contrato es aditivo: la petición de aprobar gana el campo opcional `extraReauthProofs` (revisión del PR #22, U2).

- **`replication.configure`** (la reservada por E8, §3.2): la registra Replication con `IApprovalOperation`, `Kind = ApprovalOnly` y `RequiresReauthentication = true` (lista cerrada de ADR-0037 y 0304, sin cambios). Admite `register`, `update` y `unregister` sobre Destinos de **PCs del dueño** y, si el dueño es superadmin, Destinos del **servidor** de alcance parcial (decisión del usuario U2, revisión del PR #22, resuelve [Q128](../research/05-preguntas-resueltas.md#q128)); se ejecuta al aprobar, en la Sesión `Pwa` del superadmin (ADR-0036). «Servidor completo» se rechaza al pedirla. Si la operación añadiera el volcado, `ExecuteAsync` exige además una prueba `export_dump` (ADR-0037, ADR-0042): Approvals la recibe en la petición de aprobar (campo opcional `extraReauthProofs`, aditivo) y la pasa a la operación, que la consume con `IReauthenticationVerifier` **(decisión local)**. Detalle en [mcp.md §14.3](mcp.md#143-configure_replication).
- La pantalla de detalle de la bandeja (pwa.md §16.2) muestra para esta operación el Dispositivo o «servidor», la etiqueta y el tamaño del disco, las carpetas con sus rutas recortadas, las Versiones, el disparo y el aviso «El disco quedará sin cifrar», sin código nuevo en la bandeja (lo trae `DescribeAsync`).
- **Volcado** (ADR-0042): `ConfirmationNonce` se excluye del volcado. **Columnas permitidas** ([ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3); issue 0359): `ApprovalRequest.ParamsHash` (C1: SHA-256 de `ParamsJson`, que viaja en la misma fila) y `ApprovalRequest.RequesterCredentialId` (C3: id del Token o de la concesión, no la credencial). **Reconstrucción**: paso de reinicio (orden 20) que pasa las solicitudes `Pending` a `Expired` y las `Executing` a `Interrupted`, sin eventos uno a uno (la reconciliación de Notifications ya no las encontrará `Pending`); se audita `approvals.restore.reset` con los recuentos.

## 16. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23; issue [0436](../../issues/11-replica/0436-configurar-vinculos-de-replica-por-aprobacion-con-configure-replication.md)). Sin cambios de contrato en Approvals.

- **`replication.configure`** admite las operaciones `add_binding`, `update_binding` y `remove_binding` sobre **Destinos S3** existentes cuando el dueño de la credencial es superadmin (decisión del usuario: las mismas reglas que E10). `PrepareAsync` comprueba que el Destino existe y no está `Retired`, que cada raíz está en el alcance de la IA y le es legible sin bases, y rechaza el servidor completo (`full_server_not_allowed_for_ai`). `ExecuteAsync` llama a `AddBinding`, `UpdateBinding` o `RemoveBinding` con el dueño en su Sesión `Pwa` (ADR-0036), tras la reautenticación de la aprobación (ADR-0037, ya exigida para `replication.configure`). Si una operación añadiera el volcado, se exigiría además `export_dump` en `extraReauthProofs`, como en E10 (inalcanzable con la regla anterior; defensa en profundidad).
- Las operaciones de E10 (`register`, `update`, `unregister`) solo aceptan Destinos `LocalDisk`: con un Destino S3, `PrepareAsync` responde `target_not_found` (revisión del PR #23, issue 0434).
- Crear Destinos S3, cambiar su conexión o credenciales, el kit, reconectar y borrar lo remoto **no** son operaciones aprobables: solo en la PWA, porque las credenciales y la clave no pueden pasar por una IA **(decisión local)**.
- Huella de objetivos: `(TargetId, Version)` del Destino, `(BindingId, Version)` del vínculo y la de cada raíz.
- La pantalla de detalle de la bandeja muestra el Destino, el host del proveedor, la raíz con su ruta, el modo y la pauta, y el aviso «Se subirá cifrada al proveedor; la IA que lo pide podrá lanzar esta réplica».
