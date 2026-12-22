# Módulo Settings

Épica: **E5 PWA** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0017](../adr/0017-estrategia-testing.md), [0022](../adr/0022-once-modulos-con-notifications-y-settings.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md) · Issues: [05-pwa](../../issues/README.md#e5-pwa-05-pwa) (0136–0138, 0167)

> Este documento es el contrato del módulo Settings para la épica E5. Aplica la decisión del usuario del 2026-11-07 sobre [Q17](../research/05-preguntas-resueltas.md#q17), registrada en [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md). Las decisiones que no salen de los ADRs ni de las decisiones del usuario están marcadas como **(decisión local)**; las cifras propias, como **propuesta local**.

## 1. Responsabilidad y límites

**Settings** guarda los **ajustes de negocio** de la instancia: valores globales y por defecto que el superadmin puede cambiar desde la PWA sin reiniciar. Gestiona:
- El **catálogo** de ajustes de negocio que aportan los módulos (clave, tipo, valor por defecto, rango y reglas).
- Su **persistencia** en el esquema `settings`, su **siembra** desde la configuración al arrancar y el aviso cuando la configuración difiere de la base de datos.
- La **lectura en caliente**: una instantánea en memoria que los módulos leen con su propio puerto de ajustes.
- La **edición** por el superadmin, con validación, concurrencia optimista y auditoría del valor anterior y el nuevo.

**No** hace (y dónde se hace):

| Fuera de Settings | Dónde |
|---|---|
| Ajustes de infraestructura (cadena de conexión, motor de Blobs, rutas de disco, `ForwardedHeaders` y proxies, `PublicUrls`, claves, intervalos de los trabajos) | Configuración y variables de entorno, como hasta E4. Cada módulo los sigue validando al arrancar |
| Administración de cada área: cuota de un Espacio o de un usuario, política de un Espacio o de una carpeta, usuarios, ACL | Su módulo (Storage, Identity, Authorization), como fija [ADR-0022](../adr/0022-once-modulos-con-notifications-y-settings.md) |
| Decidir qué hace cada ajuste | El módulo dueño del ajuste, que lo lee con su puerto (`IStorageSettings`, `IIdentitySettings`, `IBackupSettings`, `IIngestSettings`, `IAuthorizationSettings`) |
| Pantalla de ajustes | PWA ([pwa.md](pwa.md), issue 0167) |

### Términos del módulo

| Término | Definición |
|---|---|
| **Ajuste de negocio** | Valor global o por defecto que cambia el comportamiento de la instancia y que el superadmin puede editar desde la PWA. Se guarda en la base de datos |
| **Ajuste de infraestructura** | Valor que describe el despliegue (conexiones, rutas, claves, red). Solo por configuración |
| **Origen** | De dónde viene el valor vigente de un ajuste de negocio: `default` (valor por defecto del catálogo), `environment` (sembrado desde la configuración) o `edited` (editado desde la PWA) |
| **Siembra** | Alta o actualización del valor de un ajuste de negocio a partir de la configuración al arrancar, mientras no se haya editado desde la PWA |

## 2. Catálogo de ajustes

Catálogo **confirmado por el usuario ([Q91](../research/05-preguntas-resueltas.md#q91), resuelta, 2026-11-07)**: solo las categorías que nombró el usuario en sus ejemplos; la retención de la auditoría queda fuera (D1). Con esto queda resuelto el punto pendiente que anota [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md), que no se edita. El resto de ajustes de E1–E4 siguen solo en configuración. La clave coincide con la ruta de configuración que la siembra (`Storage:DefaultTrashDays` ↔ variable de entorno `Storage__DefaultTrashDays`). Los rangos y valores por defecto son los ya especificados en cada módulo; los nuevos de E5 se marcan.

| Clave | Módulo | Tipo | Por defecto | Rango | Se aplica a |
|---|---|---|---|---|---|
| `Storage:DefaultVersioning` (`Enabled`, `MaxVersions`, `MaxAgeDays`) | Storage | compuesto | `true`, 10, 90 | 1–1000 o null, 1–3650 o null | Espacios que se crean después ([storage.md §8](storage.md#8-ajustes)) |
| `Storage:DefaultTrashDays` | Storage | entero (días) | 30 | 1–3650 | Espacios que se crean después |
| `Storage:DefaultUserQuotaBytes` | Storage | bytes o null | null | ≥ 0 o null | Usuarios que se crean después |
| `Storage:Zip:MaxBytes` (E5) | Storage | bytes | 20 GiB (**propuesta local**) | 1 GiB–1 TiB | Descargas en ZIP que empiezan después ([storage.md §12.5](storage.md#125-descarga-de-carpetas-en-zip)) |
| `Storage:Zip:MaxFiles` (E5) | Storage | entero | 10 000 (**propuesta local**) | 100–1 000 000 | Igual |
| `Backup:MassDeletionMaxFiles` / `Backup:MassDeletionMaxPercent` / `Backup:MassDeletionMinSourceFiles` | Backup | entero / porcentaje / entero | 100 / 20 / 50 | 1–100 000 / 1–100 / 1–100 000 | Cierres de plan posteriores ([backup.md §9](backup.md#9-ajustes)) |
| `Identity:LockoutDuration` | Identity | duración | 15 min | 1 min–24 h | Bloqueos posteriores ([identity.md §8](identity.md#8-ajustes)) |
| `Identity:AccountLockoutThresholdInternet` | Identity | entero | 50 | 20–500 | Igual; solo tiene efecto con `LockoutScope = AccountAndSourceAddress`, que sigue en configuración porque depende del proxy |
| `Ingest:MaxFileBytes` / `Ingest:MaxPatchBytes` | Ingest | bytes | 10 GiB / 64 MiB | 1 MiB–1 TiB / 1–512 MiB | Subidas que se crean después; un `PATCH` usa el valor al empezar ([ingest.md §8](ingest.md#8-ajustes)) |
| `Ingest:UploadInactivityExpiry` | Ingest | duración | 24 h | 1 h–7 días | Siguiente pasada de caducidad |
| `Ingest:MaxConcurrentPatchesPerDevice` / `Ingest:MaxOpenUploadsPerDevice` / `Ingest:MaxStagedBytesPerDevice` | Ingest | entero / entero / bytes | 4 / 8 / 20 GiB | 1–32 / 1–64 / 1 GiB–1 TiB | Peticiones posteriores |
| `Ingest:MaxConcurrentPatchesPerUser` / `Ingest:MaxOpenUploadsPerUser` / `Ingest:MaxStagedBytesPerUser` (E5, subida interactiva) | Ingest | entero / entero / bytes | 4 / 8 / 20 GiB (**propuesta local**) | 1–32 / 1–64 / 1 GiB–1 TiB | Igual ([ingest.md §12](ingest.md#12-subida-interactiva-desde-la-pwa-e5)) |

Reglas entre ajustes **(decisión local)**: `Ingest:MaxPatchBytes ≤ Ingest:MaxFileBytes`; `Ingest:MaxFileBytes ≤ Ingest:MaxStagedBytesPerDevice` y `≤ Ingest:MaxStagedBytesPerUser` (si no, un fichero máximo no cabría nunca en el staging); `Storage:Zip:MaxBytes` sin relación con los demás.

**Qué no cambia al editar** **(decisión local)**: los valores por defecto solo afectan a lo que se crea después (un Espacio existente conserva su política y sus días de papelera; un usuario existente, su cuota). Bajar un límite no corta operaciones en curso: una subida ya creada conserva su tamaño admitido y una Ejecución ya cerrada conserva su decisión de borrado masivo.

**Fuera del catálogo** (siguen en configuración). **Decisión del usuario (D1, 2026-11-07, revisión del PR #12)**: la retención de la auditoría (`Audit:RetentionDays`) **no** es un ajuste de negocio; solo se cambia por configuración (variable de entorno) y con reinicio. El resto, decisión local por ser seguridad o infraestructura: duraciones de tokens, Sesiones, Invitaciones y Códigos de vinculación; parámetros de Argon2; `LockoutScope`; límites de peticiones; `StagingMinFreeBytes` (protege el disco del servidor); intervalos de los trabajos de mantenimiento; límites del protocolo de backup (`ManifestBatchMaxEntries`, `PlanMaxEntries`…); todo lo de infraestructura.

## 3. Modelo de datos

Esquema PostgreSQL `settings` (ADR-0006, migraciones propias).

```
Setting(Key PK, ValueJson jsonb, Source{Default|Environment|Edited},
        SeededValueJson jsonb?, UpdatedAt, UpdatedByUserId?, Version int)
     -- Version: +1 en cada cambio (siembra, edición o restablecimiento); concurrencia optimista (If-Match)
     -- SeededValueJson: último valor tomado de la configuración (para avisar si difiere)
     -- UpdatedByUserId: solo con Source = Edited
```

- El valor se guarda como JSON del tipo del catálogo (entero, cadena ISO 8601 para duraciones, objeto para los compuestos) **(decisión local)**.
- Las claves que no están en el catálogo actual (un ajuste retirado en una versión posterior) se conservan y se ignoran **(decisión local)**.

## 4. Puertos

### 4.1 Fachadas públicas (`DeviceCloud.Settings.Contracts`)

Según [Q8](../research/05-preguntas-resueltas.md#q8): DTOs, fachadas y eventos, sin lógica.

```csharp
// Cada módulo aporta sus ajustes de negocio. La implementa la Infrastructure del módulo y se registra en DI.
public interface ISettingCatalogContribution
{
    IReadOnlyList<SettingDefinition> Definitions { get; }
}

public sealed record SettingDefinition(
    string Key,                    // "Storage:DefaultTrashDays"
    string Module,                 // "Storage"
    SettingKind Kind,              // Integer | Bytes | Duration | Boolean | Percent | Composite | DestinationList (E9: lista permitida de destinos salientes, §14)
    string DefaultValueJson,
    string? MinValueJson, string? MaxValueJson, bool Nullable,
    IReadOnlyList<SettingFieldDefinition>? Fields);   // solo para Composite

// Reglas entre ajustes de un módulo (p. ej. MaxPatchBytes ≤ MaxFileBytes). Implementación en el módulo dueño.
// Keys: todos los ajustes que toca la regla (§7.1 paso 6).
public sealed record SettingRuleViolation(string Rule, string Message, IReadOnlyList<string> Keys);

public interface ISettingRuleContribution
{
    IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot proposed);
}

// Lectura en caliente para los adaptadores de I*Settings de cada módulo.
public interface ISettingsReader
{
    ISettingsSnapshot Current { get; }       // instantánea inmutable; cambia de objeto tras cada edición
}

public interface ISettingsSnapshot
{
    long Revision { get; }
    string GetJson(string key);              // valor vigente (el por defecto si el guardado es inválido, §7.1)
}

public interface ISettingsEventHandler<in TEvent> where TEvent : ISettingsEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}
```

### 4.2 Puertos de salida (en `DeviceCloud.Settings.Application`)

```csharp
// Nombre único del puerto: `ISettingRepository` (singular, como `Setting`). No existe `ISettingsRepository`.
public interface ISettingRepository
{
    Task<IReadOnlyList<SettingRecord>> ListAsync(CancellationToken ct);
    Task<SettingRecord?> GetAsync(string key, CancellationToken ct);
    Task<bool> InsertIfMissingAsync(SettingRecord record, CancellationToken ct);              // siembra (ON CONFLICT DO NOTHING)
    Task<bool> UpdateIfVersionAsync(SettingRecord record, int expectedVersion, CancellationToken ct);   // false si cambió
}

public interface ISettingsEditLock { Task<IAsyncDisposable> AcquireAsync(CancellationToken ct); }  // pg_advisory_xact_lock(SettingsEdit, 0)
public interface ISettingsConfigurationSource { string? GetConfiguredJson(SettingDefinition definition); }  // IConfiguration
public interface ISettingsUnitOfWork { Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct); }
public interface ISettingsEventPublisher { Task PublishAsync(ISettingsEvent @event, CancellationToken ct); }
// Lado de escritura de la instantánea: recibe las filas leídas tras un commit; monótono por Version (§7.2).
public interface ISettingsSnapshotStore : ISettingsReader { Task ApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct); }
```

### 4.3 Fachadas de otros módulos que usa Settings

`CurrentPrincipal` (Identity.Contracts) e `IAuditLog` (Audit.Contracts). `Settings.Application` no referencia ningún otro `Contracts`; los módulos referencian `Settings.Contracts` desde su `Infrastructure` (el adaptador de su puerto de ajustes) y desde la composición, nunca desde `Domain` ni `Application` **(decisión local; regla de arquitectura en 0136)**.

## 5. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Settings.Infrastructure` | `ISettingRepository`, `ISettingsEditLock`, `ISettingsUnitOfWork` | `SettingsDbContext`, esquema `settings` |
| Configuración | `DeviceCloud.Settings.Infrastructure` | `ISettingsConfigurationSource` | Lee `IConfiguration` con la clave del catálogo |
| Instantánea en memoria | `DeviceCloud.Settings.Infrastructure` | `ISettingsReader` | *Singleton*; se recarga tras cada edición confirmada (proceso único, ADR-0002) |
| Adaptadores de los puertos de cada módulo | `DeviceCloud.<Modulo>.Infrastructure` | `IStorageSettings`, `IIdentitySettings`, `IBackupSettings`, `IIngestSettings`, `IAuthorizationSettings` | Combinan `ISettingsReader` (negocio) con `IOptionsMonitor` (infraestructura) en un objeto tipado que se cachea por `Revision` (issue 0138) |
| API REST | `DeviceCloud.Api` | casos de uso | §9 |

## 6. Casos de uso

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `SeedSettings` | - (al arrancar) | ajustes creados, actualizados y avisos | - | Sistema |
| `ListSettings` | - | ajustes de negocio con valor, origen, por defecto, valor de la configuración, `envDiffers`, `invalid`, `version` y esquema | - | `superadmin` en Sesión `Pwa` |
| `UpdateSetting` | `key`, `value`, `ifMatch` | `version` nueva | `setting_not_found`, `invalid_setting_value` (con la lista de reglas incumplidas), `setting_version_mismatch` (412), `setting_version_required` (428) | `superadmin` en Sesión `Pwa` |
| `ResetSetting` | `key`, `ifMatch` | `version` nueva; valor de la configuración o, si no hay, el por defecto | `setting_not_found`, `invalid_setting_value` (el valor de la configuración no es válido por tipo o rango, o incumple una regla con los demás), `setting_version_mismatch`, `setting_version_required` | `superadmin` en Sesión `Pwa` |

Cualquier otro principal (un `admin`, un `user`, un Token, una Sesión `OAuthClient` o `Device`, o el superadmin fuera de `Pwa`) recibe, si no es una Sesión `Pwa`, `403 interactive_session_required` (Token u `OAuthClient`) o `403 session_kind_not_allowed` (Sesión `Device`, regla D2 de [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)) y `403 superadmin_required` si lo es pero no es superadmin, auditado como `settings.access.denied`. `superadmin_required` es el código común de E5 para los endpoints solo de superadmin (ajustes, panel de salud, Ejecuciones que retienen cuota) **(decisión local)**.

## 7. Flujos

### 7.1 Siembra al arrancar (`SeedSettings`)
Decisión del usuario: la variable de entorno solo siembra el valor inicial; una vez editado manda la base de datos, y se avisa si difieren.
1. Reúne las definiciones de todas las `ISettingCatalogContribution` registradas. Dos definiciones con la misma clave impiden arrancar (error de programación).
2. Para cada definición lee el valor de la configuración (`ISettingsConfigurationSource`). Si existe y no es válido para su definición (tipo o rango):
   - si el ajuste **no** está editado (sin fila, o `Source ∈ {Default, Environment}`), el Host **no arranca**, como hasta E4 con los valores de entorno, porque ese valor sería el vigente **(decisión local)**;
   - si el ajuste está `Edited`, el valor de la configuración no se usa: se escribe un **aviso en el log** con la clave y el motivo y el Host arranca con el de la base de datos (revisión del PR #12, N11; coherente con [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md): una vez editado, manda la base de datos).
3. Sin fila: inserta con el valor de la configuración (`Source = Environment`) o el por defecto (`Source = Default`).
4. Con fila y `Source ∈ {Default, Environment}` (nunca editada desde la PWA): si la configuración trae otro valor, lo actualiza (`Source = Environment`, `Version + 1`). Así, mientras nadie edite el ajuste, la configuración sigue mandando **(interpretación del agente de «solo siembra el valor inicial»)**.
5. Con fila y `Source = Edited`: si la configuración trae un valor distinto del guardado, escribe un **aviso en el log** (`Warning`, con la clave y los dos valores; los ajustes de negocio no son secretos) y sigue con el de la base de datos.
6. Valida las reglas entre ajustes (`ISettingRuleContribution`) sobre el conjunto resultante. Cada `SettingRuleViolation(Rule, Message, Keys)` indica todas las claves que toca la regla **(decisión del usuario, 2026-12-22, implementación de E5)**:
   - si **ninguno** de los ajustes de la regla está `Edited`, el Host **no arranca** y el mensaje nombra la regla y las claves, igual que con un rango inválido de la configuración; no se escribe nada;
   - si **alguno** está `Edited`, el Host arranca, **todos** los ajustes de la regla usan su valor por defecto en la instantánea, `ListSettings` los marca `invalid: true` y se registra un error en el log. Las filas guardadas no se modifican.

   La marca `invalid` se recalcula en cada recarga de la instantánea: una edición que corrija la combinación la quita. Un valor guardado que ya no es válido por sí solo (p. ej. tras cambiar un rango en una versión nueva) no impide arrancar: se usa el **valor por defecto** para ese ajuste, se registra un error en el log y `ListSettings` lo marca `invalid: true` para que el superadmin lo corrija **(decisión local)**.
7. Carga la instantánea (`Revision = 1`).

### 7.2 Edición (`UpdateSetting`)
1. Política: superadmin en Sesión `Pwa` (el caso de uso lo vuelve a comprobar). `If-Match` obligatorio (`428`).
2. Valida el tipo y el rango del valor (`400 invalid_setting_value`).
3. Transacción: `ISettingsEditLock` (bloqueo consultivo de transacción: serializa todas las ediciones, son raras) → relee la fila → si `Version ≠ If-Match`, `412 setting_version_mismatch` con el valor actual → construye la instantánea propuesta con el valor nuevo y aplica las reglas entre ajustes sobre ella (así dos ediciones concurrentes de `MaxPatchBytes` y `MaxFileBytes` no pueden dejar una combinación inválida) → actualiza con `Source = Edited`, `UpdatedAt`, `UpdatedByUserId`, `Version + 1`.
4. Tras el commit: recarga la instantánea, publica `SettingChanged`. La recarga es **monótona** (revisión del PR #12, N12): por cada clave, el valor leído solo sustituye al de memoria si su `Version` es mayor que la que hay en la instantánea, y el cambio de instantánea se hace con una comparación atómica de referencia; así dos recargas concurrentes que terminan en otro orden nunca dejan en memoria un valor más antiguo. Después audita `settings.changed` con `Details = {key, oldValue, newValue, oldSource}`.
5. Los módulos ven el valor nuevo en la siguiente lectura de su puerto. Cada caso de uso lee la instantánea **una vez** al empezar y la usa entera, para no mezclar dos versiones de los ajustes en una operación **(decisión local)**.

`ResetSetting` hace lo mismo con el valor de la configuración (o el por defecto) y `Source = Environment` (o `Default`), y audita `settings.reset`.

## 8. Eventos y auditoría

| Evento (`Settings.Contracts`) | Datos | Consumidores |
|---|---|---|
| `SettingChanged` | Key, Revision, ChangedByUserId? | Adaptadores de ajustes de los módulos (invalidar su caché tipada); E9 si quiere avisar |

| Acción de auditoría | Cuándo | Principal |
|---|---|---|
| `settings.changed` | Edición de un ajuste (valor anterior y nuevo) | Superadmin |
| `settings.reset` | Vuelta al valor de la configuración o al por defecto | Superadmin |
| `settings.access.denied` | `403` en un caso de uso de Settings (agregado, E3 0089) | Cualquiera |

La siembra y los avisos de diferencia van al log, no a la auditoría **(decisión local)**.

## 9. API REST

Prefijo `/api`. Errores en Problem Details con `code`.

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/settings` | - | `200 [{key, module, kind, value, defaultValue, source, configuredValue?, envDiffers, invalid, updatedAt, updatedBy?: {id, userName}, version, schema: {min, max, nullable, unit, fields?}}]` | `403 interactive_session_required`, `403 superadmin_required` |
| `PUT /api/admin/settings/{key}` | `{value}` + `If-Match: "<version>"` | `200 {version}` + `ETag` | `400 invalid_setting_value` (`errors: [{rule, message}]`), `403`, `404 setting_not_found`, `412 setting_version_mismatch` (`current`), `428 setting_version_required` |
| `POST /api/admin/settings/{key}/reset` | `If-Match` | `200 {version, value, source}` | los mismos |

En la respuesta, `kind` y `source` son los nombres del catálogo (`Integer`, `Environment`…), `value` es el valor vigente y `schema.unit` es `bytes`, `percent`, `iso8601` (duraciones) o `null`. Las reglas entre ajustes solo rechazan una edición o un restablecimiento si tocan la clave que se cambia: otra regla ya incumplida no lo impide.

La clave va en la ruta tal cual (`Storage:DefaultTrashDays`, con `:` codificado si hace falta) **(decisión local)**. Una clave de infraestructura o desconocida responde `404 setting_not_found` (no revela si existe en la configuración).

## 10. Seguridad

| Amenaza | Mitigación |
|---|---|
| Un admin, un Token, un cliente de IA o un Dispositivo cambia la configuración | Solo superadmin en Sesión `Pwa` (ADR-0025); `403` auditado. Las tools MCP de configuración son de E8 y pasan por aprobación humana (ADR-0024) |
| Dejar la instancia inservible con un valor extremo (p. ej. `MaxFileBytes` de 1 MiB, bloqueo de 24 h) | Rangos por ajuste y reglas entre ajustes; auditoría con el valor anterior para deshacerlo; `ResetSetting` |
| Edición concurrente que deja una combinación inválida | Bloqueo consultivo de edición, relectura y reglas sobre la instantánea propuesta; `If-Match` por clave |
| Fuga de secretos por la pantalla de ajustes | Ningún secreto ni ajuste de infraestructura está en el catálogo; `404` para claves fuera de él |
| Confusión entre entorno y base de datos | Origen visible, `envDiffers` en la API y aviso en el log al arrancar |

## 11. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio / Aplicación | Validación por tipo y rango (tabla de casos); reglas entre ajustes; siembra en sus cuatro casos (sin fila, nunca editado con y sin cambio de configuración, editado con diferencia); valor guardado inválido → por defecto y `invalid`; edición con `If-Match` correcto, antiguo y ausente; permisos (superadmin en `Pwa`, superadmin con Token, admin, user); auditoría con valor anterior y nuevo | `tests/Unit` |
| Integración | Migración y repositorio con PostgreSQL; siembra al arrancar el Host con variables de entorno; dos ediciones concurrentes de ajustes relacionados (una gana, la otra recibe `412` o `400`); propagación en caliente: un caso de uso de Storage usa el valor nuevo sin reiniciar | `tests/Integration` |
| Arquitectura | `Settings.Domain` y `Settings.Application` sin EF Core ni ASP.NET Core; `Settings.Application` solo usa `Identity.Contracts` y `Audit.Contracts`; ningún `Domain` ni `Application` de otro módulo referencia `Settings.Contracts` | `tests/Architecture.Tests` |
| E2E | Pantalla de ajustes (0167) | `tests/E2E` |

## 12. Dependencias abiertas

| Pregunta | Efecto |
|---|---|
| [Q17](../research/05-preguntas-resueltas.md#q17) | Aplicada en E5 con [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md) |
| [Q91](../research/05-preguntas-resueltas.md#q91) | Resuelta (2026-11-07, PR #13): el catálogo de §2 es el definitivo, solo las categorías de los ejemplos del usuario y sin `Audit:RetentionDays` (D1). El «punto pendiente» de ADR-0029 queda resuelto sin editar el ADR |

## 13. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issue [0264](../../issues/08-mcp/0264-crear-el-adaptador-mcp-sin-estado-con-su-catalogo-y-su-interruptor.md)). Decisión del usuario: `/mcp` activo en todos los perfiles, con un **ajuste de negocio** del superadmin para desactivarlo ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)). Es la única entrada nueva del catálogo de §2; el resto de ajustes de E8 (límites, tamaños, caducidad de las aprobaciones) son de configuración, como los demás límites de peticiones.

| Clave | Módulo | Tipo | Por defecto | Rango | Se aplica a |
|---|---|---|---|---|---|
| `Mcp:Enabled` | Mcp (adaptador) | booleano | `true` | - | La petición siguiente a `/mcp` y a sus metadatos de recurso protegido ([mcp.md §2.3](mcp.md#23-interruptor-y-exposición)) |

- El adaptador MCP aporta su definición con `ISettingCatalogContribution` como un módulo más (la registra `DeviceCloud.Mcp`, que lee el valor con `ISettingsReader`) **(decisión local: el adaptador de entrada puede referenciar `Settings.Contracts`; la regla de arquitectura de 0136 se amplía en 0264)**.
- Desactivarlo no revoca Tokens ni concesiones ni cancela solicitudes de aprobación: solo corta las llamadas nuevas. La pantalla de ajustes (0167) lo muestra sin cambios en su código, porque es genérica.
- Se audita como cualquier edición (`settings.changed` con el valor anterior y el nuevo).

## 14. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0315](../../issues/09-notificaciones/0315-guardar-la-lista-permitida-de-destinos-privados-como-ajuste-de-negocio.md) y [0339](../../issues/09-notificaciones/0339-mostrar-los-avisos-del-sistema-y-la-lista-permitida-al-superadmin.md)). Decisión del usuario (ADR-0038): las direcciones privadas, locales o de *loopback* de los webhooks solo se admiten si el **superadmin** las añade a una **lista permitida**, que es un ajuste de negocio ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)).

| Clave | Módulo | Tipo | Por defecto | Rango | Se aplica a |
|---|---|---|---|---|---|
| `Notifications:WebhookPrivateAllowlist` | Notifications | **lista de destinos** (tipo nuevo): `[{cidr, ports: [int], note?}]` | vacía | ≤ 32 entradas; cada CIDR entero dentro de `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `100.64.0.0/10`, `127.0.0.0/8`, `fc00::/7` o `::1/128`; puertos 1–65535, al menos uno, sin repetir; `note` ≤ 80 caracteres | El envío siguiente de cualquier webhook ([notifications.md §8.6](notifications.md#86-destinos-salientes-ssrf)) |

- **Tipo nuevo** `destination-list` en el catálogo, con su validación y su esquema en `GET /api/admin/settings` (`schema.fields`). Errores con las reglas incumplidas (`invalid_setting_value`): `cidr_invalid`, `cidr_not_private` (incluye enlace local, multidifusión y demás rangos que nunca se admiten), `ports_required`, `port_out_of_range`, `too_many_entries`. La CIDR se guarda normalizada (dirección de red).
- La siembra desde el entorno acepta JSON en `Notifications__WebhookPrivateAllowlist`. No es un secreto.
- Lo aporta Notifications con `ISettingCatalogContribution` y lo lee con `ISettingsReader`. La pantalla genérica de ajustes (0167) no sabe editar listas: 0339 añade el editor de este tipo.
- Edición solo del superadmin en Sesión `Pwa`, auditada con el valor anterior y el nuevo (`settings.changed`), como cualquier ajuste.

## 15. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issue [0361](../../issues/10-export-disco/0361-registrar-editar-y-dar-de-baja-destinos-del-servidor.md)). Decisión del usuario: la papelera del disco se purga a los **30 días, configurable por disco**, y la verificación por defecto relee el **1 % (mínimo 100 ficheros)**; el atraso del export programado es una propuesta local. Los rangos admitidos de todas estas cifras son propuesta local. Los valores por defecto son **ajustes de negocio** ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)) que se copian a cada Destino al crearlo; después se editan por Destino ([replication.md §13](replication.md#13-ajustes)).

| Clave | Módulo | Tipo | Por defecto | Rango | Se aplica a |
|---|---|---|---|---|---|
| `Replication:Export:DefaultDiskTrashDays` | Replication | entero (días) | 30 | 0–3650 | Destinos que se crean después |
| `Replication:Export:DefaultVerifySamplePercent` | Replication | porcentaje decimal | 1 (**decisión del usuario**) | 0,1–100 (propuesta local) | Igual |
| `Replication:Export:DefaultVerifyMinFiles` | Replication | entero | 100 (**decisión del usuario**) | 1–100 000 (propuesta local) | Igual |
| `Replication:Export:DefaultOverdueAfterDays` | Replication | entero (días) | 7 (**propuesta local**) | 1–365 | Igual |
| `Replication:Export:DiskLowFreePercent` | Replication | porcentaje | 10 (**propuesta local**) | 1–50 | La siguiente comprobación de cualquier Destino |

- Los aporta Replication con `ISettingCatalogContribution` y los lee con `ISettingsReader`; la pantalla genérica (0167) los muestra sin cambios (tipos ya existentes; el decimal usa el tipo porcentaje con un decimal **(decisión local)**).
- El resto de ajustes de E10 (punto de montaje, límites, duraciones, rutas de `pg_dump`) son de **infraestructura** y siguen en configuración.
- Los ajustes de negocio viajan en el volcado (ADR-0029); Settings no tiene secretos ni pasos de reinicio. Su aportación al catálogo declara como **columna permitida** `Setting.Key` (C2: nombre del ajuste; [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), (auditoría de coherencia, 2026-11-24; decisión del usuario D3); issue 0359).

## 16. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23; issues [0402](../../issues/11-replica/0402-extraer-la-politica-de-destinos-salientes-a-una-biblioteca-comun.md), [0412](../../issues/11-replica/0412-dar-de-alta-destinos-s3-con-el-kit-y-el-test-de-conexion.md) y [0420](../../issues/11-replica/0420-retener-en-el-gc-los-blobs-purgados-antes-de-replicarse.md)). Decisiones del usuario: papelera remota de **30 días** configurable por Destino, retención de **14 días** y pauta **diaria** por defecto (las cifras de 30 y 14 días son **decisión del usuario**; sus rangos, propuesta local). Los demás valores son **propuesta local**. Los valores por defecto se copian al Destino o al vínculo al crearlos ([replication-s3.md §21](replication-s3.md#21-ajustes)).

| Clave | Módulo | Tipo | Por defecto | Rango | Se aplica a |
|---|---|---|---|---|---|
| `Replication:Replica:DefaultRemoteTrashDays` | Replication | entero (días) | 30 | 1–3650 | Destinos S3 que se crean después |
| `Replication:Replica:BlobHoldDays` | Replication | entero (días) | 14 | 1–90 | Retenciones nuevas |
| `Replication:Replica:MaxHeldBytesPerTarget` | Replication | tamaño | 20 GiB | 1 GiB–10 TiB | La siguiente retención |
| `Replication:Replica:MaxHeldBlobsPerTarget` | Replication | entero | 100 000 | 100–10 000 000 | Igual |
| `Replication:Replica:DefaultBindingIntervalHours` | Replication | entero (horas) | 24 | 1–168 | Vínculos que se crean después |
| `Replication:Replica:DefaultVerifySampleObjects` | Replication | entero | 100 | 0–10 000 | Destinos S3 que se crean después |
| `Replication:Replica:DefaultVerifyDeepSampleObjects` | Replication | entero | 5 | 0–100 | Igual |
| `Replication:Replica:DefaultVerifyRotationDays` | Replication | entero (días) | 30 (revisión del PR #23) | 7–365 | Igual |
| `Replication:Replica:S3PrivateAllowlist` | Replication | lista de CIDR con puertos (tipo de 0315) | vacía | hasta 32 entradas, cada una dentro de «Privada y local» | La siguiente conexión (como mucho a los 5 min, por la reutilización de conexiones) |

- Los aporta Replication con `ISettingCatalogContribution`; la pantalla genérica (0167) los muestra con tipos existentes. La lista permitida usa el mismo editor que la de Notifications (0339), en su propia sección «Réplica».
- El resto (límites, tiempos, tamaños de parte) es de **infraestructura** y sigue en configuración.
- Viajan en el volcado; ninguno es secreto.
