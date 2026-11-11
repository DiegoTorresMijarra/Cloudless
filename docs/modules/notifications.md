# Módulo Notifications

Épica: **E9 Notificaciones** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0020](../adr/0020-notificaciones.md), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md), [0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md), [0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md), [0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md), [0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), [0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) · Issues: [09-notificaciones](../../issues/README.md#e9-notificaciones-09-notificaciones) (0312–0345)

> Este documento es el contrato del módulo Notifications para la épica E9. Las decisiones del usuario de la entrevista de E9 (2026-11-11) se aplican tal cual y se registran en [ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md); [ADR-0020](../adr/0020-notificaciones.md) pasa a `Aceptado`. La credencial con la que el plugin Android consulta los avisos es una decisión del agente, conservadora, en [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) (`Propuesto`, [Q120](../research/04-handoff-especificador.md#preguntas-abiertas)). Lo que no sale de esas decisiones está marcado como **(decisión local)**; las cifras propias, como **propuesta local**. Las preguntas abiertas de E9 son Q119–Q126.

## 1. Responsabilidad y límites

**Notifications** avisa a cada usuario de lo que le importa y por donde él quiere. Gestiona:
- El **catálogo de tipos de aviso** (§2) y a quién va cada uno.
- Los **avisos**: se crean a partir de los eventos de los demás módulos, con plantillas propias, contenido mínimo y un enlace profundo a la PWA; se deduplican, se agregan y se limitan (§7).
- El **centro de avisos** de cada usuario: historial de 30 días con contador de no leídas (§10).
- Los **canales** de cada usuario (Web Push, Android y webhooks), sus **preferencias** por tipo y la **cola de entregas** con reintentos, caducidad y desactivación automática (§8).
- Las **claves VAPID**, las suscripciones Web Push, los secretos de los webhooks y la **política de destinos salientes** contra el SSRF (§8.6).
- El ***feed*** del canal Android que consulta el plugin con la Sesión `Device` (§9).

**No** hace (y dónde se hace):

| Fuera de Notifications | Dónde |
|---|---|
| Decidir que algo ha pasado (Ejecución fallida, cuota, disco lleno…) | El módulo dueño, que publica un evento (Q36). E9 añade algunos eventos en Identity, Storage, Ingest, Backup y Approvals (§4.3) |
| Aprobar, confirmar borrados masivos o cualquier acción | La PWA con la Sesión `Pwa` del usuario. **Ningún aviso permite actuar desde el mensaje** (ADR-0020) |
| Notificaciones locales del motor sobre sus propias Ejecuciones | El plugin Android (E7, [app-android.md §10](app-android.md#10-notificaciones)) |
| Pantallas del centro de avisos y de los canales | PWA ([pwa.md §17](pwa.md#17-ampliaciones-de-e9)) |
| Edición de la lista permitida de destinos privados | Settings, como ajuste de negocio ([settings.md §14](settings.md#14-ampliaciones-de-e9)) |
| Correo, Telegram, UnifiedPush, FCM propio | Fuera del MVP (ADR-0038) |
| Avisos de export y réplica | E10 y E11 añadirán sus tipos al catálogo |

Notifications **consume** eventos y **no ofrece fachadas que decidan nada en otros módulos** (ADR-0022): ningún `Domain` ni `Application` de otro módulo referencia `Notifications.Contracts` (test de arquitectura de 0313).

### Términos del módulo

Se usan los del [glosario](../research/01-glosario.md). Además (añadidos al glosario en E9):

| Término | Definición |
|---|---|
| **Aviso** (*Notice*) | Mensaje mínimo para un usuario sobre algo que ha pasado: tipo, gravedad, título, resumen y enlace profundo. Vive en su centro de avisos |
| **Tipo de aviso** | Clave estable del catálogo (`backup.run_failed`, `approval.pending`…) con sus destinatarios, su plantilla y su preferencia por defecto |
| **Canal de avisos** (*NotificationChannel*) | Destino de un usuario por el que salen sus avisos: una suscripción Web Push de un navegador, el canal Android de un Dispositivo o un webhook (ntfy o JSON firmado) |
| **Centro de avisos** | Lista de avisos de un usuario en la PWA con su contador de no leídas; historial de 30 días |
| **Entrega** (*Delivery*) | Envío de un aviso por un canal, con sus intentos y su estado en la cola |
| **Aviso del sistema** | Aviso sobre la instancia (disco, mantenimiento, Jobs atrasados de cualquiera) que solo reciben los superadmins |
| **Lista permitida** | Direcciones privadas, CGNAT, ULA o de *loopback* (CIDR y puertos) a las que el superadmin deja enviar webhooks |

## 2. Catálogo de tipos de aviso

### 2.1 Tipos

Decisión del usuario: catálogo completo; «Ejecución completada» existe pero **desactivada por defecto**. Gravedad: `Info`, `Warning` o `Critical`. Los textos están en §7.2.

| Tipo | Origen (evento) | Destinatario | Por defecto | Gravedad | Enlace |
|---|---|---|---|---|---|
| `approval.pending` | `ApprovalRequested` (Approvals) | Dueño de la credencial de IA (el único que aprueba, ADR-0036) | Activado | `Warning` | `approval` |
| `approval.result` | `ApprovalDecided` con `DecidedBySuperadmin` o `Status = Interrupted`; `ApprovalExpired` | Dueño | Activado | `Warning` (rechazo del superadmin, interrumpida) / `Info` (caducada) | `approval` |
| `backup.run_failed` | `BackupRunFailed` con `Severity = Error`, o con `EndReason = cancelled_by_superadmin`; `BackupRunCompleted` con `CompletedWithErrors` | Propietario del Dispositivo | Activado | `Warning` | `run` |
| `backup.run_completed` | `BackupRunCompleted` con `Completed` | Propietario del Dispositivo | **Desactivado** (decisión del usuario) | `Info` | `run` |
| `backup.job_overdue` | `BackupJobOverdue` | Propietario del Dispositivo | Activado | `Warning` | `job` |
| `backup.mass_deletion_pending` | `MassDeletionPendingConfirmation` | Propietario del Dispositivo (solo él la ve, Q83) | Activado | `Warning` | `job` |
| `device.relink_required` | `DeviceRelinkRequired` (nuevo, Identity), salvo `Reason = forced_by_owner` | Propietario del Dispositivo | Activado | `Warning` | `devices` |
| `quota.threshold` | `QuotaThresholdReached` (80 % y 100 %) | Ámbito `User`: ese usuario. Ámbito `Space`: el propietario del Espacio | Activado | `Info` (80 %) / `Warning` (100 %) | `files` / `space` |
| `security.password_reset` | `PasswordResetIssued` (nuevo, Identity) | El usuario restablecido | Activado, **obligatorio** en el centro de avisos | `Critical` | `account` |
| `notifications.channel_disabled` | Interno (§8.3) | Dueño del canal | **Obligatorio**, solo centro de avisos | `Warning` | `notification-settings` |
| `notifications.digest` | Interno (§7.4) | Usuario que superó su límite | Siempre que haya avisos retenidos | `Info` | `inbox` |
| `system.disk_low` | `BlobStoreCapacityLow` (Storage) y `StagingCapacityLow` (Ingest), nuevos | **Superadmins** activos | Activado | `Critical` | `health` |
| `system.maintenance_failed` | `StorageMaintenanceFailed`, `IngestMaintenanceFailed`, `BackupMaintenanceFailed` (nuevos) | Superadmins | Activado | `Warning` | `health` |
| `system.backups_overdue` | `BackupJobOverdue` de cualquier Dispositivo, agregado | Superadmins | Activado | `Warning` | `health` |
| `notifications.test` | «Probar» un canal | Dueño del canal (solo ese canal) | - | `Info` | `notification-settings` |

**Qué no se avisa (decisión local)**: el resultado de una aprobación que decidió el propio dueño (`Succeeded`, `Failed`, su rechazo; ya lo ve en la respuesta de la PWA); una Ejecución cancelada por el propio usuario o cortada por `max_duration` (`Severity = Warning`, la siguiente continúa); forzar la revinculación desde la PWA (lo hizo el propio dueño, Q69); el restablecimiento que un superadmin se hace a sí mismo.

### 2.2 Destinatarios por rol

| Rol o relación | Recibe | No recibe |
|---|---|---|
| Cualquier usuario | Sus aprobaciones, los avisos de sus Dispositivos, su cuota y la de sus Espacios, sus avisos de seguridad y de sus canales | Nada de otros usuarios |
| Propietario de un Espacio | `quota.threshold` del Espacio | - |
| Admin gestor (asignaciones de E3) | Lo mismo que cualquier usuario | Avisos de los usuarios o Espacios que tiene asignados **(decisión local, [Q123](../research/04-handoff-especificador.md#preguntas-abiertas))**: los ve en la PWA (cuotas, auditoría) |
| Superadmin | Lo suyo más los tipos `system.*` | Avisos personales de otros usuarios; nombres de ficheros, rutas o nombres de Dispositivos ajenos (los `system.*` solo llevan recuentos) |

Los destinatarios se resuelven **al crear el aviso**: un superadmin degradado deja de recibir `system.*` desde ese momento y sus canales pierden esos tipos (`UserRoleChanged`, §7.1). Un usuario desactivado no recibe nada.

### 2.3 Preferencias

Dos niveles (decisión del usuario: «por usuario y por tipo de evento»; mecanismo: **decisión local**):
- **Por usuario y tipo** (`TypePreference`): si el aviso se crea o no. Por defecto, la columna «Por defecto» de §2.1. Los obligatorios no se pueden desactivar (`400 notification_type_mandatory`). Los `system.*` solo los ve y los cambia un superadmin (`400 notification_type_not_allowed` para el resto).
- **Por canal y tipo** (`NotificationChannel.EnabledTypes`): por qué canales sale. Un canal nuevo nace con los tipos activados del usuario, salvo `backup.run_completed`; `notifications.channel_disabled` nunca sale por canales externos.

## 3. Modelo de datos

Esquema PostgreSQL `notifications` (ADR-0006, migraciones propias). Identificadores `uuid` v7; fechas UTC.

### 3.1 Tablas

```
TypePreference(UserId, Type, Enabled, UpdatedAt)                    -- PK (UserId, Type); sin fila = valor por defecto
UserNotificationState(UserId PK, PreferencesVersion int, SuppressedSince?, SuppressedCount int)

NotificationChannel(Id, UserId, Kind{WebPush|Android|Webhook}, Name, EnabledTypes text[],
                    State{Active|Disabled}, DisabledReason?{too_many_failures|user_deactivated|by_user|destination_not_allowed},
                    DisabledAt?, ConsecutiveFailedDeliveries int, LastDeliveredAt?, LastFailureAt?, LastFailureCode?,
                    HideNames bool, CreatedAt, UpdatedAt, Version int)
     -- índice (UserId, Kind); como mucho MaxWebPushChannels/MaxWebhookChannels por usuario (§13)

WebPushSubscription(ChannelId PK/FK, Endpoint, EndpointHash UNIQUE, EndpointHost, P256dh, Auth,
                    VapidKeyId, SessionId, Label, ExpirationTime?, LastSeenAt)
     -- Endpoint, P256dh y Auth protegidos con Data Protection; EndpointHash = SHA-256 del endpoint (unicidad sin leerlo)
AndroidChannel(ChannelId PK/FK, DeviceId UNIQUE)
WebhookChannel(ChannelId PK/FK, Format{Ntfy|Json}, UrlProtected, DestinationHost, DestinationPort, DisplayUrl,
               NtfyTokenProtected?, SecretProtected?, SecretCreatedAt?, PreviousSecretProtected?, PreviousSecretValidUntil?)
     -- DisplayUrl: esquema, host, puerto y la ruta enmascarada («https://ntfy.sh/…»)

Notice(Id, RecipientUserId, Type, Severity, GroupKey, SourceKey UNIQUE, Title, Body, Link jsonb {route, params},
       Count int, DataJson jsonb, CreatedAt, UpdatedAt, LastNotifiedAt?, ReadAt?, ExpiresAt)
     -- SourceKey: clave del evento de origen por destinatario (p. ej. "ApprovalRequested:<id>:<user>"); hace idempotente el manejador
     -- GroupKey: clave de agregación (§7.4); índice (RecipientUserId, GroupKey) WHERE ReadAt IS NULL
     -- índices (RecipientUserId, CreatedAt DESC), (RecipientUserId) WHERE ReadAt IS NULL, (ExpiresAt)

Delivery(Id, NoticeId, ChannelId, State, Attempts int, NextAttemptAt, LeaseUntil?, LeaseOwner?,
         LastErrorCode?, LastHttpStatus?, CreatedAt, FinishedAt?, ExpiresAt)
     -- índice (State, NextAttemptAt) WHERE State = 'Pending'; (ChannelId, State)

VapidKey(Id, PublicKey, PrivateKeyProtected, State{Active|Retiring|Retired}, CreatedAt, RetiringSince?)
```

- El estado de los episodios de disco casi lleno no vive aquí: lo guarda el módulo que publica el evento (§4.3).

- Los secretos (`*Protected`) se protegen con Data Protection, propósito `DeviceCloud.Notifications.v1.<campo>` **(decisión local)**; el anillo vive en PostgreSQL (Q28). Si no se pueden desproteger (anillo perdido), el canal pasa a `Disabled(secret_unreadable)` y el usuario lo vuelve a configurar.
- `Notice.DataJson` solo guarda identificadores y números (ids de solicitud, Job, Ejecución, Dispositivo, Espacio; recuentos), nunca nombres de ficheros ni rutas.

### 3.2 Estados de una entrega

```
Pending ──envío──▶ Sending ──2xx──▶ Delivered
   ▲                 │ ├─error reintentable──▶ Pending (NextAttemptAt con espera creciente)
   └──lease vencido──┘ ├─error definitivo──▶ Failed(code)
                       └─410/404 Web Push──▶ Gone (borra la suscripción)
Pending ──ExpiresAt──▶ Expired          Pending ──canal desactivado o borrado──▶ Dropped
Available (Android) ──ack──▶ Delivered · ──ExpiresAt──▶ Expired
```

## 4. Puertos

### 4.1 Puertos de salida (en `DeviceCloud.Notifications.Application`)

```csharp
public interface INotificationChannel                    // uno por Kind enviado por el servidor (WebPush, Webhook)
{
    ChannelKind Kind { get; }
    Task<SendResult> SendAsync(ChannelSendRequest request, CancellationToken ct);
}
public sealed record ChannelSendRequest(Guid DeliveryId, Guid ChannelId, ChannelTarget Target, RenderedNotice Notice, DateTimeOffset ExpiresAt);
public sealed record RenderedNotice(string Type, NoticeSeverity Severity, string Title, string Body,
                                    NoticeLink Link, string Topic, int Count, DateTimeOffset CreatedAt);
public abstract record SendResult
{
    public sealed record Delivered : SendResult;
    public sealed record Retry(string Code, int? HttpStatus, TimeSpan? RetryAfter) : SendResult;
    public sealed record Failed(string Code, int? HttpStatus) : SendResult;          // definitivo
    public sealed record SubscriptionGone : SendResult;                               // Web Push 404/410
}

public interface IOutboundDestinationPolicy              // la implementa el servicio de dominio OutboundDestinationPolicy (0314); el adaptador HTTP la llama al conectar
{
    UrlCheck CheckUrl(string url, DestinationPurpose purpose);                       // Webhook | WebPush
    AddressCheck CheckAddress(IPAddress address, int port, DestinationPurpose purpose, AllowlistSnapshot allowlist);
}
public interface INotificationsSettings { NotificationsSettings Current { get; } } // configuración + lista permitida (Settings)
public interface IVapidKeyStore { Task<VapidKey> GetActiveAsync(CancellationToken ct); /* rotar, retirar */ }
public interface ISecretProtector { string Protect(string purpose, string value); string? Unprotect(string purpose, string protectedValue); }
// Persistencia (0313): INoticeRepository, IChannelRepository, IDeliveryStore (reclamo con lease), ITypePreferenceRepository
public interface IDispatchSignal { void Wake(); }        // despierta al despachador tras crear entregas
```

### 4.2 Contratos públicos (`DeviceCloud.Notifications.Contracts`)

Solo DTOs de los casos de uso para los adaptadores de entrada (API y Jobs). **Sin fachadas para otros módulos** y sin eventos publicados en el MVP **(decisión local)**.

### 4.3 Fachadas y eventos de otros módulos que usa Notifications

| Módulo | Qué usa | Para qué |
|---|---|---|
| Identity | `IIdentityQueries` (`GetUserSummaryAsync`, `GetDeviceSummaryAsync`, `ListUsersAsync` por rol y estado, `IsSessionActiveAsync`); eventos `UserDeactivated`, `UserReactivated`, `UserRoleChanged`, `DeviceRevoked` y los **nuevos** `DeviceRelinkRequired` y `PasswordResetIssued` ([identity.md §16](identity.md#16-ampliaciones-de-e9)) | Destinatarios, nombre del Dispositivo, superadmins, Sesión de la suscripción |
| Storage | `IStorageQueries` (resumen del Espacio: propietario, nombre, nodo raíz); eventos `QuotaThresholdReached` y los **nuevos** `BlobStoreCapacityLow` y `StorageMaintenanceFailed` ([storage.md §15](storage.md#15-ampliaciones-de-e9)) | Cuotas y avisos del sistema |
| Ingest | Eventos **nuevos** `StagingCapacityLow` e `IngestMaintenanceFailed` ([ingest.md §13](ingest.md#13-ampliaciones-de-e9)) | Avisos del sistema |
| Backup | Eventos `BackupRunCompleted`, `BackupRunFailed`, `BackupJobOverdue`, `MassDeletionPendingConfirmation` y el **nuevo** `BackupMaintenanceFailed` ([backup.md §18](backup.md#18-ampliaciones-de-e9)) | Avisos de backup |
| Approvals | Eventos `ApprovalRequested`, `ApprovalDecided` (también con `Interrupted`, aditivo) y `ApprovalExpired` ([approvals.md §14](approvals.md#14-ampliaciones-de-e9)) | Avisos de aprobación |
| Settings | `ISettingsReader` y `ISettingCatalogContribution` | Lista permitida ([settings.md §14](settings.md#14-ampliaciones-de-e9)) |
| Audit | `IAuditLog` | §12 |

`Notifications.Application` referencia solo esos `Contracts` (regla de arquitectura de 0313). La etiqueta legible de una operación aprobable (`storage.trash_node` → «enviar a la papelera») sale de un **catálogo cerrado propio** de Notifications, no de Approvals ni de la IA **(decisión local)**; una operación sin etiqueta se muestra como «una operación».

## 5. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Notifications.Infrastructure` | repositorios, `IDeliveryStore`, `IVapidKeyStore` | Esquema `notifications`; reclamo de entregas con `FOR UPDATE SKIP LOCKED` |
| Protección de secretos | `DeviceCloud.Notifications.Infrastructure` | `ISecretProtector` | `IDataProtectionProvider` (anillo en PostgreSQL, Q28) |
| Ajustes | `DeviceCloud.Notifications.Infrastructure` | `INotificationsSettings` | Configuración (sección `Notifications`) + lista permitida desde Settings |
| Manejadores de eventos | `DeviceCloud.Notifications.Infrastructure` | `I<Modulo>EventHandler<T>` | Llaman a `RecordNotice`; idempotentes por `SourceKey` |
| **HTTP saliente**: Web Push y webhooks | `DeviceCloud.Adapters.Notifications.Http` (proyecto nuevo, nombre según la convención `DeviceCloud.Adapters.<Puerto>.<Impl>`) | `INotificationChannel` (WebPush, Webhook) | `SocketsHttpHandler` con `ConnectCallback` que resuelve, valida con `IOutboundDestinationPolicy` y conecta a la IP validada; `UseProxy = false`, `AllowAutoRedirect = false` (§8.6). Web Push con RFC 8291/8292 sobre primitivas de .NET, sin dependencia nueva ([Q119](../research/04-handoff-especificador.md#preguntas-abiertas)) |
| API REST | `DeviceCloud.Api` | casos de uso | §11 |
| Despachador y trabajos | `DeviceCloud.Jobs` | casos de uso | `BackgroundService`; §8.1 y §13 |

El canal **Android** no tiene adaptador saliente: es una entrega que el plugin recoge (§9).

## 6. Casos de uso

Todos los de usuario exigen **Sesión `Pwa`** (`403 interactive_session_required` a Tokens, Sesiones `OAuthClient` y `Device`; ADR-0025) y actúan solo sobre **lo del propio usuario**: un canal o un aviso de otro usuario responde `404` (también para el superadmin, que no gestiona canales ajenos), auditado como `notifications.access.denied`. Ninguna tool MCP los expone.

| Caso de uso | Entrada | Salida | Errores | Permiso |
|---|---|---|---|---|
| `RecordNotice` | tipo, destinatario(s), datos, `SourceKey` | avisos y entregas | - (se registran en log) | Sistema (manejadores) |
| `ListInbox` / `GetInboxSummary` | `cursor`, `unreadOnly` | avisos / `{unread}` | - | Usuario |
| `MarkNoticeRead` / `MarkAllNoticesRead` | `id` / `upTo` | - | `notice_not_found` | Usuario |
| `GetPreferences` / `UpdatePreferences` | `[{type, enabled}]`, `If-Match` | versión | `notification_type_mandatory`, `notification_type_not_allowed`, `preferences_version_mismatch` (412), `preferences_version_required` (428) | Usuario (los `system.*`, superadmin) |
| `ListChannels` | - | canales sin secretos | - | Usuario |
| `UpdateChannel` | `name?`, `enabledTypes?`, `hideNames?`, `enabled?`, `If-Match` | versión | `channel_not_found`, `notification_type_not_allowed`, `channel_version_mismatch`, `channel_version_required`, `invalid_channel_name` | Dueño |
| `DeleteChannel` | `id` | - | `channel_not_found` | Dueño |
| `TestChannel` | `id` | `202` | `channel_not_found`, `channel_disabled`, `channel_test_rate_limited` (429) | Dueño |
| `CreateWebhookChannel` | `name`, `format`, `url`, `ntfyAccessToken?`, `enabledTypes?` | canal y, en `json`, el **secreto una vez** | `invalid_webhook_url`, `webhook_destination_not_allowed` (con `reason`), `channel_limit_reached` | Usuario |
| `UpdateWebhookDestination` | `url`, `ntfyAccessToken?`, `If-Match` | versión | los de alta | Dueño |
| `RotateWebhookSecret` | `id` | secreto nuevo una vez, `previousValidUntil` | `channel_not_found`, `webhook_not_signed` (ntfy) | Dueño |
| `GetVapidPublicKey` | - | `{publicKey, keyId}` | - | Usuario |
| `RegisterWebPush` | `endpoint`, `keys`, `expirationTime?`, `label?` | canal (idempotente por *endpoint*) | `invalid_push_subscription` (con `reason`), `channel_limit_reached` | Usuario |
| `UnregisterWebPush` | `endpoint` | - (idempotente) | - | Usuario |
| `CreateAndroidChannel` | `deviceId`, `enabledTypes?` | canal | `device_not_found` (no existe o no es suyo), `device_not_android`, `device_not_active`, `channel_already_exists` | Usuario dueño del Dispositivo |
| `GetDeviceFeed` / `AckDeviceFeed` | `after?` / `deliveryIds` | entregas mínimas | `device_session_required` (403), `429` | **Sesión `Device`** (§9) |
| `RotateVapidKey` | confirmación | clave nueva | `superadmin_required` | Superadmin en `Pwa` |
| `GetNotificationStats` | - | recuentos por tipo de canal y estado, sin URLs ni usuarios | `superadmin_required` | Superadmin en `Pwa` |
| `DispatchDeliveries`, `ExpireDeliveries`, `PurgeNotices`, `PurgeDeliveries`, `RetireVapidKeys`, `PurgeStaleWebPush`, `SendDigests` | - | estadísticas | - | Sistema |

## 7. Registro de avisos

### 7.1 Suscripción a los eventos

- Manejadores `I<Modulo>EventHandler<T>` (mecanismo de Q36): se ejecutan en proceso, **tras el commit** del caso de uso de origen. Solo escriben en la base de datos (aviso y entregas en **una** transacción) y despiertan al despachador; nunca hacen HTTP **(decisión local)**. Si fallan, se registra y el caso de uso de origen no se entera.
- **Idempotentes**: `SourceKey` único por evento y destinatario; un evento repetido no duplica.
- **Sin reconciliación**: si el proceso cae entre el commit de origen y el despacho, el aviso se pierde, igual que Backup decidió para sus eventos («como mucho una vez», N8 de E4) **(decisión local)**. Lo que importa sigue visible en la PWA (bandeja de aprobaciones, panel de salud, Jobs).
- Reacciones sin aviso (`IIdentityEventHandler`): `UserDeactivated` → canales `Disabled(user_deactivated)` y entregas pendientes `Dropped` (al reactivar no se reactivan solos); `UserRoleChanged` saliendo de superadmin → se quitan los `system.*` de sus canales y preferencias; `DeviceRevoked` → se borra el canal Android de ese Dispositivo.

### 7.2 Plantillas, saneado y contenido

Decisión del usuario: **contenido mínimo y con enlace**. Los textos los genera el servidor con plantillas en español (`@angular/localize` no aplica; ficheros de recursos del servidor) **(decisión local)**:

| Tipo | Título | Resumen |
|---|---|---|
| `approval.pending` | «Aprobación pendiente» | «Una IA pide «{operación}». Decide en Device Cloud antes de 1 hora.» · agregado: «Tienes {n} solicitudes de aprobación pendientes» |
| `approval.result` | «Solicitud rechazada» / «Solicitud caducada» / «Resultado desconocido» | «El superadmin rechazó una solicitud de tu IA («{operación}»)» / «Una solicitud de tu IA caducó sin decidirse» / «No sabemos si se completó una operación aprobada: compruébalo» |
| `backup.run_failed` | «Backup fallido» / «Backup con errores» | «Backup de {dispositivo} fallido: {motivo}» / «Backup de {dispositivo} con errores: {n} errores» · repetido: «{k} backups seguidos de {dispositivo} con problemas» |
| `backup.run_completed` | «Backup completado» | «Backup de {dispositivo} completado: {n} ficheros nuevos» |
| `backup.job_overdue` | «Backup atrasado» | «El backup de {dispositivo} lleva {d} días sin completarse» |
| `backup.mass_deletion_pending` | «Borrados por confirmar» | «{n} borrados del backup de {dispositivo} esperan tu confirmación en Device Cloud» |
| `device.relink_required` | «Hay que revincular» | «{dispositivo} necesita volver a vincularse» |
| `quota.threshold` | «Cuota al {p} %» | «Has usado el {p} % de tu cuota» / «El Espacio {espacio} ha llegado al {p} % de su cuota» |
| `security.password_reset` | «Restablecimiento de contraseña» | «Un administrador ha generado un enlace para restablecer tu contraseña. Si no lo esperabas, avisa al superadmin.» / recuperación fuera de banda: «Se ha usado la recuperación de acceso de tu cuenta» |
| `notifications.channel_disabled` | «Canal desactivado» | «Se desactivó el canal {canal} tras {n} entregas fallidas seguidas» |
| `notifications.digest` | «Avisos nuevos» | «Tienes {n} avisos nuevos en Device Cloud» |
| `system.disk_low` | «Poco espacio en disco» | «Queda poco espacio en el {almacén de Blobs \| staging}: {libre} libres ({p} %)» |
| `system.maintenance_failed` | «Mantenimiento fallido» | «Falló el trabajo {trabajo} de {módulo}» |
| `system.backups_overdue` | «Backups atrasados» | «{n} Jobs atrasados en {m} Dispositivos» |
| `notifications.test` | «Prueba de Device Cloud» | «Si ves esto, el canal funciona» |

Reglas:
- **Variables**: solo `{dispositivo}` (nombre del Dispositivo), `{espacio}` (nombre del Espacio), `{canal}` (nombre del canal), etiquetas de catálogos cerrados (`{operación}`, `{motivo}` de `EndReason`, `{trabajo}`, `{módulo}`) y números. **Nunca** nombres de ficheros o carpetas, rutas, `clientPath`, nombres de Jobs ni de orígenes (los puede escribir una IA, N5 de E8), `RequesterLabel`, `aiText`, nombres de usuario de otros ni contenido.
- **Saneado** de las variables de texto con `DisplayText.Sanitize` de E8 ([mcp.md §5.5](mcp.md#55-textos-de-confirmación-y-resúmenes)): sin controles, bidireccionales ni anchura cero, saltos de línea a espacio, recorte a 40 grafemas (**propuesta local**) y entre comillas angulares. Título ≤ 80 y resumen ≤ 200 caracteres tras rellenar (**propuesta local**).
- Con `HideNames` en el canal (§8.5), `{dispositivo}`, `{espacio}` y `{canal}` se sustituyen por «un Dispositivo», «un Espacio», «un canal» al **enviar** por ese canal ([Q126](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Escapado por formato**: el texto viaja siempre como dato (JSON serializado con `System.Text.Json`, `markdown: false` en ntfy, `Notification` del navegador y de Android como texto plano, interpolación de Angular en la PWA). Ninguna plantilla se evalúa con datos del usuario (sin `string.Format` sobre texto ajeno: las variables se insertan por nombre en una plantilla fija).
- **`system.*`** sin nombres de Dispositivos, usuarios ni Espacios: solo recuentos y el enlace al panel de salud **(decisión local)**.

### 7.3 Enlaces profundos

Lista cerrada (`NoticeLink.Route`) con parámetros UUID validados **(decisión local)**. El enlace es una **ruta de la PWA sin consulta ni fragmento** y nunca lleva tokens, tickets ni códigos: abrirlo pide iniciar sesión como cualquier otra ruta.

| Ruta | Ruta de la PWA | Ruta del plugin Android |
|---|---|---|
| `approval` | `/approvals/{approvalId}` | `approval` |
| `approvals` | `/approvals` | `approvals` |
| `run` | `/runs/{runId}` | `job-runs` (con `runId`) |
| `job` | `/jobs/{jobId}` | `pending-deletions` / `job-runs` (con `jobId`) |
| `devices` | `/devices` | `relink` |
| `files` | `/files` | `files` |
| `space` | `/files/{rootNodeId}` | `files` (con `nodeId`) |
| `account` | `/account` | `account` |
| `health` | `/admin/health` | `health` |
| `notification-settings` | `/account/notifications` | `notification-settings` |
| `inbox` | `/notifications` | `inbox` |

Webhooks: URL absoluta con la `PublicUrl` canónica (identity.md §8). Web Push: ruta relativa en `data.onActionClick.default` con `navigateLastFocusedOrOpen` (la resuelve el *service worker* de Angular respecto a su ámbito); nunca `sendRequest` ni URLs de otro origen.

### 7.4 Deduplicación, agregación y límites

- **Deduplicación** por `SourceKey` (§3.1).
- **Agregación** por `GroupKey` mientras el aviso anterior del grupo **no está leído**: en vez de otro aviso, se actualiza el existente (`Count`, resumen, `UpdatedAt`) y solo se crean entregas nuevas si pasó `RenotifyAfter` desde `LastNotifiedAt` **(propuestas locales)**:

| Tipo | `GroupKey` | `RenotifyAfter` |
|---|---|---|
| `approval.pending` | por usuario, ventana de 5 min | 5 min |
| `backup.run_failed` | por Job | 24 h; una Ejecución correcta del Job cierra el grupo (`ReadAt` no cambia; el siguiente fallo abre otro) |
| `backup.run_completed` | por Job | 1 h |
| `backup.job_overdue` | por Job y episodio (`OverdueSince`) | - |
| `quota.threshold` | por ámbito y umbral | - (Storage ya avisa una vez por cruce) |
| `system.disk_low` | por almacén y episodio | 24 h |
| `system.maintenance_failed` | por módulo y trabajo | 24 h |
| `system.backups_overdue` | por superadmin, ventana de 1 h | 24 h |

- **Tope por usuario**: como mucho `MaxExternalDeliveriesPerUserPerHour` (30, **propuesta local**) avisos con entregas externas por hora. Pasado el tope, los avisos solo van al centro de avisos (`UserNotificationState.SuppressedCount`) y `SendDigests` (cada 15 min) envía un único `notifications.digest` por los canales cuando vuelve a haber margen.
- **Tope por canal**: `MaxDeliveriesPerChannelPerHour` (60, **propuesta local**); el exceso se pospone a la hora siguiente.
- **Tormenta de eventos**: el manejador hace una inserción idempotente y barata; la agregación por `GroupKey` y los dos topes acotan lo que sale. Un `TopicId` estable por grupo (§8.4) permite al servicio push sustituir lo no entregado.

## 8. Envío

### 8.1 Cola y despachador

- `DispatchNotifications` (`BackgroundService` en `DeviceCloud.Jobs`): cada 5 s o al recibir `IDispatchSignal.Wake()`, reclama hasta 50 entregas `Pending` con `NextAttemptAt ≤ ahora` (`FOR UPDATE SKIP LOCKED`), las pasa a `Sending` con `LeaseUntil = ahora + 2 min` y las envía con concurrencia 4 y como mucho 2 a la vez por host de destino **(propuestas locales)**.
- Al arrancar y cada minuto, las `Sending` con el *lease* vencido vuelven a `Pending` (el proceso cayó a mitad). Por eso la entrega es **al menos una vez**: el receptor deduplica con `DeviceCloud-Delivery` (webhooks) y el servicio push con el `Topic`.
- Antes de cada envío se relee el canal: si ya no está `Active`, la entrega pasa a `Dropped`; en Web Push, si la Sesión `Pwa` de la suscripción ya no está activa (`IsSessionActiveAsync`), se borra la suscripción y la entrega queda `Dropped` ([Q124](../research/04-handoff-especificador.md#preguntas-abiertas)).

### 8.2 Reintentos

- **Reintentables**: errores de red y DNS, tiempo agotado, `408`, `425`, `429` y `5xx`. Espera `min(30 s × 2^(n−1), 30 min)` con ±20 % de azar; `Retry-After` se respeta hasta 30 min **(propuestas locales)**.
- **Definitivos**: el resto de `4xx`, `3xx` (`redirect_not_allowed`), destino no permitido (`destination_not_allowed`), TLS inválido (`tls_failed`), carga demasiado grande.
- **Caducidad**: `ExpiresAt` = `CreatedAt` + `DeliveryMaxAge` (6 h, **propuesta local**: «unas horas»); en `approval.pending`, como mucho la caducidad de la solicitud. Vencida → `Expired`.

### 8.3 Desactivación automática

`ConsecutiveFailedDeliveries` cuenta las entregas que acaban `Failed` o `Expired`; una `Delivered` lo pone a 0. Al llegar a `ChannelDisableAfterFailures` (5, **propuesta local**): el canal pasa a `Disabled(too_many_failures)`, sus entregas pendientes a `Dropped`, se crea `notifications.channel_disabled` (solo en el centro de avisos) y se audita `notifications.channel.auto_disabled`. El usuario lo reactiva desde la PWA, que ofrece «Probar» antes. Las entregas Android no cuentan (§9).

### 8.4 Web Push

- **Claves VAPID** (P-256): se generan al arrancar si no hay una `Active`; la privada se guarda protegida (§3.1). `GET /api/notifications/web-push/key` devuelve la pública (base64url sin relleno) y su id.
- **Rotación** (superadmin, Sesión `Pwa`): crea una clave `Active` nueva; la anterior pasa a `Retiring` y se sigue usando para las suscripciones creadas con ella durante `VapidRetiringDays` (30, **propuesta local**). La PWA compara al arrancar la clave de su suscripción (`options.applicationServerKey`) con la actual y, si difieren, se da de baja y se vuelve a suscribir; también atiende `SwPush.pushSubscriptionChanges`. Pasado el plazo, `RetireVapidKeys` borra las suscripciones que siguen con la clave retirada. Se audita `notifications.vapid.rotated`.
- **Suscripción**: `PUT /api/notifications/channels/web-push` con la `PushSubscription` del navegador. Validación:
  - `endpoint`: `https`, puerto 443, host cuyo sufijo está en `Notifications:WebPush:AllowedEndpointHosts` (**configuración**; por defecto `fcm.googleapis.com`, `updates.push.services.mozilla.com`, `notify.windows.com`, `push.apple.com`; [Q122](../research/04-handoff-especificador.md#preguntas-abiertas)) y política de destinos con propósito `WebPush` (solo direcciones públicas; la lista permitida no aplica). ≤ 2048 caracteres.
  - `p256dh`: punto P-256 sin comprimir válido (65 bytes); `auth`: 16 bytes. Si no, `400 invalid_push_subscription` con `reason` (`endpoint_not_allowed`, `invalid_keys`).
  - La suscripción queda ligada al **usuario y a la Sesión `Pwa`** que la registra (Q124). Si el mismo `endpoint` ya existe (el mismo navegador), se **traspasa** a la Sesión actual y, si era de otro usuario, se borra la de aquel: un navegador recibe los avisos solo de quien inició sesión en él la última vez **(decisión local)**. Una suscripción de otro usuario nunca se puede borrar ni leer por id.
  - Al cerrar sesión, la PWA llama a `POST /api/notifications/channels/web-push/unregister` y a `SwPush.unsubscribe()`.
- **Envío**: cifrado `aes128gcm` (RFC 8291) y cabecera `Authorization: vapid t=<JWT>, k=<clave>` (RFC 8292) con `aud` = origen del *endpoint*, `exp` ≤ 12 h y `sub` = `Notifications:WebPush:Subject` (configuración; por defecto la `PublicUrl` canónica, `https:` o `mailto:`). Cabeceras `TTL` (segundos hasta `ExpiresAt`), `Urgency` (`high` para `Critical` y `approval.pending`, `normal` el resto) y `Topic` (≤ 32 caracteres base64url: hash del `GroupKey`). Carga útil ≤ 2 KiB con el formato del *service worker* de Angular: `{"notification": {"title", "body", "tag", "data": {"noticeId", "onActionClick": {"default": {"operation": "navigateLastFocusedOrOpen", "url": "/approvals/…"}}}}}`, sin `actions` ni `sendRequest`, `requireInteraction` solo en `Critical` **(decisión local)**.
- **Respuestas**: `201`/`2xx` → `Delivered`; `404`/`410` → `Gone` (se borra la suscripción, sin contar como fallo); `413` → `Failed(payload_too_large)`; el resto según §8.2. El cuerpo de la respuesta se lee como mucho 4 KiB y se descarta.
- `PurgeStaleWebPush` (diario): suscripciones con `ExpirationTime` vencido o sin `LastSeenAt` (la PWA lo renueva al arrancar) en `WebPushStaleDays` (90, **propuesta local**).
- En el APK no hay *service worker* (E7): el móvil usa el canal Android (§9). Safari en iOS solo admite Web Push con la PWA instalada.

### 8.5 Webhooks

- **Alta** (`POST /api/notifications/channels/webhooks`): `format` = `ntfy` o `json`; `url` validada con la política de destinos (§8.6) **al guardar**, para dar el error al momento, y **otra vez en cada envío**, que es la que manda. Errores: `400 invalid_webhook_url` (`reason`: `not_absolute`, `not_https`, `userinfo_not_allowed`, `fragment_not_allowed`, `invalid_host`, `non_canonical_ip`, `too_long`) y `400 webhook_destination_not_allowed` (`reason`: `private_address_not_allowlisted`, `forbidden_address`, `port_not_allowed`, `dns_failed`). Los motivos no incluyen las direcciones resueltas **(decisión local)**.
- La URL, el token de ntfy y el secreto se guardan protegidos; la API solo devuelve `DisplayUrl` (esquema, host, puerto y «/…»). Nunca van a logs ni a la auditoría (solo el host).
- **ntfy**: `POST` a la raíz del servidor de ntfy con JSON `{topic, title, message, priority, tags, click, markdown: false}`, donde `topic` es el último segmento de la URL configurada (`https://ntfy.sh/mi-tema`) y `click` el enlace profundo; prioridad 5 (`Critical`), 4 (`Warning`), 3 (`Info`); `Authorization: Bearer <token>` si el tema está protegido. Sin `actions` (nunca aprobar desde el mensaje).
- **JSON genérico firmado**: `POST` a la URL con `Content-Type: application/json` y cuerpo `{"version": 1, "deliveryId", "noticeId", "type", "severity", "title", "body", "link", "count", "createdAt"}`. Cabeceras:
  - `DeviceCloud-Delivery: <deliveryId>` (igual en los reintentos: el receptor deduplica con ella);
  - `DeviceCloud-Event: <tipo>`;
  - `DeviceCloud-Signature: t=<segundos Unix>,v1=<hex>` con `v1 = HMAC-SHA256(secreto, "<t>.<deliveryId>.<cuerpo>")`; cada intento lleva su `t`. Durante el solape de una rotación lleva **dos** `v1` (nueva y anterior).
  - El receptor debe rechazar `t` con más de 5 minutos de diferencia y los `deliveryId` repetidos (protección contra la repetición; documentado en la pantalla del canal).
- **Secreto**: 32 bytes aleatorios generados por el servidor, mostrado **una vez** como `dc_whs_<base64url>` con `Cache-Control: no-store`. **Rotación** con solape de `WebhookSecretOverlap` (24 h, **propuesta local**): el nuevo se muestra una vez y el anterior sigue firmando en paralelo hasta `PreviousSecretValidUntil`. Auditada `notifications.webhook.secret_rotated`.
- **Gotify** no acepta este JSON sin un intermediario (Home Assistant u otro) ([Q125](../research/04-handoff-especificador.md#preguntas-abiertas)). Home Assistant: *webhook trigger* con la URL `https://…/api/webhook/<id>`.
- **`HideNames`** por canal (§7.2), desactivado por defecto ([Q126](../research/04-handoff-especificador.md#preguntas-abiertas)).

### 8.6 Destinos salientes (SSRF)

Decisión del usuario (ADR-0038): por defecto solo `https` públicos; privados, locales o *loopback* solo con la **lista permitida** del superadmin; DNS validado en cada envío; sin redirecciones. Reglas **(detalle: decisión local)**, en el dominio (`OutboundDestinationPolicy`, 0314):

**URL**
- Absoluta, esquema `https` ([Q121](../research/04-handoff-especificador.md#preguntas-abiertas)); sin `user:pass@` ni fragmento; ≤ 2048 caracteres.
- Host: nombre DNS válido (IDN convertido a *punycode*, sin punto final) o IP literal **canónica** (IPv4 en cuatro decimales sin ceros a la izquierda; IPv6 entre corchetes). Se rechazan las formas `2130706433`, `0x7f.1`, `017.0.0.1` y similares (`non_canonical_ip`).
- Puerto: el de la URL o 443.

**Direcciones** (se evalúan **todas** las que devuelve el DNS; si alguna no se admite, se rechaza el envío entero, para que una respuesta mixta no cuele una privada)

| Clase | Rangos | ¿Se admite? |
|---|---|---|
| Pública | El resto de la unidifusión global | Sí, solo en los puertos `Notifications:Webhook:PublicPorts` (por defecto 443) |
| Privada y local | `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `100.64.0.0/10` (CGNAT, Tailscale), `fc00::/7` (ULA), `127.0.0.0/8` y `::1` (*loopback*) | Solo si una entrada de la lista permitida la contiene **y** el puerto está en sus puertos |
| Nunca | `0.0.0.0/8`, `::/128`, `255.255.255.255/32`, multidifusión (`224.0.0.0/4`, `ff00::/8`), enlace local (`169.254.0.0/16`, con los metadatos de nube, y `fe80::/10`), reservadas (`240.0.0.0/4`, `192.0.0.0/24`, `198.18.0.0/15`, documentación `192.0.2.0/24`, `198.51.100.0/24`, `203.0.113.0/24`, `2001:db8::/32`), `fec0::/10`, IPv4 compatible `::/96`, Teredo `2001::/32` | No, ni con la lista permitida |
| Con IPv4 dentro | IPv4 mapeada `::ffff:0:0/96`, NAT64 `64:ff9b::/96` y `64:ff9b:1::/48`, 6to4 `2002::/16` | Se extrae la IPv4 y se evalúa como tal |

**Conexión** (`DeviceCloud.Adapters.Notifications.Http`)
- `SocketsHttpHandler` con `ConnectCallback`: resuelve el host **en cada intento**, aplica la tabla, elige una dirección admitida y abre el *socket* **contra esa IP**; TLS (SNI y validación del certificado) sigue usando el nombre de la URL. Así no hay hueco entre validar y conectar (*DNS rebinding*).
- `UseProxy = false` (una variable `HTTPS_PROXY` no puede saltarse la política); `AllowAutoRedirect = false` (un `3xx` es `Failed(redirect_not_allowed)`); sin cookies; `ConnectTimeout` 5 s y tiempo total 10 s; cuerpo de respuesta leído como mucho 4 KiB y descartado; solo se guardan el estado HTTP y un código propio.
- Certificados: los de la CA del contenedor. Un destino de la lista permitida con CA propia necesita añadir esa CA al contenedor (infraestructura, como el perfil LAN de ADR-0018).
- Bloqueos: se auditan agregados (`notifications.delivery.blocked`, con host y motivo, sin la URL).

**Lista permitida** (`Notifications:WebhookPrivateAllowlist`, ajuste de negocio, [settings.md §14](settings.md#14-ampliaciones-de-e9)): hasta 32 entradas `{cidr, ports[], note?}`; cada CIDR tiene que caer **entero** dentro de una clase «Privada y local»; puertos 1–65535, al menos uno. Se aplica a los envíos siguientes; quitar una entrada hace fallar con `destination_not_allowed` los envíos a ella.

## 9. Canal Android

Decisión del usuario: sin UnifiedPush; el plugin consulta con WorkManager (mínimo 15 min) y al abrir la app. Credencial: **Sesión `Device`, limitada al canal Android de ese Dispositivo** ([ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md), [Q120](../research/04-handoff-especificador.md#preguntas-abiertas)).

- **Alta** desde la PWA del APK, con la Sesión `Pwa`: `POST /api/notifications/channels/android {deviceId, enabledTypes?}`. El Dispositivo tiene que ser del usuario (`404 device_not_found`), `Android` (`400 device_not_android`) y `Active` (`409 device_not_active`); uno por Dispositivo (`409 channel_already_exists`).
- **Entregas**: al crear un aviso, el canal Android recibe una entrega `Available` (sin intentos). No se le entregan `backup.*` ni `device.relink_required` **de su propio Dispositivo** (ya los avisa el motor, E7) **(decisión local)**.
- **Feed**: `GET /api/notifications/device-feed?after=<cursor>` con **Sesión `Device`** (política `DeviceSession` de E4; cualquier otra credencial → `403 device_session_required`). Devuelve hasta 20 entregas `Available` de **su** canal: `{items: [{deliveryId, type, severity, title, body, route, params, createdAt}], cursor}`; `route` es de la lista cerrada del plugin (§7.3), nunca una URL. Sin canal → `200` vacío. `Cache-Control: no-store`.
- **Acuse**: `POST /api/notifications/device-feed/ack {deliveryIds: [...]}` (≤ 100) → `Delivered`; ids de otro canal se ignoran sin error. Idempotente.
- **Caducidad**: las `Available` caducan a los `AndroidDeliveryMaxAge` (3 días, **propuesta local**) sin contar como fallo: un móvil apagado no desactiva su canal.
- **Límite**: `DeviceFeedRequestsPerHour` (12 por Dispositivo, **propuesta local**) → `429` con `Retry-After`.
- Revocar el Dispositivo (`DeviceRevoked`) borra el canal; en `relink_required` el plugin no tiene credencial y no consulta.
- El plugin muestra las entregas en el canal de Android `server_alerts` «Avisos del servidor» con `VISIBILITY_PRIVATE` y versión pública «Device Cloud: tienes un aviso» ([app-android.md §19](app-android.md#19-ampliaciones-de-e9)).

## 10. Centro de avisos

Decisión del usuario: centro de avisos en la PWA con contador de no leídas, marcar como leído e historial de 30 días (propuesta local).
- Todo aviso creado (§7) entra en el centro de avisos del destinatario, salga o no por algún canal.
- `ExpiresAt` = `CreatedAt` + `InboxRetentionDays` (30, **propuesta local**); `PurgeNotices` (diario) borra los vencidos y, por usuario, los que pasen de `InboxMaxItems` (1000, **propuesta local**), los más antiguos primero. Las entregas terminadas se purgan a los 7 días.
- Leer en un dispositivo lo marca leído en todos. Abrir la PWA desde una notificación con `data.noticeId` lo marca leído (0337).
- El contador se suma al de la bandeja de aprobaciones en la navegación (pwa.md §17).

## 11. API REST

Prefijo `/api`, Problem Details con `code`. Salvo el *feed*, todas exigen **Sesión `Pwa`** (`403 interactive_session_required`); las de administración, además, superadmin (`403 superadmin_required`). Límite de peticiones de configuración: 30 por minuto y usuario (**propuesta local**, `429`).

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/notifications/inbox` | `?cursor=&unreadOnly=` | `200 {items: [{id, type, severity, title, body, link: {route, params, path}, count, createdAt, updatedAt, readAt?}], nextCursor}` | - |
| `GET /api/notifications/inbox/summary` | - | `200 {unread}` | - |
| `POST /api/notifications/inbox/{id}/read` | - | `204` (idempotente) | `404 notice_not_found` |
| `POST /api/notifications/inbox/read-all` | `{upTo}` | `204` | - |
| `GET /api/notifications/preferences` | - | `200 {types: [{type, audience, enabled, defaultEnabled, mandatory}], version}` + `ETag` | - |
| `PUT /api/notifications/preferences` | `{types: [{type, enabled}]}` + `If-Match` | `200 {version}` | `400 notification_type_mandatory`, `400 notification_type_not_allowed`, `412`, `428` |
| `GET /api/notifications/channels` | - | `200 [{id, kind, name, state, disabledReason?, enabledTypes, hideNames, lastDeliveredAt?, lastFailureAt?, lastFailureCode?, consecutiveFailedDeliveries, detail: {displayUrl?, format?, hasSecret?, previousSecretValidUntil?, deviceId?, deviceName?, label?, isCurrentBrowser?}, version}]` | - |
| `PATCH /api/notifications/channels/{id}` | `{name?, enabledTypes?, hideNames?, enabled?}` + `If-Match` | `200 {version}` | `404 channel_not_found`, `400 notification_type_not_allowed`, `400 invalid_channel_name`, `412`, `428` |
| `DELETE /api/notifications/channels/{id}` | - | `204` | `404` |
| `POST /api/notifications/channels/{id}/test` | - | `202 {deliveryId}` | `404`, `409 channel_disabled`, `429 channel_test_rate_limited` (5 por hora y canal, **propuesta local**) |
| `POST /api/notifications/channels/webhooks` | `{name, format, url, ntfyAccessToken?, enabledTypes?}` | `201 {channel, secret?}` + `Cache-Control: no-store` | `400 invalid_webhook_url`, `400 webhook_destination_not_allowed`, `409 channel_limit_reached` |
| `PUT /api/notifications/channels/webhooks/{id}/destination` | `{url, ntfyAccessToken?}` + `If-Match` | `200 {version}` | los anteriores, `404`, `412`, `428` |
| `POST /api/notifications/channels/webhooks/{id}/secret` | - | `200 {secret, previousValidUntil}` + `no-store` | `404`, `409 webhook_not_signed` |
| `GET /api/notifications/web-push/key` | - | `200 {publicKey, keyId}` | - |
| `PUT /api/notifications/channels/web-push` | `{endpoint, keys: {p256dh, auth}, expirationTime?, label?}` | `200`/`201 {channel}` | `400 invalid_push_subscription`, `409 channel_limit_reached` |
| `POST /api/notifications/channels/web-push/unregister` | `{endpoint}` | `204` (idempotente; solo las del propio usuario) | - |
| `POST /api/notifications/channels/android` | `{deviceId, enabledTypes?}` | `201 {channel}` | `404 device_not_found`, `400 device_not_android`, `409 device_not_active`, `409 channel_already_exists` |
| `GET /api/notifications/device-feed` | `?after=` | `200 {items, cursor}` + `no-store` | **Sesión `Device`**: `403 device_session_required`, `429` |
| `POST /api/notifications/device-feed/ack` | `{deliveryIds}` | `204` | `400 too_many_ids`, `403 device_session_required` |
| `GET /api/admin/notifications/stats` | - | `200 {channels: [{kind, state, count}], deliveries24h: [{kind, state, count}], blocked24h, vapid: {activeKeyId, createdAt, retiring?}}` | `403` |
| `POST /api/admin/notifications/vapid/rotate` | `{confirm: true}` | `200 {keyId}` | `400 confirmation_required`, `403` |

Un Token de IA en la API REST ya recibe `401 token_kind_not_allowed` (U1 de E8).

## 12. Eventos y auditoría

Notifications no publica eventos en el MVP. Catálogo de auditoría (`NotificationsAuditActions`); nunca URLs completas, temas de ntfy, tokens, secretos ni claves (solo `host`, `kind` y `format`):

| Acción | Cuándo | Principal |
|---|---|---|
| `notifications.channel.created` / `.updated` / `.deleted` / `.enabled` / `.disabled` | Gestión de canales (Web Push solo al crear y borrar) | Usuario |
| `notifications.channel.auto_disabled` | §8.3 | Sistema |
| `notifications.channel.tested` | «Probar» | Usuario |
| `notifications.webhook.secret_rotated` / `notifications.webhook.destination_changed` | §8.5 (`Details.host`) | Usuario |
| `notifications.preferences.updated` | Preferencias por tipo | Usuario |
| `notifications.vapid.rotated` | §8.4 | Superadmin |
| `notifications.delivery.blocked` | Destino rechazado por la política al enviar (agregado por canal y hora, `Details.reason`, `Details.host`) | Sistema |
| `notifications.access.denied` | `403`/`404` en la API (agregado, E3 0089) | Cualquiera |

Las entregas no se auditan una a una (volumen): su estado vive en `Delivery` y en las estadísticas. La edición de la lista permitida se audita como `settings.changed`.

## 13. Ajustes

Configuración (sección `Notifications`), validada al arrancar; solo la lista permitida es ajuste de negocio (decisión del usuario):

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `Notifications:WebhookPrivateAllowlist` | vacía | ≤ 32 entradas | **Ajuste de negocio** (usuario) |
| `Notifications:Webhook:PublicPorts` | [443] | 1–65535 | Decisión local |
| `Notifications:WebPush:AllowedEndpointHosts` | FCM, Mozilla, Windows, Apple (§8.4) | - | Decisión local ([Q122](../research/04-handoff-especificador.md#preguntas-abiertas)) |
| `Notifications:WebPush:Subject` | `PublicUrl` canónica | `https:` o `mailto:` | Decisión local |
| `DeliveryMaxAge` | 6 h | 1–48 h | Propuesta local («unas horas») |
| `RetryBaseDelay` / `RetryMaxDelay` | 30 s / 30 min | 5 s–5 min / 1 min–2 h | Propuesta local |
| `ChannelDisableAfterFailures` | 5 | 2–50 | Propuesta local |
| `MaxExternalDeliveriesPerUserPerHour` / `MaxDeliveriesPerChannelPerHour` | 30 / 60 | 5–1000 | Propuesta local |
| `InboxRetentionDays` / `InboxMaxItems` | 30 / 1000 | 7–365 / 100–10 000 | Propuesta local (el usuario aceptó 30 días como propuesta) |
| `MaxWebPushChannels` / `MaxWebhookChannels` por usuario | 10 / 5 | 1–50 | Propuesta local |
| `AndroidDeliveryMaxAge` / `DeviceFeedRequestsPerHour` | 3 días / 12 | 1–14 días / 4–120 | Propuesta local |
| `WebhookSecretOverlap` | 24 h | 0–7 días | Propuesta local |
| `VapidRetiringDays` / `WebPushStaleDays` | 30 / 90 | 1–180 / 7–365 | Propuesta local |
| `Dispatch` (`Interval`, `BatchSize`, `Concurrency`, `PerHostConcurrency`, `Lease`) | 5 s, 50, 4, 2, 2 min | - | Propuesta local |

## 14. Privacidad y seguridad

| Amenaza | Mitigación |
|---|---|
| **SSRF** por un webhook (red de casa, servicios del contenedor, metadatos de nube) | §8.6: `https`, IP canónica, todas las direcciones validadas, conexión a la IP validada en cada envío, puertos, sin proxy ni redirecciones, rangos que nunca se admiten y lista permitida solo del superadmin |
| *DNS rebinding* entre validar y conectar | Resolución y validación dentro de `ConnectCallback` y *socket* abierto contra la IP validada (0328, prueba con un DNS falso en 0342) |
| SSRF hacia o mediante el servicio push (*endpoint* falso) | *Endpoint* `https`, puerto 443, host de un servicio push conocido y dirección pública (§8.4) |
| Suscripción Web Push de otro usuario | Ligada al usuario y a la Sesión que la registra; ninguna API la expone por id ajeno; traspaso del *endpoint* al último usuario del navegador; borrada al cerrar la Sesión (Q124) |
| **Fuga de datos** en las notificaciones (nombres de ficheros, rutas, datos de otros) | Contenido mínimo con plantillas cerradas (§7.2); solo nombres de Dispositivos, Espacios y canales del propio usuario, con opción de ocultarlos; `system.*` sin nombres; versión pública en la pantalla bloqueada de Android; Web Push cifrado de extremo a extremo |
| **Inyección** en las plantillas (nombres que controla el usuario o la IA) | Variables saneadas y recortadas, nunca texto de la IA, texto siempre como dato, `markdown: false`, sin HTML (§7.2) |
| Aprobar desde un canal menos seguro | Ningún aviso lleva acciones; el enlace solo abre la PWA, que pide sesión y, en las sensibles, contraseña (ADR-0037) |
| Enlaces con credenciales | Enlaces de lista cerrada sin consulta ni fragmento y sin tokens (§7.3) |
| Secreto HMAC filtrado o repetición | Generado por el servidor, mostrado una vez, protegido en reposo, rotación con solape; firma con marca de tiempo y `deliveryId` para que el receptor rechace repeticiones |
| URL de webhook o tema de ntfy como secreto | Protegidos; la API muestra `DisplayUrl`; logs y auditoría solo con el host |
| Configurar canales con una credencial no interactiva, o el superadmin sobre los de otro | Solo Sesión `Pwa` (ADR-0025) y solo los propios canales; el superadmin solo ve estadísticas |
| **DoS**: tormenta de eventos o un destino lento | Inserción idempotente, agregación, topes por usuario y canal, *digest*, concurrencia por host, tiempos cortos, desactivación tras fallos (§7.4, §8) |
| Credencial de Dispositivo robada leyendo avisos | Solo los del canal Android de ese Dispositivo, con contenido mínimo (ADR-0039) |
| Respuestas del destino que exfiltran datos internos | Cuerpo descartado; solo estado HTTP y código propio |
| Avisos tras cerrar sesión en un equipo compartido | Baja de la suscripción al cerrar sesión y comprobación de la Sesión antes de enviar (Q124) |

## 15. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Issue |
|---|---|---|
| Dominio | Catálogo (destinatarios, obligatorios, `system.*`), preferencias de dos niveles, máquina de estados de la entrega, agregación por `GroupKey`; política de destinos con tabla de verdad y propiedades (toda IPv6 con IPv4 dentro se clasifica como esa IPv4; ninguna dirección «Nunca» se admite con ninguna lista permitida) | 0312, 0314 |
| Aplicación | `RecordNotice` con cada evento (destinatarios, plantillas, saneado, sin nombres de ficheros), topes y *digest*; permisos de cada caso de uso (dueño, otro usuario, admin, superadmin, Token, `OAuthClient`, `Device`) | 0316–0325, 0329, 0332, 0334, 0335 |
| Integración | Persistencia y reclamo concurrente con PostgreSQL; despachador con reinicio del proceso (*lease*), reintentos y desactivación; *feed* Android con la Sesión `Device` | 0313, 0326, 0334 |
| Contrato | Suite de `INotificationChannel` (entrega, reintento, definitivo, `Gone`, tiempo agotado, no sigue redirecciones) contra un receptor de pruebas en contenedor y un servicio push falso | 0327, 0330, 0333 |
| Web Push | Cifrado con los vectores de prueba de RFC 8291 (apéndice A) y JWT VAPID verificable | 0333 |
| Seguridad | SSRF de extremo a extremo con un DNS falso (rebinding, respuestas mixtas, mapeadas, NAT64), redirecciones, proxy de entorno, *endpoints* push falsos, inyección en plantillas, fugas, permisos, tormenta de eventos | 0342 |
| E2E | Centro de avisos, preferencias, webhook de pruebas, Web Push con suscripción simulada; axe | 0343 |
| Android | *Feed* y notificaciones en el emulador contra el servidor en contenedor | 0340, 0345 |
| Arquitectura | `Notifications.Domain`/`Application` sin EF Core ni ASP.NET Core; `Application` solo con los `Contracts` de §4.3; nadie referencia `Notifications.Contracts` salvo los adaptadores de entrada y el Host; `DeviceCloud.Adapters.Notifications.Http` solo implementa puertos de Notifications | 0313, 0328 |

## 16. Preguntas abiertas y dependencias

| Pregunta | Propuesta aplicada (provisional) |
|---|---|
| [Q119](../research/04-handoff-especificador.md#preguntas-abiertas) | Web Push con primitivas de .NET, sin biblioteca nueva (0333) |
| [Q120](../research/04-handoff-especificador.md#preguntas-abiertas) | *Feed* del canal Android con la Sesión `Device` (ADR-0039; 0334, 0340) |
| [Q121](../research/04-handoff-especificador.md#preguntas-abiertas) | Solo `https`, también para la lista permitida (0314) |
| [Q122](../research/04-handoff-especificador.md#preguntas-abiertas) | Hosts de servicios push en una lista cerrada de configuración (0332) |
| [Q123](../research/04-handoff-especificador.md#preguntas-abiertas) | El admin gestor no recibe avisos de sus asignados (0316) |
| [Q124](../research/04-handoff-especificador.md#preguntas-abiertas) | Suscripción Web Push ligada a la Sesión `Pwa` (0332, 0337) |
| [Q125](../research/04-handoff-especificador.md#preguntas-abiertas) | Sin plantilla de Gotify (0330) |
| [Q126](../research/04-handoff-especificador.md#preguntas-abiertas) | Nombres del propio usuario incluidos, con «ocultar nombres» por canal (0316, 0329) |

Dependencias de otras épicas: E1 (Sesiones, restablecimiento, revinculación, eventos de usuario), E2 (cuotas, mantenimiento), E3 (auditoría agregada), E4 (eventos de backup, política `DeviceSession`, mantenimiento), E5 (Settings, panel de salud, PWA base), E7 (plugin: tick, puente, canales y rutas de notificación) y E8 (Approvals). No espera a ningún spike salvo los que ya piden esas épicas.
