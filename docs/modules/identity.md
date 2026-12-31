# Módulo Identity

Épica: **E1 Identidad** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0006](../adr/0006-persistencia-metadatos-postgresql.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0009](../adr/0009-servidor-mcp.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) · Issues: [01-identidad](../../issues/README.md#e1-identidad-01-identidad)

> Este documento es el contrato del módulo para la épica E1. Las decisiones que no salen de los ADRs ni de las decisiones del usuario están marcadas como **(decisión local)** y se listan en el PR. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas).

## 1. Responsabilidad y límites

**Identity** sabe *quién* actúa. Gestiona:
- Usuarios, sus credenciales (contraseña en E1; preparado para TOTP y passkeys) y su **rol global** (`superadmin`, `admin`, `user`).
- El primer arranque (creación del superadmin) y el alta por **invitación**.
- El login interactivo de la PWA (Authorization Code + PKCE) y las **sesiones** con refresh token.
- Los **Dispositivos** como principales: vinculación por código, credencial con refresh rotatorio, revocación.
- Los **tokens** (API keys y tokens de IA) opacos con scopes y caducidad.
- El registro manual de **clientes OAuth** (clientes MCP de terceros).
- La desactivación de usuarios y la revocación en cascada de sus credenciales.
- La emisión de **eventos de seguridad** hacia el módulo Audit.

**No** hace (y dónde se hace):

| Fuera de Identity | Dónde |
|---|---|
| Decidir si un principal puede hacer una acción sobre un Nodo (ACL, herencia, intersección de scopes con el usuario) | Authorization, E3 |
| Asignar espacios y usuarios a un admin (`AdminAssignment`) y grupos | Authorization, E3 |
| Lo operativo del Dispositivo: Jobs, Ejecuciones, el vínculo con su `DeviceRoot` y su última conexión al protocolo de backup | Backup (E4). El `DeviceRoot` en sí es un Nodo de Storage (E2). Ver la frontera más abajo ([Q18](../research/05-preguntas-resueltas.md#q18)) |
| Reasignación de la propiedad de los Espacios de un usuario desactivado | Storage, E2. En el MVP no hay borrado definitivo de usuarios: solo se desactivan ([Q42](../research/05-preguntas-resueltas.md#q42)) |
| Consulta y retención de la auditoría | Audit, E3 |
| Tools MCP, confirmación humana y flujo de aprobación (Approvals) | E8. Las acciones sensibles nunca se conceden por Token ni por OAuth a clientes de IA (§6.8, [Q26](../research/05-preguntas-resueltas.md#q26)) |
| Edición de los ajustes desde la PWA | Settings, con la administración de E5 ([Q17](../research/05-preguntas-resueltas.md#q17), resuelta). Hasta entonces Identity lee sus ajustes de la configuración (§8) |
| Cliente de vinculación en el agente PC y en Android | E6, E7 |

**Frontera del Dispositivo** (decisión del usuario en [Q18](../research/05-preguntas-resueltas.md#q18), resuelta): la **credencial** y el **estado** del Dispositivo (identidad, vinculación, revocación, `relink_required`) viven en Identity. Lo **operativo** (Jobs, Ejecuciones, el vínculo del Dispositivo con su `DeviceRoot` y la última conexión del agente al protocolo de backup) vive en Backup (E4), que referencia el `DeviceId`. El `DeviceRoot` en sí es un Nodo del árbol de Storage (E2): Backup guarda la relación, no el Nodo. Los módulos se comunican por `Contracts`: eventos `DeviceLinked` y `DeviceRevoked` y consultas `IIdentityQueries.GetDeviceSummaryAsync` / `ListActiveDevicesAsync`. `Device.LastSeenAt` de Identity es el último uso de la credencial (refresco) y sirve para la gestión de seguridad; la última conexión operativa es de Backup **(interpretación del agente)**.

### Términos del módulo

Se usan los términos del [glosario](../research/01-glosario.md) (Principal, Rol global, Scope, Dispositivo, Token, Admin delegado). Además, en este módulo (recogidos también en la sección de identidad del glosario, [Q31](../research/05-preguntas-resueltas.md#q31), resuelta):

| Término | Definición |
|---|---|
| **Sesión** | Concesión de acceso de larga duración a un principal interactivo o a un Dispositivo, materializada en una cadena de refresh tokens. Tipos: `Pwa`, `Device`, `OAuthClient`. Revocar una sesión invalida todos sus tokens. |
| **Familia de refresh tokens** | Cadena de refresh tokens de una misma Sesión producida por la rotación. Si se reutiliza un refresh token ya canjeado, se revoca la familia entera (y con ella la Sesión). |
| **Invitación** | Enlace de un solo uso, con caducidad, que permite a un usuario fijar su contraseña. Propósitos: `Activation` (alta) y `PasswordReset` (restablecimiento generado por un admin). |
| **Código de vinculación** | Código corto de un solo uso que un usuario autenticado genera en la PWA y que un Dispositivo canjea por su credencial. |
| **Cliente OAuth** | Aplicación registrada en el servidor de autorización: la PWA y el agente (de primera parte, sembrados) o un cliente MCP de terceros (registro manual). |

## 2. Modelo de datos

Esquema PostgreSQL `identity` (ADR-0006, un esquema por módulo). Todas las fechas en UTC (`timestamptz`). Identificadores `uuid` (v7, generados en la aplicación) **(decisión local)**.

### 2.1 Agregados

```
User(Id, UserName, NormalizedUserName, DisplayName, Role{Superadmin|Admin|User},
     Status{PendingActivation|Active|Deactivated}, SecurityStamp,
     FailedLoginCount, LockoutEndsAt?, CreatedAt, CreatedByUserId?,
     ActivatedAt?, DeactivatedAt?, DeactivatedByUserId?, RowVersion)
     -- único NormalizedUserName

UserCredential(Id, UserId, Kind{Password}, Secret, CreatedAt, LastUsedAt?)
     -- Kind reservado para Totp y Passkey (no en E1). Único (UserId, Kind=Password)
     -- Secret = cadena PHC de Argon2id ($argon2id$v=19$m=..,t=..,p=..$salt$hash)

Invitation(Id, UserId, Purpose{Activation|PasswordReset}, TokenHash, CreatedAt,
           CreatedByUserId?, ExpiresAt, ConsumedAt?, InvalidatedAt?)
     -- como mucho una Invitation vigente por (UserId, Purpose)

Installation(Id = 1, CompletedAt, SuperadminUserId)
     -- fila única: existe ⇔ el primer arranque está completado

Device(Id, UserId, Name, Platform{Android|Windows|Linux}, CredentialId?,
       LinkedAt, RelinkedAt?, LastSeenAt?, RevokedAt?, RevokedByUserId?)
     -- CredentialId = Id de la Sesión de tipo Device vigente; null tras una reutilización
     -- Estado derivado: Revoked si RevokedAt; RelinkRequired si CredentialId es null; si no, Active
     -- RelinkedAt = última revinculación (Q34); LinkedAt no cambia al revincular

LoginLockout(UserId, SourceAddress, FailedCount, LockoutEndsAt?, LastFailureAt)
     -- solo con LockoutScope = AccountAndSourceAddress (perfil Internet, Q32, issue 0073)
     -- clave (UserId, SourceAddress); SourceAddress normalizada (IPv4 completa, IPv6 /64)
     -- un nombre de usuario inexistente no crea filas; con la cuenta ya bloqueada tampoco se crean ni actualizan filas
     -- barrido periódico: se borran las filas sin bloqueo vigente cuyo último fallo tiene más de 30 días

DeviceLinkCode(Id, UserId, CodeHash, CreatedAt, ExpiresAt, TargetDeviceId?,
               RedeemedAt?, RedeemedDeviceId?, InvalidatedAt?)
     -- como mucho un código vigente por usuario (de vinculación o de revinculación)
     -- TargetDeviceId: código de revinculación de un Device propio en RelinkRequired (Q34);
     --   null: código de vinculación de un Dispositivo nuevo

Token(Id, OwnerUserId, Kind{ApiKey|Ai}, Name, Prefix, SecretHash,
      ScopeNodeIds uuid[], ScopeActions text[], CreatedAt, ExpiresAt,
      LastUsedAt?, RevokedAt?, RevokedByUserId?)
     -- único Prefix; ExpiresAt obligatorio

OAuthClient(ClientId, DisplayName, Kind{FirstPartyPwa|FirstPartyAgent|ThirdParty},
            RedirectUris[], AllowedScopes[], RequireConsent, CreatedAt,
            CreatedByUserId?, DisabledAt?)
     -- descriptor de dominio, NO persistido por Identity (sin repositorio propio)
```

**Fuente de verdad de los clientes OAuth (decisión local)**: el almacén de aplicaciones del servidor de autorización, al que se accede solo a través de `IIdentityProvider` (`RegisterClientAsync`, `ListClientsAsync`…). `OAuthClient` es el descriptor que valida las reglas de registro (redirect URIs, scopes) antes de llamar al puerto y el que el puerto devuelve (`OAuthClientDescriptor`); los metadatos propios (`Kind`, `CreatedByUserId`, `DisabledAt`) los guarda el adaptador como propiedades de la aplicación. Con un IdP externo, el registro se haría en ese IdP.

`Device` y `Token` siguen los nombres de la [arquitectura §3](../research/03-arquitectura-propuesta.md#3-modelo-de-datos-núcleo). `Device.Revoked` y `Token.Revoked` se representan como `RevokedAt?` para conservar cuándo ocurrió.

### 2.2 Sesiones (propiedad del adaptador)

Las Sesiones y las familias de refresh tokens las persiste el adaptador OpenIddict con sus almacenes de EF Core (autorizaciones = Sesiones, tokens = refresh tokens y códigos), en el mismo esquema `identity` con prefijo `oidc_` y su propio historial de migraciones **(decisión local)**. El dominio las ve a través de `IIdentityProvider` como `SessionInfo`:

```
SessionInfo(Id, Kind{Pwa|Device|OAuthClient}, UserId, DeviceId?, ClientId,
            CreatedAt, LastUsedAt?, Status{Active|Revoked}, UserAgent?)
```

### 2.3 Reglas de dominio

| Regla | Dónde se comprueba |
|---|---|
| `UserName`: 3–64 caracteres `[a-z0-9._-]` tras normalizar a minúsculas; único **(decisión local)** | `User` |
| Política de contraseña según NIST SP 800-63B (decisión del usuario en [Q15](../research/05-preguntas-resueltas.md#q15), resuelta): la contraseña se normaliza a Unicode **NFKC** y se cuentan sus puntos de código; mínimo **12**, máximo **128** (el usuario exige un máximo de al menos 64; 128 acota el coste de Argon2id: **decisión local**); **sin reglas de composición**; se admiten espacios y cualquier carácter Unicode salvo los de control **(decisión local)**; se rechaza si está en la **lista local de contraseñas comunes** (`ICommonPasswordList`, comparación sin distinguir mayúsculas) o si contiene el nombre de usuario sin distinguir mayúsculas **(«contiene» y comparación: decisión local)**. Sin llamadas a servicios externos. Las cifras no son configurables **(decisión local)**. **Motivos** de `password_policy_violation` (lista `reasons` de la respuesta `400`, issue 0018): `too_short`, `too_long` (rechazada antes de calcular ningún hash), `contains_control_characters`, `common_password` y `contains_username`; puede haber varios a la vez | `PasswordPolicy` + `ICommonPasswordList` |
| Bloqueo: tras **5** fallos consecutivos, `LockoutEndsAt = ahora + LockoutDuration`. Durante el bloqueo no se comprueba la contraseña ni se cuentan intentos. Un login correcto o un desbloqueo ponen el contador a 0. **Al bloquearse, el contador de ese ámbito (cuenta o par) vuelve a 0**, de modo que al vencer el bloqueo se empieza de cero (revisión del PR #4, N1). Los incrementos son atómicos (`UPDATE … SET FailedLoginCount = FailedLoginCount + 1 RETURNING`, y su equivalente en `ILoginLockoutStore`). Con `LockoutScope = AccountAndSourceAddress` (perfil Internet, decisión del usuario en [Q32](../research/05-preguntas-resueltas.md#q32)) los fallos se cuentan **por par (usuario, dirección de origen normalizada: IPv4 completa, IPv6 /64) además de por cuenta**: el par se bloquea con el mismo umbral (5) y duración, y la cuenta con un umbral más alto (`AccountLockoutThresholdInternet`, 50 por defecto, configurable, confirmado por el usuario); el desbloqueo borra los pares y el bloqueo de la cuenta (issue 0073) | `User`, `LoginLockout` |
| Solo un usuario `Active` puede autenticarse. `PendingActivation` y `Deactivated` no | `User` |
| Puede haber **varios** `superadmin` y siempre existe al menos uno `Active`: no se puede degradar ni desactivar al último; nadie cambia su propio rol ni se desactiva a sí mismo (decisión del usuario en [Q20](../research/05-preguntas-resueltas.md#q20), resuelta) | `UserManagementPolicy` |
| Un `admin` solo gestiona usuarios con rol `user` y no cambia roles; desde E3 (resuelta [Q19](../research/05-preguntas-resueltas.md#q19)) solo gestiona a los usuarios que tiene asignados (`AdminAssignment`) o que él mismo crea, según [authorization.md](authorization.md) | `UserManagementPolicy` |
| Solo el `superadmin` asigna roles; solo un `superadmin` promueve a otro usuario a `superadmin` ([Q20](../research/05-preguntas-resueltas.md#q20), resuelta) | `UserManagementPolicy` |
| Cambiar el rol, desactivar y aceptar un restablecimiento de contraseña regeneran `SecurityStamp`. Cambiar la **propia** contraseña no lo regenera: revoca explícitamente las demás Sesiones `Pwa` y `OAuthClient` y conserva la actual (§6.5) | `User` |
| Una Invitación o un Código de vinculación se consumen una sola vez y caducan | `Invitation`, `DeviceLinkCode` |
| Un Token tiene `ExpiresAt` obligatorio, no superior a `ApiTokenMaxLifetime`, y `ScopeActions` no vacío y sin `share`, `admin` ni `token.issue` | `Token` |
| Las acciones de `ScopeActions` pertenecen al catálogo de ADR-0007 | `Token` |
| Un Dispositivo revocado no vuelve a estar activo; para volver a vincularlo se crea otro `Device`. Un Dispositivo en `RelinkRequired` se **revincula sobre el mismo `Device`** (decisión del usuario en [Q34](../research/05-preguntas-resueltas.md#q34), resuelta): recibe una credencial nueva y conserva su `DeviceId`, su nombre, su plataforma y, por tanto, su `DeviceRoot`, sus Jobs y su historial; no se crea otro `Device` (§6.6) | `Device` |
| Un código de revinculación solo lo emite el **propietario** del `Device` y solo si está en `RelinkRequired`; al canjearlo, el `Device` tiene que seguir en `RelinkRequired`, ser del usuario del código y su plataforma tiene que coincidir con la del canje **(decisión del agente)** | `Device`, `DeviceLinkCode` |
| Solo el **propietario** de un `Device` `Active` puede forzar `RelinkRequired` (anula `CredentialId` y revoca su Sesión); después lo revincula sobre el mismo `Device` (decisión del usuario en [Q69](../research/05-preguntas-resueltas.md#q69), resuelta; §6.6) | `Device` |

## 3. Puertos

### 3.1 Puertos de salida (en `DeviceCloud.Identity.Application`)

```csharp
public interface IUserRepository
{
    Task<User?> GetAsync(UserId id, CancellationToken ct);
    Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct);
    Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct);
    Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct);
    Task AddAsync(User user, CancellationToken ct);
    Task UpdateAsync(User user, CancellationToken ct);            // concurrencia optimista por RowVersion
}

public interface IInstallationRepository
{
    Task<bool> IsCompletedAsync(CancellationToken ct);
    // Inserta la fila única y el superadmin en una transacción; false si otra petición ganó la carrera.
    Task<bool> TryCompleteAsync(User superadmin, UserCredential password, CancellationToken ct);
}

public interface IInvitationRepository
{
    Task<Invitation?> FindActiveByTokenHashAsync(SecretHash hash, CancellationToken ct);
    Task AddAsync(Invitation invitation, CancellationToken ct);     // invalida la vigente del mismo propósito
    Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct); // atómico, con el aviso (12.1)
}

public interface IDeviceRepository
{
    Task<Device?> GetAsync(DeviceId id, CancellationToken ct);
    Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct);
    Task AddAsync(Device device, CancellationToken ct);
    Task UpdateAsync(Device device, CancellationToken ct);
}

public interface IDeviceLinkCodeRepository
{
    Task AddAsync(DeviceLinkCode code, CancellationToken ct);       // invalida el vigente del usuario
    // Lectura sin consumir (para validar la revinculación antes de canjear); null si no está vigente.
    Task<DeviceLinkCode?> FindActiveAsync(SecretHash hash, DateTimeOffset at, CancellationToken ct);
    // Atómico: marca el código como canjeado solo si está vigente; devuelve null si no.
    Task<DeviceLinkCode?> TryRedeemAsync(SecretHash hash, DateTimeOffset at, DeviceId deviceId, CancellationToken ct);
    // Invalida el código vigente cuyo TargetDeviceId es ese Dispositivo (al revocarlo). Q34.
    Task InvalidateActiveForDeviceAsync(DeviceId deviceId, DateTimeOffset at, CancellationToken ct);
}

public interface ITokenStore
{
    Task AddAsync(Token token, CancellationToken ct);
    Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct);   // 0031
    Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct);
    Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct);
    Task UpdateAsync(Token token, CancellationToken ct);
    Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct);
}

public interface ILoginLockoutStore      // solo LockoutScope = AccountAndSourceAddress (0073)
{
    Task<LoginLockout?> GetAsync(UserId userId, SourceAddress address, CancellationToken ct);
    // Sin lectura-modificación-escritura: operaciones atómicas en PostgreSQL (revisión del PR #4, N4).
    // INSERT … ON CONFLICT (UserId, SourceAddress) DO UPDATE SET FailedCount = FailedCount + 1, LastFailureAt = @at
    // RETURNING FailedCount: devuelve el contador ya incrementado.
    Task<int> RegisterFailureAsync(UserId userId, SourceAddress address, DateTimeOffset at, CancellationToken ct);
    // UPDATE condicional (WHERE FailedCount >= @threshold): fija LockoutEndsAt y pone FailedCount = 0. Devuelve si bloqueó
    // (solo una de varias peticiones concurrentes bloquea y audita).
    Task<bool> TryLockAsync(UserId userId, SourceAddress address, int threshold, DateTimeOffset until, CancellationToken ct);
    Task ResetAsync(UserId userId, SourceAddress address, CancellationToken ct);      // login correcto: FailedCount = 0
    Task<int> ClearAsync(UserId userId, CancellationToken ct);       // desbloqueo: borra todos los pares
    Task<int> SweepAsync(DateTimeOffset lastFailureBefore, int batch, CancellationToken ct);   // barrido periódico
}

public interface IPasswordHasher
{
    string Hash(string password);                                   // cadena PHC
    PasswordVerification Verify(string password, string phc);      // Failed | Succeeded | SucceededRehashNeeded
}

public interface ICommonPasswordList        // Q15: lista local incluida en la imagen, sin llamadas externas
{
    bool Contains(string normalizedPassword);                       // NFKC; comparación sin distinguir mayúsculas
}

public interface IInstallationCodeStore     // Q23: código de instalación de un solo uso (decisión local: solo en memoria)
{
    // La generación y la impresión no son parte del puerto: las hace el adaptador al arrancar (ver «Implementado en el issue 0021»).
    bool Verify(string? code);                                      // normaliza lo escrito; tiempo constante; false si no hay código vigente; no lo consume
    void Invalidate();                                              // al completar el primer arranque
}

public interface ISecretGenerator
{
    GeneratedSecret NewInvitationToken();     // 256 bits, base64url
    GeneratedSecret NewDeviceLinkCode();      // 8 símbolos Crockford base32, se muestra XXXX-XXXX
    GeneratedToken NewToken(TokenKind kind);  // prefijo público + secreto de 256 bits
    SecretHash HashSecret(string secret);     // SHA-256 (los secretos son aleatorios de alta entropía)
}

public interface IIdentitySettings
{
    IdentitySettingsSnapshot Current { get; }   // ver §8
}

public interface IIdentityEventPublisher
{
    Task PublishAsync(IIdentityEvent @event, CancellationToken ct);   // ver §7; mecanismo decidido en Q36
}
```

Además se usan `TimeProvider` (.NET) para el reloj y, del módulo Audit, `IAuditLog` (ver §3.3).

**Implementación de la persistencia (issue 0017)**. Los seis primeros puertos están en `DeviceCloud.Identity.Application/Ports` y los implementa `DeviceCloud.Identity.Infrastructure` (`IdentityDbContext`, esquema `identity`, historial `identity.__ef_migrations_history`, migraciones en `Persistence/Migrations`). Diferencias y precisiones respecto de las firmas de arriba (decisiones del agente):

- `IUserRepository` añade `AddAsync(User, UserCredential)` (usuario y credencial en una transacción), `GetPasswordCredentialAsync` y `SavePasswordCredentialAsync`: la spec no tenía ningún puerto para `UserCredential`. `AddAsync` lanza `IdentityDomainException(username_taken)` y no guarda nada si el nombre normalizado existe.
- `RowVersion` no está en el dominio: es una propiedad sombra asignada a la columna de sistema `xmin` en `User`, `Device` y `Token`. Un conflicto lanza `IdentityConcurrencyException` (definida en Application). `UpdateAsync` exige que el agregado se haya leído en el mismo ámbito (un `DbContext` por petición); si no, lanza `InvalidOperationException`.
- `UserQuery(Role?, Status?, Skip, Take)` y `TokenQuery(Owner?, IncludeRevoked, Skip, Take)`: filtros mínimos; las pantallas de 0025 y 0031 los ampliarán.
- `IInvitationRepository.FindActiveByTokenHashAsync` no recibe la hora: usa el `TimeProvider` registrado. `AddAsync` invalida (con `CreatedAt`) la Invitación sin consumir del mismo (usuario, propósito) y inserta la nueva en una transacción; el índice único parcial lo garantiza también ante carreras. Lo mismo hace `IDeviceLinkCodeRepository.AddAsync` con el código vigente del usuario.
- `TryRedeemAsync` comprueba en el mismo `UPDATE` que, si el código tiene `TargetDeviceId`, coincide con el Dispositivo del canje.
- **Implementado en el issue 0021** (primer arranque): casos de uso `GetSetupStatus` y `CompleteSetup` en `Identity.Application/Setup`; `CompleteSetup` devuelve `CompleteSetupResult(UserId?, ErrorCode?, Reasons)` (sin excepciones) con los códigos `setup_already_completed`, `installation_code_invalid`, `invalid_username`, `invalid_display_name` y `password_policy_violation` (constantes nuevas en `IdentityErrorCodes`). Orden: Instalación existente → 409 sin auditar; código → 403 auditado como `identity.access.denied` (`Details`: `reason`, `operation`; nunca el código escrito); nombre de usuario; política; `TryCompleteAsync` (si pierde la carrera, 409). Al completar se invalida el código y se auditan `identity.setup.completed` e `identity.user.created` (principal anónimo, `TargetId` = el superadmin). Adaptador: `InstallationCodeStore` (singleton, `Issue()` genera 12 símbolos Crockford con `RandomNumberGenerator`; `Verify` normaliza mayúsculas, guiones, espacios, `O`→`0`, `I`/`L`→`1` y compara 12 bytes en tiempo constante) e `IInstallationCodeOutput` (por defecto `ConsoleInstallationCodeOutput`, escribe en `Console.Out`). El Host, tras las migraciones, ejecuta `InstallationCodeHostedService`: si no existe la Instalación (o no se puede comprobar: falla cerrado) emite e imprime un código nuevo; escribe por `ILogger` solo un aviso sin el código. REST en `DeviceCloud.Api/Setup` (`SetupStatusResponse`, `CompleteSetupRequest`, `CompleteSetupResponse`); errores como Problem Details con `code` y, en la política, `reasons`. Límite de peticiones: `AddRateLimiter` con la política `setup` (ventana fija de 1 minuto, `RateLimitPerMinute` por dirección; IPv6 agrupada por /64), solo en `POST /api/setup`; `429` con Problem Details (`code = rate_limited`) y `Retry-After`. `DeviceCloud.Api` referencia ahora el *framework* compartido de ASP.NET Core.
- `TryCompleteAsync` inserta usuario, credencial y la fila `Installation` (clave primaria con `Id = 1`, sin clave foránea a `users`) en una sola transacción; el perdedor de la carrera recibe `false` (también si choca antes en el nombre de usuario).
- Columnas con los nombres de §2.1 (PascalCase entrecomillado), enumeraciones como texto, `ScopeNodeIds uuid[]` y `ScopeActions text[]`, hashes `bytea`. Restricciones: `ux_users_normalized_username`, `ux_tokens_prefix`, `ux_invitations_token_hash`, `ux_device_link_codes_code_hash`, `ux_user_credentials_user_kind` e índices únicos parciales `ux_invitations_current_per_user_purpose` y `ux_device_link_codes_current_per_user`.
- Registro: `services.AddIdentityModule(o => o.ConnectionString = …)` en Infrastructure y `builder.AddIdentityModule()` en el Host, que lee `ConnectionStrings:DeviceCloud` y `Identity:ApplyMigrationsOnStartup` (por defecto `true`). Sin cadena de conexión el módulo no se registra (hasta que un issue posterior haga obligatoria la base de datos); con una cadena inaccesible el Host no arranca y el mensaje indica host, puerto y base de datos, sin la contraseña.
- Nuevas migraciones: `dotnet dotnet-ef migrations add NOMBRE -p src/Server/Modules/Identity/DeviceCloud.Identity.Infrastructure -o Persistence/Migrations` (herramienta local `dotnet-ef` 10.0.15 en `.config/dotnet-tools.json`).
- **Implementado en el issue 0030** (emisión y validación de Tokens): `IssueToken` y `ValidateToken` en `Identity.Application/Tokens`; `TokenFormat` en Domain (formato `dc_ak_`/`dc_ai_` + prefijo de 12 + `_` + secreto) y el puerto `ISecretGenerator` reducido a lo que se usa (`NewToken(kind)` y `HashToken(token)`; las Invitaciones siguen con su generador estático), con `SecretGenerator` en Infrastructure (prefijo con `RandomNumberGenerator`, secreto de 32 bytes en base64url, SHA-256 del token completo). `IssueToken(IssueTokenCommand)` recibe primitivas (`kind` = `api_key` o `ai`; `scopeNodeIds` como texto) y devuelve `IssueTokenResult`; exige un usuario `Active` (si no, `insufficient_role` auditado como `identity.access.denied`), un `kind` válido (`invalid_token_kind`, código nuevo), al menos un Nodo bien formado (`invalid_scope`; el dominio acepta la lista vacía, la emisión no) y delega el resto en `Token.Issue`. Audita `identity.token.issued` con `Details` `kind`, `prefix`, `actions` y `expiresAt` (nunca el secreto). `ValidateToken.ExecuteAsync(bearer)` devuelve el `CurrentPrincipal` (`Type = Token`, `PrincipalId` = TokenId, `UserId` = propietario, `Role` vigente del propietario, `Scope`, sin Sesión) o `null`; el tipo del marcador debe coincidir con el `Kind` guardado; `LastUsedAt` se escribe como mucho una vez por minuto y un conflicto de concurrencia al escribirlo se ignora. Los rechazos incrementan el contador `identity.token.rejected` (medidor `DeviceCloud.Identity`, etiqueta `reason`) y no se auditan.
- **Implementado en el issue 0031** (listar y revocar Tokens): `ListTokens` y `RevokeToken` en `Identity.Application/Tokens/TokenManagement.cs`; `ITokenStore` gana `FindByIdAsync`; `UserOperation` gana `ManageTokens` (misma tabla que el resto: `superadmin` sobre cualquiera, `admin` sobre `user`, cada uno sobre sí mismo). Ambos releen el rol del actor en BD y exigen que esté `Active` (si no, `insufficient_role` + `identity.access.denied`). `ListTokens(actor, ownerId?, includeRevoked)` devuelve `TokenSummary` (sin secreto ni hash; del más reciente al más antiguo); un `user` que pide los de otro, exista o no, recibe `403 user_not_manageable` auditado; un `admin` o `superadmin` con un `ownerId` inexistente recibe `404 user_not_found`. `RevokeToken(actor, tokenId)`: Token inexistente o, para un `user`, ajeno, es `404 token_not_found` (no se revela su existencia, sin auditoría); un `admin` sobre un propietario no gestionable recibe `403 user_not_manageable` auditado; ya revocado, `409 token_already_revoked`; un conflicto de concurrencia, `409 concurrent_update`. Audita `identity.token.revoked` (principal = quien revoca, `TargetId` = el Token, `Details` `prefix` y `owner`) y publica `TokenRevoked(TokenId, OwnerUserId)` tras el commit. La revocación es inmediata porque `ValidateToken` lee el almacén en cada petición. Endpoints: `GET /api/tokens` y `POST /api/tokens/{id}/revoke` (`204`), ambos con `RequireInteractiveSession`. `RevokeAllByOwnerAsync` ya existía (lo usará 0033).
- REST (0030): `POST /api/tokens` en `DeviceCloud.Api/Tokens` (`RequireInteractiveSession("token.issue")`; `201` con `Cache-Control: no-store`). El manejador `OpaqueTokenAuthentication` (esquema `DeviceCloud.OpaqueToken`, en `DeviceCloud.Api/Security`) autentica los bearers `dc_ak_`/`dc_ai_` y escribe claims propios (`dc_kind = token`, `dc_token`, `dc_scope_node`, `dc_scope_action`, `dc_role`) que `CurrentPrincipalMapper` traduce al principal; el *policy scheme* del Host elige por el marcador (`OpaqueTokenAuthentication.IsOpaqueTokenRequest`). Un Token no válido responde `401` con `WWW-Authenticate: Bearer error="invalid_token"` y Problem Details `code = invalid_token`. `GET /api/me` añade `scope {scopeNodeIds, scopeActions}` cuando `principalType` es `token`.
- `ILoginLockoutStore` (0073) no se implementa aquí. **Implementado (revisión final de E1)**: el contador del usuario (§2.3) va por el puerto `IUserLockoutStore` (`Identity.Application/Ports/Persistence.cs`, adaptador `UserLockoutStore` en `Persistence/Repositories.cs`), con tres sentencias de una fila y sin `xmin`:
  - `RegisterFailedLoginAsync(id, now, duration)` hace un `UPDATE … SET FailedLoginCount = FailedLoginCount + 1 … RETURNING`. Si la cuenta ya está bloqueada en `now`, no cuenta (`NotCounted`). El fallo que llega a 5 fija `LockoutEndsAt = now + duration`, pone el contador a 0 y es el único que devuelve `LockedNow`, así que `identity.user.locked` se audita una sola vez.
  - `TryRegisterSuccessfulLoginAsync(id, now)` pone el contador a 0 con la condición de que el usuario esté `Active` y no esté bloqueado en `now`. Si un bloqueo concurrente llega antes, el login y `ChangeOwnPassword` se rechazan como bloqueados.
  - `UnlockAsync(id)` desbloquea sin condición. Lo usa `AccountUnlock` (`UnlockUser` y `RecoverAccess`), que ya no devuelve `concurrent_update`.
  - `AuthenticatePassword` y `ChangeOwnPassword` ya no reescriben el usuario; un fallo nunca se pierde por un conflicto. Si el usuario estaba cargado en el mismo ámbito, se recarga para que un `UpdateAsync` posterior no entre en conflicto.

### 3.2 `IIdentityProvider` (puerto hacia el servidor de autorización)

ADR-0008 sitúa el IdP detrás de `IIdentityProvider`. El servidor de autorización (OpenIddict por defecto, Keycloak/Authentik en el futuro) formatea y valida tokens OAuth; las **reglas** (credenciales, bloqueo, estado del usuario, canje del código) viven en `Application`. El puerto tiene dos caras:

**Salida** (la aplicación gestiona Sesiones y clientes):

```csharp
public interface IIdentityProvider
{
    Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct);
    Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct);
    // Revoca todas las Sesiones que cumplen el filtro (usuario, tipo, Dispositivo o cliente), excluyendo
    // opcionalmente una Sesión concreta (SessionQuery.ExceptSessionId, lo usa ChangeOwnPassword). Devuelve cuántas.
    Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct);

    Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct);
    Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct);
    Task DisableClientAsync(ClientId clientId, CancellationToken ct);   // revoca también sus Sesiones
    Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct);
}
```

**Entrada** (el adaptador pide decisiones a la aplicación durante los flujos OAuth). Es una fachada de casos de uso de `Application`, implementada allí y consumida por el adaptador:

```csharp
public interface IIdentityGrantService
{
    Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct);
    Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct);
    // Al refrescar y al validar un access token. Lo que comprueba depende del tipo de Sesión (tabla de §6.5).
    // Devuelve el SessionSubject con el rol ACTUAL del usuario (leído de BD), no el del token.
    Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct);
    Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct);
    // ValidateSessionAsync denegó una Sesión (al refrescar o en un access token): se revoca y se audita identity.session.revoked.
    Task OnSessionInvalidatedAsync(SessionId session, SessionSubject subject, GrantDenialReason reason, CancellationToken ct);
    // Un cliente revocó un token en /connect/revoke: se revoca la Sesión entera (razón token_revoked).
    Task OnTokenRevokedAsync(SessionId session, UserId user, CancellationToken ct);
}

public sealed record SessionSubject(UserId UserId, GlobalRole Role, SessionKind Kind,
                                    DeviceId? DeviceId, ClientId ClientId, string SecurityStamp,
                                    SessionId? Session = null);
// Session: la Sesión del token (refresh o access) que se valida; null en el login y en la vinculación,
// donde la Sesión aún no existe. ValidateSession la necesita para la regla de Device.CredentialId (issue 0034).
// GrantDecision = Granted(SessionSubject) | Denied(GrantDenialReason)
```

La suite de contrato de `IIdentityProvider` (ADR-0017, issue 0034) cubre ambas caras: operaciones de salida y comportamiento observable de los flujos (PKCE obligatorio, rotación, detección de reutilización, revocación, duraciones).

### 3.3 Puertos de otros módulos que usa Identity

`IAuditLog` es el puerto del módulo Audit ([arquitectura §2](../research/03-arquitectura-propuesta.md#2-módulos-monolito-modular)). Para que Identity lo use sin tocar internals, su interfaz se publica en `DeviceCloud.Audit.Contracts` (decisión del usuario en [Q8](../research/05-preguntas-resueltas.md#q8), resuelta). E1 aporta una implementación mínima (issue 0020); E3 la amplía.

```csharp
public interface IAuditLog
{
    Task RecordAsync(AuditRecord record, CancellationToken ct);
}

public sealed record AuditRecord(
    DateTimeOffset At,
    AuditPrincipal Principal,          // Type{User|Device|Token|Anonymous|System}, Id?, OnBehalfOfUserId?
    string Action,                     // p. ej. "identity.login.failed" (catálogo en §7)
    AuditOutcome Outcome,              // Succeeded | Failed | Denied
    Guid? NodeId,                      // null en identidad
    Guid? TargetId,                    // usuario, Dispositivo, token o cliente afectado
    IReadOnlyDictionary<string, string> Details, // sin secretos
    string? SourceAddress);
```

Se corresponde con `AuditEntry(Id, At, Principal, Action, NodeId?, Details)` de la arquitectura; `Outcome`, `TargetId` y `SourceAddress` se guardan dentro de `Details` en la tabla mínima **(decisión local)**.

> **Implementado en el issue 0020.** `Details` (jsonb) tiene la forma `{"outcome", "targetId", "sourceAddress", "onBehalfOfUserId", "data": {…detalles del llamador…}}` (los valores ausentes se omiten; los detalles del llamador van anidados en `data` para no colisionar). `RecordAsync` lanza `InvalidAuditRecordException` (error de programación, no se escribe nada) si el registro es inválido o una clave de `Details` contiene como palabra `password`, `token`, `code`, `secret` o `authorization` (separando por no alfanuméricos y por mayúsculas: `refresh_token`, `newPassword`). Un fallo de almacenamiento no se propaga: se registra un error `Audit entry lost: {Action} …` y la operación de negocio no se deshace. Las acciones del catálogo (§7.2 y §13.2) son constantes de `IdentityAuditActions` en `Identity.Contracts`. El Host registra Audit con la misma cadena `ConnectionStrings:DeviceCloud` y aplica sus migraciones al arrancar salvo `Audit:ApplyMigrationsOnStartup=false`.

### 3.4 Contratos públicos (`DeviceCloud.Identity.Contracts`)

Según la decisión del usuario en Q8 (resuelta): DTOs de casos de uso, la fachada `IIdentityQueries` (consultas que otros módulos pueden inyectar: `GetUserSummaryAsync`, `IsUserActiveAsync`, `GetDeviceOwnerAsync`) y los eventos de §7.

> **Ampliado por E2** ([storage.md §3.4](storage.md#34-puertos-y-fachadas-de-otros-módulos-que-usa-storage)): el issue 0048 crea `IIdentityQueries` (con `GetDeviceSummaryAsync`, `ListUsersAsync` filtrable por estado, por rol y por creador (`CreatedByUserId`) —los dos últimos, filtros aditivos para 0324 y 0090 (auditoría de coherencia, 2026-11-24, hallazgo I9)— y `ListActiveDevicesAsync`), la interfaz de manejadores `IIdentityEventHandler<T>` y la publicación de `UserCreated`. **E4** (issue 0122) añade `RelinkedAt` al resumen de `GetDeviceSummaryAsync` (cambio aditivo), para que Backup corte las Ejecuciones abiertas antes de una revinculación. Incluye `CurrentPrincipal`, la representación del principal autenticado que usarán Authorization (E3) y los adaptadores de entrada:

> **Implementado en 0048** (`IIdentityQueries.cs` en `DeviceCloud.Identity.Contracts`; implementación `IdentityQueries` en `Identity.Application`): `GetUserSummaryAsync(Guid)` → `IdentityUserSummary?` (Id, UserName, DisplayName, Role, Status, CreatedByUserId); `IsUserActiveAsync(Guid)`; `GetDeviceOwnerAsync(Guid)` → `Guid?` (también para un Dispositivo revocado); `GetDeviceSummaryAsync(Guid)` → `IdentityDeviceSummary?` (Id, UserId, Name, Platform, Status); `ListUsersAsync(IdentityUserFilter)` (filtros `Status`, `Role` y `CreatedByUserId` que se combinan con AND, orden por nombre de usuario, `Skip`/`Take` con `Take` máximo 500) y `ListActiveDevicesAsync(skip, take)` (Dispositivos no revocados: incluye `RelinkRequired`, que conserva su `DeviceRoot`). Los enums `IdentityUserStatus`, `IdentityDeviceStatus` e `IdentityDevicePlatform` repiten los valores del dominio, que Contracts no puede referenciar, y llevan el prefijo para no chocar con ellos **(decisión local)**. La consulta de Dispositivos no revocados sale del puerto `IDeviceDirectory` de Application, separado de `IDeviceRepository` **(decisión local)**. El publicador `IIdentityEventPublisher` ya existía desde E1 y sigue en Application; Storage tiene el suyo (`IStorageEventPublisher`, con el mismo patrón) en `Storage.Contracts`.
>
> **0150** añade `ListAllDevicesAsync(skip, take)`: como `ListActiveDevicesAsync`, pero también con los Dispositivos revocados (panel de salud, [backup.md §14.2](backup.md#142-panel-de-salud-backups)).

```csharp
public sealed record CurrentPrincipal(
    PrincipalType Type,            // User | Device | Token
    Guid PrincipalId,              // UserId, DeviceId o TokenId
    Guid UserId,                   // usuario propietario (el mismo si Type = User)
    GlobalRole Role,               // rol global del usuario propietario
    TokenScope? Scope,             // solo Type = Token: ScopeNodeIds + ScopeActions
    Guid? SessionId,
    SessionKind? SessionKind);     // Pwa | Device | OAuthClient (claim dc_kind); null si Type = Token
```

**Catálogo de códigos de error (revisión final de E1).** El catálogo público de códigos estables es `DeviceCloud.Identity.Contracts.IdentityErrorCodes`; los adaptadores de entrada lo usan sin referenciar el dominio. El dominio, que no ve `Contracts` (ADR-0002), conserva en `DeviceCloud.Identity.Domain.Errors.DomainErrorCodes` solo los códigos que lanza él mismo (con `IdentityDomainException`); un test unitario (`ErrorCodeCatalogTests`) comprueba que cada uno está en el catálogo con el mismo valor. El test de arquitectura `InboundSourceRulesTests` lee el código fuente de los adaptadores de entrada y falla si nombran el `Domain` o la `Infrastructure` de un módulo (`using` o nombre cualificado): las constantes se copian al compilar y no dejan dependencia en el IL. Las referencias de csproj ya las cubre `ProjectDependencyRules`.

## 4. Adaptadores previstos

| Adaptador | Proyecto | Puerto | Notas |
|---|---|---|---|
| Persistencia EF Core + PostgreSQL | `DeviceCloud.Identity.Infrastructure` | `IUserRepository`, `IInstallationRepository`, `IInvitationRepository`, `IDeviceRepository`, `IDeviceLinkCodeRepository`, `ITokenStore`, `ILoginLockoutStore` | `IdentityDbContext`, esquema `identity`, migraciones del módulo |
| Argon2id | `DeviceCloud.Identity.Infrastructure` | `IPasswordHasher` | `Konscious.Security.Cryptography.Argon2` (dependencia aprobada por el usuario en [Q21](../research/05-preguntas-resueltas.md#q21), resuelta), m = 64 MiB, t = 3, p = 1 configurables |
| Lista de contraseñas comunes | `DeviceCloud.Identity.Infrastructure` | `ICommonPasswordList` | Fichero incluido como recurso del ensamblado (dentro de la imagen), cargado una vez en un conjunto en memoria. Lista: las 100 000 contraseñas más comunes de SecLists, licencia MIT ([Q66](../research/05-preguntas-resueltas.md#q66), resuelta) |
| Código de instalación | `DeviceCloud.Identity.Infrastructure` | `IInstallationCodeStore` | Singleton en memoria; el código se escribe en la salida estándar del contenedor, no por `ILogger` (no llega a los logs exportados por OpenTelemetry) **(decisión local)** |
| Generador de secretos | `DeviceCloud.Identity.Infrastructure` | `ISecretGenerator` | `RandomNumberGenerator` y `SHA256` de .NET |
| Ajustes desde configuración | `DeviceCloud.Identity.Infrastructure` | `IIdentitySettings` | `IOptionsMonitor` con validación al arrancar, desde variables de entorno ([Q17](../research/05-preguntas-resueltas.md#q17), resuelta) |
| Publicador de eventos en proceso | `DeviceCloud.Identity.Infrastructure` | `IIdentityEventPublisher` | Despacho síncrono a los `IIdentityEventHandler<T>` registrados en DI tras el commit; sin outbox ([Q36](../research/05-preguntas-resueltas.md#q36), resuelta) |
| **OpenIddict** (servidor y validación) | `DeviceCloud.Adapters.Identity.OpenIddict` | `IIdentityProvider` | OpenIddict 7.x (ADR-0008); almacenes EF Core con prefijo `oidc_`; endpoints `/connect/*` en modo *passthrough* que llaman a `IIdentityGrantService` |
| Anillo de Data Protection y claves del servidor (0022) | `DeviceCloud.Adapters.Identity.OpenIddict` | Data Protection, validación de Access Tokens | `OidcDbContext` (esquema `identity`, historial `__ef_migrations_history_oidc`): `oidc_applications`, `oidc_authorizations`, `oidc_scopes`, `oidc_tokens`, `data_protection_keys` y `oidc_keys` (claves RSA 2048 de firma y cifrado, con la privada protegida por Data Protection). El anillo se cifra con el certificado de la instalación (ADR-0046) |

#### Implementado en el issue 0022

- **Ajustes**: `DataProtection:CertificatePath` (por defecto `/run/secrets/dataprotection_cert`) y `DataProtection:PreviousCertificatePaths`. El certificado es obligatorio siempre que se registra el módulo, en cualquier entorno (**decisión local**). Si falta (`certificate_missing`) o no sirve (`certificate_invalid`: no es PFX, sin clave privada o no RSA), `Program.cs` escribe el motivo y la ruta en la salida de error y sale con código 1; el anillo no se regenera nunca en silencio.
- **Arranque** (con `ApplyMigrationsOnStartup`): migrar `OidcDbContext`, crear o cargar las claves del servidor y sembrar los clientes de primera parte `devicecloud-pwa` (público, código + PKCE S256, `{PublicUrl}/auth/callback` por cada URL pública) y `devicecloud-agent` (refresco y permiso del grant de vinculación, aún no habilitado). Se actualizan por `client_id` en cada arranque. Sin esa opción las claves se cargan en la primera petición.
- **Servidor**: solo `authorization_code` y `refresh_token`, PKCE obligatorio y solo S256, sin requisito de transporte seguro (LAN en HTTP). El `issuer` **ya no se deriva de la petición** (cambio de 0024, decisión del usuario del 2026-11-30, que sustituye a la decisión de 0022): es fijo e igual a `IIdentitySettings.Current.CanonicalPublicUrl` (la primera de `Identity:PublicUrls`), de modo que un token vale por cualquiera de las URL públicas configuradas y la cabecera `Host` no influye en los metadatos (`FixedMetadataUrls` reescribe también las URL de los endpoints del documento de descubrimiento) ni en la validación. `/connect/authorize` y `/connect/token` son marcadores (redirigen a `/login` y responden `unsupported_grant_type`) hasta 0023/0024/0028; `/connect/userinfo` devuelve `sub` y `dc_role`. Los errores de `/connect/authorize` son siempre `400` con cuerpo de texto de OpenIddict.
- **Validación y principal**: esquema de política `DeviceCloud` que reenvía a la validación de OpenIddict (la rama de los Tokens opacos, prefijos `dc_ak_` y `dc_ai_` de 0030, llega con 0033). `DeviceCloud.Api` expone `ICurrentPrincipalAccessor` y `RequireCurrentPrincipal()`; el mapeo a `CurrentPrincipal` devuelve 401 si falta o es desconocido `dc_kind`, si `sub` no es un Guid o si `dc_session` está mal formado; con `dc_kind=device` el principal es el Dispositivo (`dc_device`). `dc_role` es informativo (desconocido = `User`). `/health*` no pasa por la autenticación para responder sin PostgreSQL.
- **Contracts**: `CurrentPrincipal` y copia de `GlobalRole` en `Identity.Contracts`; `ClientId` en el dominio. Las formas de `PasswordLogin`, `DeviceLinkRedemption` y los registros de cliente de `IIdentityProvider` son provisionales hasta 0023, 0024 y 0028.
| Auditoría mínima | `DeviceCloud.Audit.Infrastructure` | `IAuditLog` | Tabla `audit.audit_entries`, solo inserción |
| API REST | `DeviceCloud.Api` | casos de uso | Minimal APIs bajo `/api`; esquemas de autenticación (ver §6.1) |

#### Implementado en el issue 0023

- **Casos de uso** (`Identity.Application/Login`): `AuthenticatePassword` (nombre normalizado → una sola verificación Argon2id, contra `DummyHash` si no hay usuario ni credencial → estado, bloqueo, contador, `rehash` si los parámetros son antiguos, auditoría), `ValidateSession` (Sesiones `Pwa`, `OAuthClient` y `Device`: usuario activo y, salvo en las de `Device`, mismo `SecurityStamp`; devuelve el rol vigente; un bloqueo no cierra Sesiones), `IdentityGrantService` (fachada de `IIdentityGrantService`; `RedeemDeviceLinkCodeAsync` lanza `NotImplementedException` hasta 0028), `SignInWithPassword` y `GetCurrentUser` (solo tipos primitivos, para los adaptadores de entrada) y `CheckInteractiveSession`.
- **Auditoría**: `identity.login.succeeded` (principal anónimo, `TargetId` = usuario), `identity.login.failed` (`Details.reason`: `bad_password`, `unknown_user`, `pending`, `deactivated`, `locked`, `concurrent_update`; nunca la contraseña) e `identity.user.locked` (principal sistema, `scope = account`). La respuesta es siempre la misma denegación (`invalid_credentials`). Constantes nuevas en `IdentityErrorCodes`: `invalid_credentials`, `interactive_session_required`, `session_kind_not_allowed`.
- **REST**: `POST /api/auth/login` (`{userName, password}`) → `204` y cookie `__Host-dc.auth` (HttpOnly, Secure, SameSite=Strict, 10 minutos, sin renovación), o `401 invalid_credentials`; política de límite `login` (misma ventana que `setup`). `GET /api/me` → `{id, userName, displayName, role, principalType}` (`401` si el usuario ya no está activo). La cookie solo la lee `/connect/authorize`: el esquema `DeviceCloud.Login` no es el de la API. `/connect/authorize` solo admite `GET` (un `POST` es `405`) y solo el cliente `devicecloud-pwa`: el adaptador fija el tipo `Pwa` según el cliente, nunca lo lee de la cookie; cualquier otro cliente recibe `unauthorized_client` hasta 0032 (Sesión `OAuthClient`) (revisión final de E1). Nombres compartidos en `IdentityAuthentication` (`Identity.Contracts`).
- **OpenIddict**: `/connect/authorize` sin cookie válida redirige a `/login?request=<ruta y query de authorize codificadas>` (la PWA solo debe seguir una `request` que empiece por `/connect/authorize`); con cookie crea la Sesión (entrada de autorización permanente) y emite el código con `dc_role`, `dc_kind=pwa`, `dc_session` y `dc_stamp`. `/connect/token` solo canjea el código (revalida la Sesión: usuario desactivado o `stamp` cambiado → `invalid_grant`); `refresh_token` sigue sin implementar (0024). Un `code_verifier` incorrecto revoca el código (`BurnCodeOnWrongVerifier`) y, desde la revisión final de E1, también la Sesión que `/connect/authorize` creó para él. `/connect/userinfo` devuelve `sub`, `preferred_username`, `name` y `dc_role` desde la base de datos.
- **Política `InteractiveSession`**: `RequireInteractiveSession(operation)` (filtro de endpoint en `DeviceCloud.Api`); `401` sin principal, `403 session_kind_not_allowed` para un Device, `403 interactive_session_required` para Token u OAuthClient, con auditoría `identity.access.denied` (`reason`, `operation`).
- **Pendiente para otros issues**: `LockoutScope` por dirección (0073).

#### Implementado en el issue 0024

- **`SessionQuery`**: `Kind` pasa a `Kinds` (colección; «todas las Sesiones Pwa salvo una» es `Kinds=[Pwa]` + `ExceptSessionId`). Filtros: usuario, tipos, Dispositivo, cliente, estado y Sesión excluida. `IIdentityGrantService` añade `OnSessionInvalidatedAsync` y `OnTokenRevokedAsync` (ver §3.2).
- **Casos de uso** (`Identity.Application/Sessions`, tipos primitivos para `DeviceCloud.Api`): `ListOwnSessions` (Sesiones activas del usuario de todos los tipos, la actual marcada), `RevokeOwnSession` (solo Sesiones `Pwa` y `OAuthClient` propias; ajena, inexistente o de un Dispositivo → `false` = `404 session_not_found`; una Sesión de Dispositivo se corta con `RevokeDevice` para que su estado sea coherente) y `Logout`. `IdentityGrantService` implementa `OnRefreshTokenReuseDetectedAsync` (revoca la familia y audita `identity.session.reuse_detected`, principal sistema, `TargetId` = Sesión, `Details`: `userId`, `kind`) y las dos nuevas.
- **Auditoría**: `identity.session.revoked` con `Details.reason`: `user_request` (principal = el usuario), `logout` (el usuario), `token_revoked` (el usuario), `security_stamp_changed` / `user_not_active` / `invalid_grant`... (principal sistema, al fallar `ValidateSession`). `kind` cuando se conoce.
- **Adaptador** (`DeviceCloud.Adapters.Identity.OpenIddict`): `OpenIddictIdentityProvider` (`IIdentityProvider` sobre `OidcDbContext`: una Sesión es la entrada de autorización; el tipo y el Dispositivo se guardan en sus propiedades `dc_kind` y `dc_device`, y `LastUsedAt` es la fecha del token más reciente de la Sesión; revocar marca la entrada y todos sus tokens como `revoked`, de modo que los access tokens de la familia dejan de valer a la vez; los métodos de clientes siguen sin implementar, issue 0032). `Token()` atiende `grant_type=refresh_token`: `ValidateSessionAsync` con el sello del refresh token (si falla, `OnSessionInvalidatedAsync` e `invalid_grant`), rol vigente y refresh nuevo (rotación y caducidad deslizante: 30 días desde cada canje, `PwaRefreshLifetime`). El access token lleva ahora `dc_stamp` (cifrado).
- **Handlers de OpenIddict** (`SessionHandlers.cs`): `RefreshTokenReuseDetection` (antes de `ValidateTokenEntry`: un refresh ya canjeado fuera del margen `RefreshReuseLeeway` = 0, sin gracia para Pwa ni OAuthClient, Q33, revoca la Sesión, audita y deja que OpenIddict responda `invalid_grant`; no vuelve a auditar si la Sesión ya estaba cerrada); `ValidateSessionOnAccessToken` (en la validación de cada access token: `ValidateSessionAsync`; si falla se revoca la Sesión y el token se rechaza, 401; si pasa, el claim `dc_role` se sustituye por el rol actual. Falla en cerrado, revisión final de E1: un token sin `dc_kind` conocido, sin `dc_stamp` —salvo el de una Sesión `Device`, que depende de su Sesión vigente y no del sello— o sin Sesión real —la entrada de autorización de OpenIddict, `oi_au_id`— se rechaza con `invalid_token` sin revocar nada; el arnés de pruebas emite tokens válidos: usuario, sello, Sesión y Dispositivo reales); `RevokeSessionOnTokenRevocation` (`POST /connect/revoke` de un refresh o access token revoca la Sesión entera).
- **REST** (`DeviceCloud.Api/Auth`): `GET /api/me/sessions` (desde la revisión final de E1 omite las Sesiones que nunca emitieron un access o refresh token, es decir, un `/connect/authorize` cuyo código no se canjeó: `SessionQuery.WithTokensOnly`; no se purgan, se quedan en la base de datos hasta que exista una tarea de limpieza), `DELETE /api/me/sessions/{id}` (`204` o `404 session_not_found`) y `POST /api/auth/logout` (`204`, revoca la Sesión actual y borra la cookie `__Host-dc.auth`), los tres con `RequireInteractiveSession`.
- **Estado tras el issue 0029**: `OnRefreshTokenReuseDetectedAsync` de una Sesión `Device` anula `CredentialId` con `TryClearCredentialAsync` (`WHERE Id AND CredentialId = @session AND RevokedAt IS NULL`); el Dispositivo queda en `RelinkRequired` solo si esa Sesión era la vigente (Q64). `OnSessionRefreshedAsync` refresca `Device.LastSeenAt` con una actualización condicional (como mucho una vez por minuto). Casos de uso `ListDevices`, `RenameDevice` y `RevokeDevice` en `Identity.Application/Devices` (`DeviceManagement.cs`).
- **Completado en el issue 0034**: la gracia `DeviceRefreshReuseLeeway`, la serialización de canjes por familia y la invariante «la Sesión en uso es `CredentialId`» (ver «Implementado en el issue 0034»).

#### Implementado en el issue 0025

- **Casos de uso** (`Identity.Application/Invitations`, primitivas hacia `DeviceCloud.Api`): `CreateUser`, `ReissueActivationInvitation`, `InspectInvitation`, `AcceptInvitation`, el emisor compartido `InvitationIssuer` (reutilizable por 0027 y 0040) y `CheckGlobalRole`. Los casos de uso leen otra vez el rol del actor en la base de datos (defensa en profundidad): un `user`, un actor inactivo o desconocido recibe `insufficient_role`; `admin` creando un rol distinto de `user` recibe `role_not_assignable` (`UserManagementPolicy.EvaluateCreate`). Ambas denegaciones se auditan como `identity.access.denied` (`reason`, `operation`: `user.create` o `invitation.reissue`).
- **Token**: 32 bytes de `RandomNumberGenerator` en base64url sin relleno (43 caracteres); se guarda el SHA-256 del texto. `inspect`/`accept` descartan sin tocar la base de datos un texto que no tenga esa forma. Enlace `{CanonicalPublicUrl}/invitation#<token>`. Un usuario que dejó de estar en el estado que pide el propósito (`PendingActivation` para `Activation`, `Active` para `PasswordReset`) hace el enlace inválido.
- **Aceptación**: política de contraseñas antes de consumir; luego `TryConsumeAsync` (atómico), credencial Argon2id, `User.Activate` y `UpdateAsync`. Solo propósito `Activation`; el `PasswordReset` lo cierra 0027 (hasta entonces responde `invitation_invalid` sin consumirlo).
- **Auditoría**: `identity.user.created` y `identity.invitation.issued` (principal = el admin, `TargetId` = el usuario; `Details`: `userName`, `role`, `purpose`, `expiresAt`) e `identity.invitation.accepted` (principal = el invitado). Nunca el token ni la contraseña.
- **Códigos nuevos** (`IdentityErrorCodes`): `invalid_role` (400), `insufficient_role` (403) y `user_not_found` (404).
- **Políticas de la API** (`DeviceCloud.Api/Security/RolePolicies.cs`): `RequireAdminOrAbove(op)` y `RequireSuperadmin(op)` incluyen `RequireInteractiveSession` primero (D2) y después comprueban el rol del principal (que 0024 refresca en cada petición): `403 insufficient_role` con auditoría. Reutilizables por 0026 y siguientes.
- **REST**: `POST /api/admin/users` (`201 {user{id,userName,displayName,role,status}, invitationUrl, expiresAt}`), `POST /api/admin/users/{id}/invitation` (`201 {invitationUrl, expiresAt}`), ambos con `Cache-Control: no-store` (llevan el enlace; revisión final de E1), `POST /api/invitations/inspect` y `POST /api/invitations/accept`, estos dos anónimos con la política de límite `invitations` (misma ventana que `setup` y `login`). `role` y `status` van en minúsculas (`user`, `admin`, `superadmin`; `pendingactivation`, `active`, `deactivated`).
- **Tests de integración**: `OidcTestHost.StartAsync` acepta un `ILoggerProvider` para comprobar que ningún log contiene el token.

#### Implementado en el issue 0026

- **Casos de uso** (`Identity.Application/Invitations/UserManagement.cs`): `ListUsers`, `GetUser`, `UpdateUserProfile` y `ChangeUserRole`. Todos releen al actor en la base de datos y exigen que esté `Active`; la decisión la toma `UserManagementPolicy`. En `UserManagementPolicy` las reglas sobre uno mismo se evalúan **antes** que `last_superadmin` (decisión del usuario, 2026-11-30): un superadmin único que se degrada recibe `cannot_change_own_role`, y si se desactiva, `cannot_deactivate_self`; `last_superadmin` queda como defensa para el resto de caminos.
- **`ChangeUserRole`**: solo superadmin y puede asignar `superadmin`. Orden: actor → rol válido (`invalid_role`) → destino (`user_not_found`) → política (denegación auditada) → sin cambio si el rol es el mismo → `User.ChangeRole` (regenera el `SecurityStamp`) + `UpdateAsync` → `RevokeSessionsAsync` de las Sesiones `Pwa` y `OAuthClient` (Dispositivos y Tokens se conservan; si la revocación falla se audita `session_revocation_failed` y no se aborta) → auditoría `identity.user.role_changed` (`oldRole`, `newRole`) → evento `UserRoleChanged`. Un `SemaphoreSlim` estático serializa los cambios de rol en el proceso (la comprobación de «último superadmin» no es atómica en la base de datos); la concurrencia entre procesos la cubre `xmin`.
- **Códigos nuevos**: `invalid_status` (400) y `concurrent_update` (409). `last_superadmin` y `cannot_change_own_role` pasan a mapearse a 409.
- **Evento** `UserRoleChanged(UserId, OldRole, NewRole, ChangedBy)` en `Identity.Contracts/IdentityEvents.cs`, con `IIdentityEventHandler<T>`. Publicador mínimo en proceso (`InProcessIdentityEventPublisher`, puerto `IIdentityEventPublisher`): publica tras confirmar, sin outbox (Q36); un manejador que falla se registra y no afecta a los demás ni al caso de uso. El issue 0048 lo ampliará.
- **`UserQuery`** gana `Search` (nombre de usuario o nombre visible, sin distinguir mayúsculas; filtrado en memoria tras cargar, tope `MaxListed` = 10 000).
- **REST**: `GET /api/admin/users` (admin o superior; filtros `status`, `role`, `q`; cada `UserSummary` lleva `locked`, issue 0036), `GET /api/admin/users/{id}` (`UserDetail` con `locked`, `lockoutEndsAt`, `activeDevices`, `activeTokens`), `PATCH /api/admin/users/{id}` (cualquier Sesión interactiva; admin solo sobre `user`, cualquiera sobre sí mismo) y `PUT /api/admin/users/{id}/role` (superadmin). Ninguna respuesta incluye credenciales.
- **Tests**: unitarios (`UserManagementTests`, propiedades CsCheck de «siempre queda un superadmin activo», `InProcessIdentityEventPublisherTests`) e integración (`UserManagementFlowTests`, con inicio de sesión real; el helper común está en `tests/Integration/Identity/IdentityHttp.cs`).

#### Implementado en el issue 0027

- **Casos de uso** (`Identity.Application/Passwords/PasswordManagement.cs`): `ChangeOwnPassword`, `IssuePasswordReset` y `UnlockUser`; y la rama `PasswordReset` de `AcceptInvitation` (que gana el puerto `IIdentityProvider` en su constructor).
- **`ChangeOwnPassword`**: verifica la contraseña actual con Argon2id (una verificación contra el hash ficticio si no hay credencial). Fallo → `invalid_current_password`, que cuenta como un inicio de sesión fallido (`User.RegisterFailedLogin`; al quinto se bloquea y se audita `identity.user.locked`). Una cuenta bloqueada, inactiva o desconocida recibe `invalid_current_password` sin contar y aunque la contraseña sea correcta **(decisión local)**. Acierto → se reinician los contadores, se valida la política (`password_policy_violation` con `reasons`; la política se comprueba después de la actual, así que un fallo de política no cuenta), se reemplaza el hash sin tocar el `SecurityStamp`, se audita `identity.password.changed` (`via = own_change`) y se llama a `RevokeSessionsAsync` (`Pwa` y `OAuthClient`, `ExceptSessionId` = `dc_session`). Si falla: `identity.session.revocation_failed` y `500 session_revocation_failed`.
- **`IssuePasswordReset`**: admin o superior; `UserManagementPolicy` (`IssuePasswordReset`: un `admin` solo sobre `user`); destino `Active` (si no, `user_not_active`, 409). Un enlace nuevo invalida el anterior del mismo propósito. Audita `identity.password.reset_issued` (sin el token).
- **`AcceptInvitation` con `PasswordReset`**: tras consumir el enlace, reemplaza el hash, desbloquea con `IUserLockoutStore.UnlockAsync` (una actualización atómica), `User.AcceptPasswordReset` (regenera el `SecurityStamp`), audita `identity.invitation.accepted` (`purpose = password_reset`) e `identity.password.changed` (`via = reset`) y revoca las Sesiones `Pwa` y `OAuthClient` del usuario. Si la revocación falla se audita `identity.session.revocation_failed` y la operación **no** se aborta: el stamp nuevo ya las invalida en su siguiente uso **(decisión local)**.
- **Login concurrente con la aceptación del reset**: un login (fallido o correcto) que escribe la fila del usuario entre el consumo de la Invitación y el guardado provoca `IdentityConcurrencyException`. Como la Invitación ya está consumida, no se devuelve error: se repite **una vez** `UnlockAsync` (que relee el usuario rastreado con sus valores y `RowVersion` nuevos y deshace ese fallo), `AcceptPasswordReset` y el guardado. Un segundo conflicto seguido sí se propaga **(decisión local)**.
- **`UnlockUser`**: admin o superior con la política `Unlock`; `User.Unlock` (contador a 0, sin bloqueo) y `identity.user.unlocked`. Alcance de cuenta; los pares de 0073 no existen todavía.
- **Códigos nuevos** (`IdentityErrorCodes`): `invalid_current_password` (400) y `session_revocation_failed` (500). `user_not_active` pasa a mapearse a 409.
- **REST**: `POST /api/me/password` (Sesión interactiva), `POST /api/admin/users/{id}/password-reset` (`201 {resetUrl, expiresAt}`, con `Cache-Control: no-store`) y `POST /api/admin/users/{id}/unlock` (`204`); los dos últimos con `RequireAdminOrAbove`.
- **Tests**: unitarios (`PasswordManagementTests`) e integración (`PasswordManagementFlowTests`, con inicio de sesión real y un `IIdentityProvider` que falla a demanda mediante el nuevo parámetro `configureServices` de `OidcTestHost.StartAsync`).

#### Implementado en el issue 0034

- **`SessionSubject`** gana el parámetro opcional `Session` (`SessionId?`, último y con `null` por defecto; ver §3.2). `SessionClaims.TryReadSubject` lo rellena con la Sesión del refresh o access token.
- **`ValidateSession`**, rama `Device`: tras comprobar que el Dispositivo no está revocado, exige `subject.Session == Device.CredentialId`; si no hay Sesión o no coincide (familia antigua, Dispositivo en `RelinkRequired`), `Denied(SessionNotCurrent)`. Cubre el grant `refresh_token` y cada access token; los grants de vinculación y revinculación no pasan por aquí (Q64).
- **Serialización por familia** (`RefreshFamily.cs`, mecanismo: decisión del agente): `RefreshFamilyLock` (`ValidateTokenContext`, justo antes de `RestoreTokenEntryProperties`; solo en `/connect/token` con `grant_type=refresh_token`) abre una transacción en `OidcDbContext` y bloquea la fila de la Sesión (`SELECT 1 FROM identity.oidc_authorizations WHERE "Id" = … FOR UPDATE`) antes de que OpenIddict lea el token; `RefreshFamilyCommit` (primer manejador de `ApplyTokenResponseContext`) confirma al escribir la respuesta, sea de éxito o de error (una reutilización revoca la familia y eso debe quedar). Si la petición falla antes, al liberar el contexto se deshace. Las demás familias no esperan.
- **Sucesores** (`RefreshFamilySuccessors`, `ProcessSignInContext`, después de `GenerateRefreshToken`): cada refresco añade el id del refresh nuevo a la propiedad `dc_successors` del token canjeado; si ese token ya estaba canjeado (reintento en gracia), antes marca sus sucesores aún válidos como `redeemed` con `dc_superseded = true` (no revocados).
- **`RefreshTokenReuseDetection`**: un refresh ya canjeado es un reintento legítimo solo si la Sesión es `Device`, el primer canje fue hace menos de `DeviceRefreshReuseLeeway`, el token no está sustituido (`dc_superseded`) y ninguno de sus sucesores se canjeó de verdad; `Pwa` y `OAuthClient` usan `RefreshReuseLeeway` (0 s). Lo demás es reutilización: el adaptador revoca la Sesión, llama una vez a `OnRefreshTokenReuseDetectedAsync` (si la Sesión ya estaba cerrada no repite) y rechaza con `invalid_grant`. El margen de OpenIddict (`RefreshTokenReuseLeeway`) es el mayor de los dos ajustes; el manejador aplica antes el de cada tipo.
- **El adaptador revoca la Sesión por sí mismo** antes de avisar a la aplicación cuando `ValidateSessionAsync` deniega (refresh en `Token()` y access token en `ValidateSessionOnAccessToken`) y en la reutilización: es parte del contrato de `IIdentityProvider`, no de `IIdentityGrantService` (cuya revocación repetida no hace nada).
- **Suite de contrato** (`tests/Contracts/Identity`): `IdentityProviderContractTests` (abstracta) con el arnés `IIdentityProviderTestHarness` (servidor con los ajustes de la suite, `FakeIdentityGrantService`, `ManualClock` y un recurso protegido); `OpenIddictIdentityProviderContractTests` la hereda contra PostgreSQL (Testcontainers). Los casos de clientes OAuth están escritos y omitidos con `Skip` hasta el issue 0032. `NonCompliantIdentityProviderTests` comprueba que un servidor sin rotación (`DisableRollingRefreshTokens`) falla el caso de rotación con un mensaje que lo identifica.

#### Implementado en el issue 0040

- **`AccountUnlock`** (`Identity.Application/Passwords/AccountUnlock.cs`): la única operación de desbloqueo (`User.Unlock` y guardar; propaga `IdentityConcurrencyException`). La usan `UnlockUser` (su constructor pasa a ser `(IUserRepository, AccountUnlock, IAuditLog, TimeProvider)`) y `RecoverAccess`; 0073 la ampliará para borrar los pares. La autorización y la auditoría siguen en cada llamador.
- **`RecoverAccess`** (`Identity.Application/Recovery/RecoverAccess.cs`): `ExecuteAsync(userName, publicUrl?)` devuelve `RecoverAccessResult(InvitationLink?, ErrorCode?)`. Orden: `publicUrl` (si viene, debe coincidir con una entrada de `PublicUrls` sin distinguir mayúsculas ni la `/` final, y el enlace usa la entrada configurada; si no, `public_url_not_configured`) → usuario por nombre normalizado (`user_not_found`, también con un nombre inválido) → rol (`user_not_superadmin`) → estado `Active` (`user_not_active`) → `AccountUnlock` → `InvitationIssuer.IssueAsync(..., PasswordReset, ...)` (invalida los enlaces anteriores) → audita `identity.recovery.used` (principal `system`, `TargetId` = el superadmin, `Details` `userName` y `expiresAt`). Un rechazo no cambia nada y **no se audita** **(decisión local)**. Aceptar el enlace es la rama `PasswordReset` de `AcceptInvitation` de 0027 (crea la credencial si no existe, regenera el stamp y revoca `Pwa` y `OAuthClient`).
- **`Invitation.CreatedByUserId`** admite nulo (migración `InvitationCreatorOptional`): la recuperación no tiene quien emite y deja el creador vacío, como `IssuedByUserId` nulo en E5/E9. Los demás caminos (alta y reemisión de 0025, restablecimiento de 0027) siguen guardando al actor.
- **`InvitationIssuer`** gana la sobrecarga `IssueAsync(target, purpose, createdBy, publicUrl, ct)`; la de siempre usa la URL canónica.
- **Códigos nuevos** (`IdentityErrorCodes`): `user_not_superadmin` y `public_url_not_configured`. No tienen correspondencia HTTP: ningún endpoint ejecuta `RecoverAccess` (test de arquitectura `RecoveryRulesTests`).
- **Modo de línea de órdenes del Host** (`DeviceCloud.Host/CommandLine`): si el primer argumento es una palabra (no empieza por `-` ni contiene `=`), `Program` llama a `HostCommandLine.RunAsync` y no arranca el servidor. Cada orden implementa `IHostCommand` (`Group`, `Name`, `Usage`, `Description`, `Options`, `Configure(IHostApplicationBuilder, ...)` y `RunAsync(IServiceProvider, ...)`) y se añade a `HostCommandLine.Commands`. Se construye un *host* genérico que nunca se arranca (sin servicios alojados, sin migraciones, sin HTTP), con el entorno de `ASPNETCORE_ENVIRONMENT`, `appsettings.json` junto a la dll y los logs en JSON redactado por la salida de error; la salida estándar solo lleva el resultado (`IHostCommandOutput`/`ConsoleHostCommandOutput`). Códigos de salida: 0, 1 (rechazo, configuración o base de datos) y 2 (orden u opciones incorrectas). `help` lista las órdenes.
- **`identity recover --user <nombre> [--public-url <url>]`** (`IdentityRecoverCommand`): registra Identity y Audit sin migraciones, sin OpenIddict y sin el certificado de instalación; escribe el enlace en la salida estándar y por `ILogger` solo que hubo una recuperación. Uso en `deploy/README.md`.
- **Tests**: unitarios (`RecoverAccessTests`, `HostCommandLineTests`), integración (`RecoveryCommandTests`, con la orden en proceso contra PostgreSQL, el enlace aceptado por HTTP y un inicio de sesión real, y el proceso real `DeviceCloud.Host.dll`; `RecoveryCommandStandardOutputTests` con la consola real en la colección `ObservabilityEnvironment`) y arquitectura (`RecoveryRulesTests`).

#### Implementado en el issue 0151

- **Aviso** (`PasswordResetNotice.For`, tabla `identity.password_reset_notices`, migración `PasswordResetNotices`): lo inserta `IInvitationRepository.TryConsumeAsync` en la **misma transacción** que consume el enlace; si el aviso no se puede guardar, la Invitación sigue sin consumir. Los pasos posteriores del restablecimiento van fuera de esa transacción, así que un fallo en ellos deja el aviso creado **(decisión local)**.
- **`UserCredential.ChangedAt`** (columna nueva) es el origen de `passwordChangedAt`: lo fijan el cambio propio y el restablecimiento, no el rehash; es nulo tras la activación y para lo anterior a la migración **(decisión local)**.
- **Casos de uso** (`Identity.Application/SecurityNotices`): `ListSecurityNotices`, `AcknowledgeSecurityNotice` y `GetSecurityActivity` (ventana por `AcceptedAt`). El acuse solo audita si es el que marca el aviso (repetido o concurrente: una vez), con principal `User`, `TargetId` = el usuario y `Details.noticeId`.
- **REST** (`SecurityNoticeEndpoints`, rutas de 12.1): las denegaciones del filtro de Sesión interactiva se auditan como `identity.access.denied`. `notice_not_found` (404) es el código nuevo de `IdentityErrorCodes`.

## 5. Casos de uso

Permisos según ADR-0007: en E1 solo intervienen el **rol global** y el **tipo de principal**. "Sesión interactiva" significa principal `User` autenticado por la PWA (no Dispositivo ni Token). Todos los casos de uso registran en auditoría lo indicado en §7.

| Caso de uso | Entrada | Salida | Errores | Permiso requerido |
|---|---|---|---|---|
| `GetSetupStatus` | - | `setupRequired` | - | Anónimo |
| `CompleteSetup` | `installationCode`, `userName`, `displayName`, `password` | `UserId` del superadmin | `setup_already_completed`, `installation_code_invalid` (403), `invalid_username`, `password_policy_violation` | Anónimo con el código de instalación ([Q23](../research/05-preguntas-resueltas.md#q23), resuelta), solo si no existe `Installation` |
| `AuthenticatePassword` | `userName`, `password`, dirección de origen | `SessionSubject` | `invalid_credentials` (también si bloqueado, pendiente o desactivado) | Anónimo |
| `CreateUser` | `userName`, `displayName`, `role` | usuario + enlace de Invitación (`Activation`) | `username_taken`, `invalid_username`, `invalid_display_name`, `invalid_role`, `role_not_assignable`, `insufficient_role` (403: un `user` o un actor inactivo) | `superadmin` (cualquier rol); `admin` (solo `user`) |
| `ReissueActivationInvitation` | `userId` | nuevo enlace; invalida el anterior | `user_not_found`, `user_not_pending`, `user_not_manageable` | Igual que `CreateUser` sobre ese usuario |
| `InspectInvitation` | token | `userName`, `displayName`, `purpose`, `expiresAt` | `invitation_invalid` | Anónimo |
| `AcceptInvitation` | token, `password` | - (usuario `Active`; en `PasswordReset`, desbloquea, regenera `SecurityStamp` y revoca sus Sesiones `Pwa` y `OAuthClient`) | `invitation_invalid`, `password_policy_violation` | Anónimo con token |
| `ChangeOwnPassword` | `currentPassword`, `newPassword` | - (revoca sus otras Sesiones `Pwa` y `OAuthClient` con `RevokeSessionsAsync` excluyendo la actual; la actual sigue válida sin reemisión; no toca Dispositivos ni Tokens) | `invalid_current_password` (cuenta para el bloqueo), `password_policy_violation`, `session_revocation_failed` (500: contraseña ya cambiada, revocación pendiente) | Sesión interactiva |
| `IssuePasswordReset` | `userId` | enlace de Invitación (`PasswordReset`) | `user_not_found`, `user_not_active`, `user_not_manageable` | `superadmin`; `admin` sobre usuarios `user` |
| `UnlockUser` | `userId` | - | `user_not_found`, `user_not_manageable` | `superadmin`; `admin` sobre usuarios `user` |
| `ListUsers` / `GetUser` | filtros | resumen de usuarios | `user_not_found` | `superadmin`, `admin` |
| `UpdateUserProfile` | `userId`, `displayName` | - | `user_not_found`, `user_not_manageable` | `superadmin`; `admin` sobre `user`; el propio usuario sobre sí mismo |
| `ChangeUserRole` | `userId`, `role` | - (regenera `SecurityStamp`, revoca Sesiones `Pwa` y `OAuthClient` del usuario) | `user_not_found`, `last_superadmin`, `cannot_change_own_role` | `superadmin` |
| `DeactivateUser` | `userId` | - (revoca Sesiones, Dispositivos y Tokens) | `user_not_found`, `last_superadmin`, `cannot_deactivate_self`, `user_not_manageable` | `superadmin`; `admin` sobre `user` |
| `ReactivateUser` | `userId` | - (vuelve a `Active` si tenía contraseña, si no a `PendingActivation`; no restaura credenciales revocadas) | `user_not_found`, `user_not_deactivated`, `user_not_manageable` | `superadmin`; `admin` sobre `user` |
| `ListOwnSessions` / `RevokeOwnSession` | `sessionId` | lista / - | `session_not_found` | Sesión interactiva |
| `IssueDeviceLinkCode` | `deviceId?` (revinculación, [Q34](../research/05-preguntas-resueltas.md#q34)) | `code`, `expiresAt`, `deviceId?` | `device_not_found` (no existe o no es suyo), `device_not_relink_required` (activo o revocado) | Sesión interactiva de usuario `Active`; con `deviceId`, solo el **propietario** del Dispositivo (ni `admin` ni `superadmin`) |
| `RedeemDeviceLinkCode` | `code`, `deviceName`, `platform` | `SessionSubject` del nuevo Dispositivo o, con un código de revinculación, del mismo `Device` | `invalid_grant` (código desconocido, caducado o usado; en la revinculación, además, Dispositivo que ya no está en `RelinkRequired`, de otro usuario o de otra plataforma), `invalid_device_name` | Anónimo con código (cliente `devicecloud-agent`) |
| `ListDevices` | `userId?` | Dispositivos | - | Propios: sesión interactiva. De otro usuario: `superadmin`; `admin` sobre `user` |
| `RenameDevice` | `deviceId`, `name` | - | `device_not_found`, `invalid_device_name`, `concurrent_update` | Propietario (sesión interactiva) |
| `RevokeDevice` | `deviceId` | - (revoca su Sesión) | `device_not_found`, `device_already_revoked` | Propietario; `superadmin`; `admin` sobre `user` |
| `ForceDeviceRelink` ([Q69](../research/05-preguntas-resueltas.md#q69), issue 0135) | `deviceId` | - (`CredentialId` a null, revoca su Sesión; queda en `RelinkRequired`) | `device_not_found` (no existe o no es suyo, también para `admin` y `superadmin`), `device_not_active` (ya en `RelinkRequired` o revocado) | Solo el **propietario**, con sesión interactiva |
| `IssueToken` | `name`, `kind`, `scopeNodeIds[]`, `scopeActions[]`, `expiresAt` | Token + **secreto (una sola vez)** | `forbidden_scope_action`, `invalid_scope`, `node_action_denied`, `invalid_token_kind`, `invalid_token_name`, `expiration_required`, `expiration_too_long` | Sesión interactiva (el propietario es siempre el usuario de la sesión). E3 añade `token.issue` por Nodo ([Q24](../research/05-preguntas-resueltas.md#q24)) |
| `ValidateToken` | secreto | `CurrentPrincipal` de tipo `Token` | `invalid_token` (desconocido, caducado, revocado o propietario no `Active`) | - |
| `ListTokens` | `ownerId?` | Tokens sin secreto | - | Propios: sesión interactiva. De otro: `superadmin`; `admin` sobre `user` |
| `RevokeToken` | `tokenId` | - | `token_not_found`, `token_already_revoked` | Propietario; `superadmin`; `admin` sobre `user` |
| `RegisterOAuthClient` | `displayName`, `redirectUris[]`, `allowedScopes[]` | `clientId` | `invalid_redirect_uri`, `invalid_scope` | Solo `superadmin`, nunca un `admin`; sin DCR ([Q16](../research/05-preguntas-resueltas.md#q16), resuelta) |
| `UpdateOAuthClient` / `DisableOAuthClient` / `ListOAuthClients` | `clientId`, cambios | - / lista | `client_not_found`, `client_is_first_party` | `superadmin` |
| `GrantConsent` | solicitud de autorización, aprobar/denegar | redirección con código o `access_denied` | `consent_request_invalid` | Sesión interactiva del usuario que autoriza |
| `RecoverAccess` ([Q32](../research/05-preguntas-resueltas.md#q32), issue 0040) | `userName`, `publicUrl?` | enlace de Invitación (`PasswordReset`) en la salida estándar; desbloquea la cuenta (también sus pares de 0073) | `user_not_found`, `user_not_superadmin`, `user_not_active`, `public_url_not_configured` | Operador del host (modo de línea de órdenes del Host, sin endpoint HTTP) |

Reglas transversales:
- Un **Token** (o una Sesión `OAuthClient`) que llama a cualquier caso de uso de gestión (usuarios, Dispositivos, Tokens, clientes, Códigos de vinculación) recibe `403 interactive_session_required`; un **Dispositivo**, `403 session_kind_not_allowed` (regla D2 de la auditoría de coherencia del 2026-11-24, [authorization.md §15.1](authorization.md#151-error-por-tipo-de-sesión-d2)). Se audita como `Denied`.
- Un `admin` sobre un usuario `admin` o `superadmin` recibe `403 user_not_manageable`.
- **Acciones sensibles** (decisión del usuario en [Q26](../research/05-preguntas-resueltas.md#q26)): `share`, `admin` y `token.issue` (y por tanto las tools MCP `manage_user`, `set_acl`, `issue_token` y `configure_replication`) **no** las ejerce nunca un Token ni un cliente OAuth (Sesión `OAuthClient`). Las ejerce una sesión interactiva de la PWA. Tampoco las ejerce una Sesión `Device`, ni siquiera en su `DeviceRoot` (decisión del usuario en [Q49](../research/05-preguntas-resueltas.md#q49), resuelta). En E1 eso ya se cumple: los casos de uso de gestión exigen `InteractiveSession` y un Token no puede llevar esas acciones. Sobre Nodos lo aplica `IAuthorizationService` (E2, issue 0049; E3) con `CurrentPrincipal.SessionKind`.
- Los casos de uso comprueban los permisos aunque el endpoint ya tenga política (defensa en profundidad).
- **E3** ([authorization.md §12.1](authorization.md#121-identity-issues-0080-y-0088)): un `admin` solo gestiona los usuarios que tiene asignados (`IAdministrationScope`, issue 0080, cierra [Q19](../research/05-preguntas-resueltas.md#q19)) e `IssueToken` valida `token.issue` sobre cada `scopeNodeId` (issue 0088, cierra [Q24](../research/05-preguntas-resueltas.md#q24)). Los contratos REST no cambian.
- **Implementado en el issue 0080**: los casos de uso de gestión de usuarios, Dispositivos y Tokens reciben `IAdministrationScope` (`Authorization.Contracts`, única referencia de Identity al módulo, comprobada por `IdentityAuthorizationRulesTests`). `UserManagementPolicy.Evaluate(..., targetAssigned)` y la operación `View` (el propio usuario puede verse; `GetUser` ahora evalúa la política y audita el rechazo). Un `admin` sobre un usuario no asignado recibe `403 user_not_manageable` + `identity.access.denied`; `ListUsers` solo devuelve a sus asignados.
- Políticas de la API: `InteractiveSession` (`dc_kind = pwa`; si no, `403 session_kind_not_allowed` a una Sesión `Device` y `403 interactive_session_required` a un Token o a una Sesión `OAuthClient`, regla D2) nace en el issue 0023; `AdminOrAbove` y `Superadmin` nacen en 0025. Todas auditan `identity.access.denied` al denegar.

## 6. Flujos

### 6.1 Esquemas de autenticación en la API

| Credencial | Cómo llega | Esquema | Principal |
|---|---|---|---|
| Access token de OpenIddict (PWA, Dispositivo, cliente OAuth) | `Authorization: Bearer <jwt>` | Validación de OpenIddict, **registrada por el adaptador** `DeviceCloud.Adapters.Identity.OpenIddict`, con comprobación de la autorización en BD (revocación inmediata) + `ValidateSessionAsync` | `User` o `Device` |
| Token opaco | `Authorization: Bearer dc_ak_…` / `dc_ai_…` | Manejador propio en `DeviceCloud.Api` que llama a `ValidateToken` | `Token` |
| Cookie de autorización | Cookie `__Host-dc.auth` | Cookie de ASP.NET Core, solo la acepta `/connect/authorize` y `/api/auth/consent` | `User` (solo para emitir el código) |

Un *policy scheme* elige el esquema por el prefijo del bearer **(decisión local)**. Lo compone el **Host** (raíz de composición): el adaptador OpenIddict expone `AddOpenIddictIdentity()` (servidor + validación) y `DeviceCloud.Api` no referencia OpenIddict; solo contiene el manejador de Tokens opacos (que llama al caso de uso `ValidateToken`), las políticas y `ICurrentPrincipalAccessor`, que trabajan con claims. Claims de los access tokens: `sub` (UserId), `dc_role` (informativo: el rol efectivo es el que devuelve `ValidateSessionAsync` en cada petición), `dc_kind` (`pwa`, `device`, `oauth_client`), `dc_device` (si aplica), `dc_session`, `dc_stamp`, `scope`.

### 6.2 Primer arranque
0. **Código de instalación** (decisión del usuario en [Q23](../research/05-preguntas-resueltas.md#q23), resuelta): al arrancar, si el primer arranque no está completado, el Host genera un código de un solo uso y lo escribe en la salida estándar del contenedor (`docker compose logs devicecloud-server`). Así, quien alcance el servidor por la red antes que el usuario no puede crear el superadmin. Detalles **(decisión local)**: 12 símbolos Crockford base32 (unos 60 bits) mostrados como `XXXX-XXXX-XXXX`; solo en memoria (`IInstallationCodeStore`), de modo que cada reinicio con el primer arranque pendiente genera uno nuevo y anula el anterior; se escribe directamente en la salida estándar y no por `ILogger`, para que no llegue a los logs exportados (0011); deja de valer en cuanto se completa el primer arranque.
1. La PWA llama a `GET /api/setup/status`. Si `setupRequired = true`, muestra el asistente en lugar del login. La respuesta no revela el código.
2. El usuario envía `POST /api/setup` con el código de instalación, nombre de usuario, nombre visible y contraseña.
3. `CompleteSetup` responde `409 setup_already_completed` si la instalación ya existe; si no, comprueba el código (`403 installation_code_invalid` si no coincide, auditado como `identity.access.denied`; el código no se consume), después valida la política, hashea con Argon2id y llama a `IInstallationRepository.TryCompleteAsync`, que inserta la fila `Installation` y el usuario `superadmin` `Active` en una transacción. Si otra petición ya completó la instalación, responde `409 setup_already_completed`. Al completar, invalida el código.
4. Se audita `identity.setup.completed` y `identity.user.created`. La PWA redirige al login.
5. Desde ese momento, `POST /api/setup` responde siempre `409`. No hay credenciales por defecto ni contraseñas en variables de entorno. El límite de peticiones por dirección del endpoint acota los intentos de adivinar el código.

### 6.3 Invitación (alta de usuario)
1. Un `superadmin` (o un `admin`, para rol `user`) llama a `POST /api/admin/users`.
2. Se crea el `User` en `PendingActivation` y una `Invitation(Activation)` con un token de 256 bits; se guarda solo su hash. Caduca en `InvitationLifetime` (72 h por defecto).
3. La respuesta incluye una sola vez el enlace `{PublicUrl}/invitation#<token>`, donde `{PublicUrl}` es la **primera** entrada de `PublicUrls` (la canónica, §8; igual en el restablecimiento y en la recuperación de 0040). El token va en el **fragmento** para que no llegue a logs ni a `Referer` **(decisión local)**. El admin lo entrega por el canal que quiera (no hay correo).
4. El invitado abre el enlace; la PWA lee el fragmento y llama a `POST /api/invitations/inspect` y después a `POST /api/invitations/accept` con la contraseña.
5. `AcceptInvitation` consume la Invitación de forma atómica, crea la credencial y pasa el usuario a `Active`. Se audita `identity.invitation.accepted`.
6. Regenerar el enlace invalida el anterior. Un enlace caducado, consumido o desconocido devuelve siempre `404 invitation_invalid` (sin distinguir el motivo).

El restablecimiento por un admin (`IssuePasswordReset`) usa el mismo mecanismo con `Purpose = PasswordReset`; al aceptarlo se regenera el `SecurityStamp` y, con él (§5 y §6.5), quedan invalidadas todas las Sesiones `Pwa` y `OAuthClient` del usuario (se revocan explícitamente con `RevokeSessionsAsync`, como en `AcceptInvitation`). Los Dispositivos y los Tokens no se ven afectados.

**Riesgo aceptado** (decisión del usuario en [Q62](../research/05-preguntas-resueltas.md#q62), resuelta): un `admin` puede restablecer la contraseña de un usuario que tiene asignado (o fijar la de un usuario que él mismo crea con la Invitación) y actuar como él. No se impide; queda auditado (`identity.password.reset_issued`, `identity.invitation.issued` y el login posterior). Mitigaciones: la PWA (E5) avisará al usuario de que su contraseña la restableció un admin, y la consulta de auditoría de E3 (issue 0090) permite filtrar las acciones de un admin sobre los usuarios que él creó. **Especificado en E5**: §12.1.

### 6.4 Login de la PWA (Authorization Code + PKCE)
La PWA se sirve desde el mismo origen que la API: desde E1 el Host sirve la salida de `ng build` (decisión del usuario en [Q30](../research/05-preguntas-resueltas.md#q30), resuelta; issue 0035); el contenedor nginx del issue 0014 queda solo como alternativa de pruebas. Cliente público `devicecloud-pwa`, sin secreto, PKCE `S256` obligatorio, `redirect_uri` exacta `{PublicUrl}/auth/callback` para cada URL pública configurada (ADR-0018 admite URL LAN y remota).
1. La PWA genera `code_verifier`, `state` y `nonce` y navega a `GET /connect/authorize?response_type=code&client_id=devicecloud-pwa&code_challenge=…&code_challenge_method=S256&scope=openid profile offline_access dc.api&…`.
2. Sin cookie `__Host-dc.auth`, el servidor redirige a la ruta `/login` de la PWA con el identificador de la solicitud.
3. La PWA envía `POST /api/auth/login {userName, password}`. `AuthenticatePassword` aplica bloqueo y estado; si es correcto emite la cookie (HttpOnly, Secure, SameSite=Strict, 10 minutos, `Path=/`) **(decisión local)**. Si no, `401 invalid_credentials` genérico. El acierto solo se registra si el hash almacenado sigue siendo el verificado (o el que otro inicio de sesión reescribió con la misma contraseña): un cambio o restablecimiento confirmado entre la verificación y el registro hace que responda como contraseña errónea (`login.failed` con `bad_password`), sin contar un fallo. La cookie lleva el `SecurityStamp` leído antes de verificar, así que un restablecimiento posterior la deja sin valor. Un cambio propio no regenera el `SecurityStamp`, así que la cookie lleva además la versión de la contraseña verificada (el instante de su último cambio; un rehash de la misma contraseña no la altera): `/connect/authorize` y el consentimiento rechazan una cookie cuya versión ya no es la vigente **(decisión local)**.
4. La PWA vuelve a `/connect/authorize`; el adaptador comprueba la cookie, construye el `SessionSubject` (Sesión `Pwa`) y redirige a `/auth/callback?code=…&state=…`.
5. La PWA canjea el código en `POST /connect/token` (`grant_type=authorization_code` + `code_verifier`) y recibe access token (15 min) y refresh token (deslizante de 30 días). El access token vive en memoria; el refresh token lo guarda la biblioteca OIDC de la PWA en el almacenamiento del navegador (ver §9).
6. Se audita `identity.login.succeeded` o `identity.login.failed` (y `identity.user.locked` al quinto fallo).

Para clientes OAuth de terceros (MCP) el flujo es el mismo, con un paso de **consentimiento**: si el cliente tiene `RequireConsent` y el usuario no lo ha concedido, el servidor redirige a `/consent` en la PWA, que llama a `POST /api/auth/consent`.

**Consentimiento (implementado en 0032; las pantallas son 0038)**:
1. `/connect/authorize` de un cliente de terceros (solo `GET`, con `redirect_uri` obligatorio) usa la cookie de login y, sin consentimiento, redirige a `/consent?requestId=<id>`. El `requestId` es un tique cifrado con Data Protection (10 minutos, no se guarda nada) ligado al usuario, su `SecurityStamp`, el cliente, el `redirect_uri`, los scopes y la consulta completa (PKCE y `state` incluidos).
2. La pantalla llama a `GET /api/auth/consent/{requestId}` (§10.1) para mostrar la petición y a `POST /api/auth/consent` para responder. La respuesta `redirectUri` es `/connect/authorize?<consulta original>&dc_consent=<respuesta>` (con el `PathBase`); la PWA navega a ella.
3. La respuesta (`dc_consent`, 2 minutos) solo vale para ese usuario y para exactamente esa consulta: si cambia cualquier parámetro, se vuelve a pedir consentimiento. Aprobada, emite el código; denegada, redirige al cliente con `error=access_denied`.
4. **Recordado** (decisión local): solo con `redirect_uri` `https`, y solo si el usuario tiene una concesión vigente con ese cliente cuyos scopes cubren los pedidos (§15.2.4). No se exige una Sesión con token vigente: la concesión recordada dura hasta que se revoca. Con `redirect_uri` `http` de *loopback* se pregunta siempre (RFC 8252 §8.6). Con `prompt=consent` se pregunta siempre; con `prompt=none` y sin consentimiento recordado, `error=consent_required`.

### 6.5 Sesiones y refresh rotatorio con detección de reutilización
- Cada `POST /connect/token` con `grant_type=refresh_token` canjea el refresh token y emite uno nuevo (rotación). La caducidad se renueva en cada uso: `PwaRefreshLifetime` (30 días) para `Pwa` y `OAuthClient`; `DeviceRefreshLifetime` (180 días) para `Device` **(valor por defecto: decisión local)**.
- **Estado tras el issue 0028**: `ValidateSession` ya cubre la rama `Device` con usuario `Active`, `SecurityStamp` igual, `Device` existente, del usuario y no revocado (`DeviceNotActive`); la comprobación `SessionId == Device.CredentialId` se añadió en el issue 0034.
- **Estado tras el issue 0029**: `ValidateSession` **no** comprueba el `SecurityStamp` en las Sesiones `Device` (su credencial no depende de la contraseña del usuario); sí exige usuario `Active`, `Device` existente, del usuario y no revocado.
- Antes de emitir un refresh y al validar cada access token, el adaptador llama a `ValidateSessionAsync`. Lo que se comprueba depende del tipo de Sesión. La condición «la Sesión es la vigente» (`SessionId == Device.CredentialId`) de las Sesiones `Device` se comprueba en el grant `refresh_token` y en la API, **no** en los grants de vinculación ni de revinculación, donde la Sesión se acaba de crear y `CredentialId` se fija después con la actualización condicional de Q64:

  | Tipo de Sesión | Usuario `Active` | `SecurityStamp` igual | Dispositivo no revocado | Sesión no revocada |
  |---|---|---|---|---|
  | `Pwa` | Sí | Sí | - | Sí |
  | `OAuthClient` | Sí | Sí | - | Sí |
  | `Device` | Sí | **No** | Sí, y la Sesión es la vigente (`SessionId == Device.CredentialId`) | Sí |
  | Token opaco (no es Sesión; `ValidateToken`) | Sí (propietario) | **No** | - | No revocado ni caducado |

  Si falla, `400 invalid_grant` al refrescar o `401` en la API, y la Sesión se revoca. Así, cambiar el rol o aceptar un restablecimiento (que regeneran el stamp) invalida las Sesiones `Pwa` y `OAuthClient` pero no los Dispositivos ni los Tokens, cuyo rol efectivo se lee del usuario en cada petición; desactivar invalida todo por el estado del usuario. Para una Sesión `Device`, una Sesión que no es la vigente del Dispositivo (`SessionId ≠ Device.CredentialId`) se rechaza igual, aunque no esté revocada (revisión del PR #8): así nunca hay dos Sesiones útiles por Dispositivo. Si un agente pierde la respuesta del canje de vinculación o de revinculación, el Dispositivo queda `Active` con una credencial que nadie tiene: su propietario puede **forzar `RelinkRequired`** desde la PWA y revincularlo después sobre el mismo `Device` (decisión del usuario en [Q69](../research/05-preguntas-resueltas.md#q69), resuelta; §6.6, issue 0135).
- **Cambio de la propia contraseña** (mecanismo, decisión local): no se regenera el stamp. Tras confirmar la nueva credencial, `ChangeOwnPassword` llama a `IIdentityProvider.RevokeSessionsAsync` con filtro "usuario, tipos `Pwa` y `OAuthClient`, excepto la Sesión actual" (`dc_session` del principal). La Sesión actual sigue siendo válida tal cual, sin reemitir tokens. Si la revocación falla, la respuesta es `500 session_revocation_failed` (la contraseña ya está cambiada) y la PWA ofrece cerrar las demás Sesiones desde la cuenta.
- **Ventana de gracia** (decisión del usuario en [Q33](../research/05-preguntas-resueltas.md#q33), resuelta): `RefreshReuseLeeway` = **0 s** por defecto para las Sesiones `Pwa` y `OAuthClient`; la PWA evita los falsos positivos de varias pestañas **coordinando el refresco entre pestañas con Web Locks** (un solo refresco a la vez, issue 0035). Las Sesiones `Device` tienen una gracia propia, `DeviceRefreshReuseLeeway` = **10 s** (cifra: propuesta local, a revisar con el spike S3), para que un agente que pierde la respuesta del refresco por un corte de red pueda reintentar con el token anterior: dentro de la gracia, el canje repetido se trata como un reintento y no como reutilización.
  - **Una sola cadena sobrevive** (revisión del PR #8; mecanismo: decisión del agente). Cuando R1 ya se canjeó y se vuelve a presentar dentro de la gracia:
    - El canje se **serializa por familia**: bloqueo de la fila de R1 (`FOR UPDATE`) o compare-and-swap sobre un campo «sucesor vigente» de R1. Dos canjes concurrentes de R1 nunca emiten a la vez.
    - Si **algún** refresh emitido antes desde R1 (R2, R2'…) ya se ha canjeado de verdad (p. ej. R2 → R3), el canje es reutilización: se revoca la familia, `reuse_detected` y el Dispositivo pasa a `RelinkRequired`.
    - Si no, se emite un sucesor nuevo y se marcan como **canjeados** (estado de sustitución, no revocados) **todos** los refresh emitidos antes desde R1. Solo vale el sucesor más reciente.
    - Presentar después cualquiera de esos hermanos marcados es reutilización (se revoca la familia).
    - Ejemplo: el agente canjea R1 → R2 y pierde la respuesta; reintenta a los 3 s → R2' (R2 marcado); un atacante presenta R1 a los 5 s → R2'' (R2 y R2' marcados). Si el agente usa R2', se detecta la reutilización y se revoca la familia: nunca quedan dos cadenas vivas.
  - Los agentes (E6, E7) deben **descartar la respuesta de un refresh cancelado por timeout** y reintentar con el mismo R1 dentro de la gracia, no con un refresh de una respuesta tardía (revisión del PR #8).
- **Reutilización**: si llega un refresh token ya canjeado (fuera de la ventana de gracia de su tipo de Sesión), se revoca la **familia** completa (la Sesión y todos sus tokens, incluidos los access tokens vigentes) y se llama a `OnRefreshTokenReuseDetectedAsync`, que audita `identity.session.reuse_detected`. Si la Sesión es de un Dispositivo, el Dispositivo **no** se revoca: `CredentialId` pasa a null y su estado a `RelinkRequired` hasta que su propietario lo **revincule sobre el mismo `Device`** (§6.6, decisión del usuario en [Q34](../research/05-preguntas-resueltas.md#q34)) o lo revoque **(pasar a `RelinkRequired` en lugar de revocar: decisión local)**.
- **Invariante «la Sesión vigente es `Device.CredentialId`»** (decisión del usuario en [Q64](../research/05-preguntas-resueltas.md#q64), resuelta): tras una revinculación, un `Device` puede haber tenido varias Sesiones (la antigua revocada y la vigente). Para que un refresh token robado de una familia antigua no devuelva una y otra vez a `RelinkRequired` un Dispositivo ya revinculado, y para que una carrera no deje dos Sesiones vivas:
  - `OnRefreshTokenReuseDetectedAsync` anula `CredentialId` **solo si coincide** con la Sesión implicada en la reutilización (`UPDATE … SET CredentialId = NULL WHERE Id = @device AND CredentialId = @session`). Si no coincide, solo revoca esa familia y audita `identity.session.reuse_detected`; el Dispositivo sigue como estaba.
  - Al vincular o revincular, `CredentialId` se fija de forma **condicional** (`WHERE CredentialId IS NULL AND RevokedAt IS NULL`). Si la actualización no afecta a ninguna fila (otro canje ganó la carrera o el Dispositivo se revocó entre medias), se revoca la Sesión recién emitida y el canje responde `400 invalid_grant`.
- `POST /connect/revoke` y `DELETE /api/me/sessions/{id}` revocan una Sesión. El cierre de sesión de la PWA (`POST /api/auth/logout`) revoca la Sesión actual y borra la cookie.
- Los access tokens se validan contra la autorización en BD en cada petición, de modo que una revocación tiene efecto inmediato **(decisión local; coste: una consulta por petición, cacheable por petición)**.

### 6.6 Vinculación de Dispositivos
1. En la PWA, un usuario con sesión interactiva pulsa "Vincular dispositivo": `POST /api/devices/link-codes`. Se genera un código de 8 símbolos (Crockford base32, unos 40 bits), mostrado como `XXXX-XXXX`, válido `DeviceLinkCodeLifetime` (10 min por defecto). Se guarda solo su hash. Generar uno nuevo invalida el anterior.
2. El usuario introduce el código y la URL del servidor en el agente PC o en la app Android.
3. El Dispositivo llama a `POST /connect/token` con `grant_type=urn:devicecloud:params:oauth:grant-type:device_link_code`, `client_id=devicecloud-agent`, `link_code` (el código, con o sin guion; se normaliza a mayúsculas, `O`→`0`, `I`/`L`→`1`), `device_name` (1–64 caracteres) y `platform` (`android`, `windows` o `linux`) **(nombre del grant: decisión local)**. Nombre o plataforma inválidos: `400 invalid_request` y el código no se consume. OpenIddict registra la petición de token con sus parámetros y no conoce `link_code`, así que `Redactor` (Host, 0011) lo redacta por nombre.
4. `RedeemDeviceLinkCode` canjea el código de forma atómica, crea el `Device` del **usuario que generó el código** y devuelve el `SessionSubject` (Sesión `Device`). El adaptador emite access token y refresh token rotatorio y guarda el id de la Sesión en `Device.CredentialId`.
   - **Implementado (issue 0028)**: la creación es en dos fases. `RedeemDeviceLinkCode` consume el código (`ExecuteUpdate` atómico; solo el ganador de una carrera crea algo) y crea el `Device` sin credencial (`Device.Register`); el adaptador crea la Sesión (autorización de OpenIddict con `dc_kind`/`dc_device`) y `CompleteDeviceLink` fija `CredentialId` con `UPDATE ... WHERE CredentialId IS NULL AND RevokedAt IS NULL` (Q64); si devuelve falso, el adaptador revoca la Sesión y responde `invalid_grant`. Los ámbitos son los pedidos más `offline_access` y `dc.api`; el refresh token dura `DeviceRefreshLifetime` (también en cada rotación). `device_id` lo añade el manejador `AttachDeviceIdToTokenResponse`. `CompleteDeviceLink` publica `DeviceLinked` y audita `identity.device.linked`; `IssueDeviceLinkCode` audita `identity.device.link_code_issued` (solo `expiresAt`, nunca el código). `POST /api/devices/link-codes` responde `201 {code, expiresAt, deviceId?}` con `Cache-Control: no-store`.
   - **Implementado (issue 0029)**: `IssueDeviceLinkCode` acepta `deviceId` (solo el propietario y solo en `RelinkRequired`; un ajeno, `admin` y `superadmin` incluidos, recibe `404 device_not_found` y se audita `identity.access.denied`). `RedeemDeviceLinkCode` con `TargetDeviceId` comprueba estado, usuario y plataforma (`Device.EnsureRelinkableBy`) antes de consumir el código y devuelve `GrantDecision.Granted(..., Relinked: true)` con el mismo `DeviceId`; `CompleteDeviceLink.RelinkAsync` fija `CredentialId` y `RelinkedAt` con `TryRelinkAsync` (`WHERE CredentialId IS NULL AND RevokedAt IS NULL`), audita `identity.device.relinked` y no publica `DeviceLinked`. `RevokeDevice` revoca las Sesiones del Dispositivo (`SessionQuery.DeviceId`), invalida el código de revinculación vigente, publica `DeviceRevoked` y audita `identity.device.revoked`. Permisos de `ListDevices`, `RenameDevice` y `RevokeDevice` por `UserManagementPolicy` (`UserOperation.ManageDevices`, regla provisional Q19); un `user` sobre un Dispositivo ajeno recibe `404 device_not_found` y se audita.
5. Respuesta: tokens OAuth estándar más `device_id`. Se audita `identity.device.linked`.
6. Código desconocido, caducado o ya usado: `400 invalid_grant` sin distinguir el motivo. El endpoint tiene límite de peticiones por dirección de origen: la política `token` (§8) se aplica a **todas** las peticiones a `/connect/token`, porque el limitador corre antes de leer el formulario y no puede distinguir el grant.
7. Revocar el Dispositivo (`POST /api/devices/{id}/revoke`) revoca su Sesión y marca `RevokedAt`; sus refresh tokens dejan de funcionar al instante. También invalida el código de revinculación vigente que lo tenga como destino.

**Revinculación de un Dispositivo en `RelinkRequired`** (decisión del usuario en [Q34](../research/05-preguntas-resueltas.md#q34), resuelta: se reutiliza el mismo `Device`; el mecanismo es **decisión del agente**):
1. En la PWA, el **propietario** pulsa "Revincular" sobre un Dispositivo en `relink_required`: `POST /api/devices/link-codes` con `{deviceId}`. `IssueDeviceLinkCode` comprueba que el `Device` existe, es del usuario de la sesión (si no, `404 device_not_found`, sin revelar si existe) y está en `RelinkRequired` (si está activo o revocado, `409 device_not_relink_required`). Genera un código igual que el de vinculación (formato, caducidad, solo hash, uno vigente por usuario) con `TargetDeviceId` = ese Dispositivo. Ni un `admin` ni el `superadmin` pueden emitirlo para Dispositivos ajenos: el código da una credencial que actúa como el Dispositivo y su usuario, así que solo la genera ese usuario (pueden revocarlo, como hasta ahora). Se audita `identity.device.link_code_issued` con `TargetId` = el Dispositivo.
2. El agente usa el mismo grant de vinculación. **El Dispositivo lo fija el código, no el agente**: el agente no envía ningún `device_id`, así que nadie puede reclamar un `Device` por su identificador.
3. `RedeemDeviceLinkCode` lee el código sin consumirlo (`FindActiveAsync`) y, si lleva `TargetDeviceId`, comprueba en la misma transacción que el `Device` sigue en `RelinkRequired`, que es del usuario del código y que `platform` coincide con la suya; si no, `400 invalid_grant` (igual que un código inválido) y el código no se consume. Después lo canjea de forma atómica (`TryRedeemAsync` con ese `DeviceId`) y devuelve el `SessionSubject` del **mismo** `Device`. El adaptador emite la credencial nueva y guarda el id de la Sesión en `Device.CredentialId`; se fija `RelinkedAt`. `device_name` se valida igual pero se ignora: el nombre solo cambia con `RenameDevice`.
4. Respuesta: tokens OAuth estándar y el mismo `device_id`. Se audita `identity.device.relinked`. **No** se publica `DeviceLinked`: el `Device` ya estaba vinculado, Storage no tiene nada que crear y el `DeviceRoot`, los Jobs y el historial siguen asociados a su `DeviceId`.
5. Un código **sin** `deviceId` sigue creando un `Device` nuevo (un equipo distinto, o uno cuyo `Device` se revocó). La PWA ofrece "Revincular" en cada Dispositivo en `relink_required` y avisa al generar un código normal si el usuario tiene alguno, para que no quede abandonado (issue 0037).
6. **Un código de revinculación vale más que uno normal** (decisión del usuario en [Q65](../research/05-preguntas-resueltas.md#q65), resuelta: se documenta, no cambia el mecanismo). Un código normal robado solo da un `Device` nuevo con un `DeviceRoot` vacío; uno de revinculación da el `Device` existente, con lectura y escritura sobre **todo su `DeviceRoot`** de backups. La comprobación de plataforma del canje (3 valores) **no es un control de seguridad**: solo evita errores de manejo. Como una `reuse_detected` es una señal de posible robo de la credencial, la PWA avisa junto al botón «Revincular»: «si sospechas un robo, revoca el Dispositivo en lugar de revincularlo» (issue 0037). Lo prueba el issue 0039. Con Q69 (punto 7), una sesión PWA robada puede llevar a `RelinkRequired` cualquier Dispositivo activo de su usuario y revincularlo; no es una escalada respecto a lo que esa sesión ya puede hacer (emitir Tokens). Sin mitigaciones nuevas (revisión del PR #10).
7. **Forzar `RelinkRequired`** (decisión del usuario en [Q69](../research/05-preguntas-resueltas.md#q69), resuelta; issue 0135). Si el agente pierde la respuesta del canje de vinculación o de revinculación, el `Device` queda `Active` con una credencial que nadie tiene (`ValidateSessionAsync` solo acepta la Sesión vigente, §6.5) y no se puede revincular. El propietario pulsa en la PWA «Este equipo no llegó a conectarse» sobre un Dispositivo `active`: `POST /api/devices/{id}/force-relink` (`ForceDeviceRelink`). `CredentialId` pasa a null con una actualización condicional (`WHERE Id = @device AND CredentialId = @leído AND RevokedAt IS NULL`) y, solo si afecta a una fila, se revoca **la Sesión `@leído`** y no todas las del Dispositivo, para no tocar una Sesión nueva si el propietario revincula entre medias **(decisión del agente, revisión del PR #10)**; se audita `identity.device.relink_forced`. El `Device` queda en `RelinkRequired` y se revincula con el flujo anterior sobre el mismo `Device`, con su `DeviceRoot`, sus Jobs y su historial. No se publica ningún evento: las Ejecuciones abiertas del Dispositivo se cierran como en cualquier otro `relink_required` (backup.md §6.11), y las que empezaron antes de `RelinkedAt` se cierran también aunque la revinculación llegue antes de la siguiente reconciliación (issue 0122). Solo con **sesión interactiva del propietario**: el `admin` gestor y el `superadmin` reciben `404 device_not_found`, igual que al pedir un código de revinculación, porque forzar la revinculación solo sirve para emitir después ese código, que solo el propietario puede pedir; para cortar un Dispositivo ajeno siguen teniendo `RevokeDevice` **(decisión del agente)**. Si el Dispositivo ya está en `RelinkRequired` o revocado, o la actualización condicional no afecta a ninguna fila, `409 device_not_active` **(código: decisión del agente)**. La PWA pide confirmación y avisa de que un agente que sí tenga la credencial dejará de funcionar hasta revincularlo. *Implementado (issue 0135):* si la revocación de la Sesión `@leído` falla tras la actualización condicional, se audita `identity.session.revocation_failed` (`reason: relink_forced`) y la respuesta sigue siendo `204`, porque esa Sesión ya no es la vigente del Dispositivo y `ValidateSessionAsync` la rechaza (§6.5) **(decisión del agente)**.

La credencial del Dispositivo **es** su refresh token rotatorio; no hay secreto de cliente por Dispositivo **(decisión local)**. `Device.LastSeenAt` se actualiza al refrescar, como mucho una vez por minuto.

### 6.7 Emisión, uso y revocación de Tokens
1. Desde la PWA, `POST /api/tokens` con nombre, tipo (`api_key` o `ai`), `scopeNodeIds`, `scopeActions` y `expiresAt`.
2. Validaciones de dominio (§2.3). En E1 los `scopeNodeIds` solo se validan como identificadores bien formados; la existencia del Nodo y la acción `token.issue` sobre él se comprueban en E3 (y los Nodos llegan con E2).
3. Se genera `dc_ak_<prefijo>_<secreto>` (o `dc_ai_…`): prefijo público de 12 caracteres para buscarlo y secreto de 256 bits en base64url. Se guarda `SHA-256` del token completo **(formato: decisión local)**.
4. La respuesta incluye el token completo **una sola vez**. Los listados nunca lo devuelven.
5. Uso: `Authorization: Bearer dc_…`. `ValidateToken` busca por prefijo, compara el hash en tiempo constante, comprueba caducidad, revocación y que el propietario esté `Active`. Devuelve `CurrentPrincipal(Type = Token, Scope = …)`. `LastUsedAt` se actualiza como mucho una vez por minuto.
6. En E1 los Tokens solo se pueden usar contra `GET /api/me` (y los endpoints que E2/E3/E8 añadan); la evaluación real de scopes sobre Nodos llega con E3. En los endpoints de gestión de identidad reciben `403 interactive_session_required`.
7. Revocación: `POST /api/tokens/{id}/revoke`. Efecto inmediato.

### 6.8 Registro manual de clientes OAuth
1. El `superadmin` registra un cliente en la PWA (`POST /api/admin/oauth-clients`) con nombre, `redirectUris` (HTTPS, o `http://127.0.0.1`/`http://localhost` con cualquier puerto para clientes nativos) y scopes permitidos.
2. Se crea un cliente **público** (sin secreto), PKCE `S256` obligatorio, solo `authorization_code` y `refresh_token`, con consentimiento obligatorio. Se devuelve el `client_id`, que el usuario copia en su cliente MCP. **Cambio de Q118** (decisión del usuario, 2026-11-11): el superadmin puede registrar también clientes **confidenciales**, con un secreto que genera el servidor, se muestra una vez y se guarda solo como hash, y con PKCE igualmente obligatorio; detalle en [§15.9](#159-clientes-oauth-confidenciales-q118). La decisión local de E1 «sin clientes confidenciales» deja de valer.
3. Deshabilitar el cliente revoca todas sus Sesiones. Los clientes de primera parte (`devicecloud-pwa`, `devicecloud-agent`) se siembran al arrancar y no se pueden modificar desde la API.
4. Decisión del usuario en [Q16](../research/05-preguntas-resueltas.md#q16), resuelta: registro **manual** solo por el `superadmin` (nunca por un `admin`) y **sin DCR**. El spike S2 (issues 0003 y 0004) puede concluir que los clientes MCP reales necesitan otro mecanismo (p. ej. Client ID Metadata Documents): el issue 0032 **se revisa con la conclusión de S2 antes de implementarse**. Scopes OAuth de acciones y restricción por Nodo para clientes MCP: se deciden en E8 con el resultado de S2 ([Q25](../research/05-preguntas-resueltas.md#q25), resuelta con esa condición).

Scopes OAuth definidos en E1: `openid`, `profile`, `offline_access`, `dc.api` **(decisión local)**. `dc.api` da acceso a la API con los permisos del usuario **excepto las acciones sensibles** (`share`, `admin`, `token.issue`) y la gestión de identidad: el mismo límite que los Tokens de IA ([Q26](../research/05-preguntas-resueltas.md#q26), resuelta). La PWA también pide `dc.api`; si puede compartir, administrar o emitir Tokens es por ser una sesión interactiva (`dc_kind = pwa`), no por el scope. Ningún scope OAuth concede esas acciones a un cliente de terceros.

Si una IA (cliente OAuth o Token) necesita una acción sensible, no la ejecuta directamente: la pide a través del flujo de **aprobación humana fuera de banda** (Approvals, ADR-0009). Lo registra [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), que complementa a ADR-0009. El detalle de ese flujo y de las tools se especifica en E8 (MCP), igual que el formato de los scopes de Nodos y acciones para clientes MCP ([Q25](../research/05-preguntas-resueltas.md#q25), resuelta con la condición de decidirlo en E8 con el resultado de S2).

### 6.9 Desactivación de usuario
1. `POST /api/admin/users/{id}/deactivate`. Reglas: no al último `superadmin`, no a uno mismo, `admin` solo sobre `user`.
2. En una transacción del módulo: `Status = Deactivated`, nuevo `SecurityStamp`, todos sus Tokens revocados, todos sus Dispositivos revocados, Invitaciones vigentes invalidadas, Códigos de vinculación invalidados.
3. A continuación, `IIdentityProvider.RevokeSessionsAsync(usuario)` revoca todas sus Sesiones (PWA, Dispositivos y clientes OAuth). Si falla, la comprobación del estado del usuario en cada petición (todas las Sesiones y Tokens, tabla de §6.5) garantiza que no pueda operar **(decisión local)**.
4. Sus Espacios, Nodos y Versiones **no se tocan**. Se publica `UserDeactivated` y se audita `identity.user.deactivated`.
5. `ReactivateUser` devuelve el acceso por contraseña; Dispositivos y Tokens siguen revocados.
6. No hay borrado definitivo de usuarios en el MVP ([Q42](../research/05-preguntas-resueltas.md#q42)): la desactivación es el final del ciclo de vida de un usuario y su fila se conserva para la autoría y la auditoría.

> **Implementado en el issue 0033.**
>
> - **Casos de uso.** `DeactivateUser` y `ReactivateUser` (`Identity.Application/Invitations/UserDeactivation.cs`) devuelven `UserCommandResult`. Ambos releen al actor en BD y le exigen estar `Active` con rol `admin` o superior; si no, devuelven `insufficient_role` auditado como `identity.access.denied` (operaciones `user.deactivate` y `user.reactivate`).
> - **Orden de comprobaciones.** Si el destino no existe, `404 user_not_found`. Después se aplica `UserManagementPolicy`: primero las reglas sobre uno mismo y luego `last_superadmin`, así que el único superadmin que se desactiva recibe `cannot_deactivate_self`. Cada denegación se audita. Un usuario ya desactivado da `409 user_not_active` y una reactivación de quien no está desactivado da `409 user_not_deactivated`.
> - **Serialización.** `DeactivateUser` comparte con `ChangeUserRole` el semáforo `UserManagementSupport.SuperadminGate`, para que el recuento de superadmins y el cambio que depende de él no se intercalen.
> - **Transacción del módulo (paso 2).** Se hace con el puerto nuevo `IUserDeactivationStore.SaveDeactivationAsync(User)`, implementado en `Persistence/UserDeactivationStore.cs`. Guarda primero al usuario con concurrencia optimista (`xmin`): si pierde la carrera, da `409 concurrent_update` sin tocar nada más. Después revoca los Dispositivos y Tokens no revocados (`RevokedAt` = `DeactivatedAt`, `RevokedByUserId` = quien desactiva) e invalida las Invitaciones y los Códigos de vinculación vigentes. Devuelve `UserDeactivationOutcome(RevokedDevices, RevokedTokens)`.
> - **Sesiones (paso 3).** `RevokeSessionsAsync(new SessionQuery { UserId })` se llama sin filtro de tipo, así que revoca las Sesiones de PWA, de Dispositivo y de cliente OAuth. Si falla, la desactivación se mantiene y se audita `identity.session.revocation_failed` (`reason = user_deactivated`).
> - **Auditoría y eventos.** Después se audita `identity.user.deactivated`, con `Details` `revokedDevices`, `revokedApiCredentials` (número de Tokens; la clave no puede contener la palabra «token» por el filtro de secretos) y `revokedSessions` (solo si el proveedor respondió). Después se publican `UserDeactivated(UserId, DeactivatedBy)` y, **por cada credencial revocada**, `DeviceRevoked` y `TokenRevoked` **(decisión local)**, para que Replication, Approvals y Notifications reaccionen igual que ante una revocación individual.
> - **Reactivación.** `ReactivateUser` pasa al usuario a `Active` si tiene contraseña y a `PendingActivation` si nunca la tuvo, y lo desbloquea. No reemite Invitación ni restaura credenciales. Audita `identity.user.reactivated` (`Details` `status`) y publica `UserReactivated(UserId)`.
> - **REST.** `POST /api/admin/users/{id}/deactivate` y `/reactivate`, con `RequireAdminOrAbove` y respuesta `204`.

## 7. Eventos de dominio y auditoría

### 7.1 Eventos publicados (`DeviceCloud.Identity.Contracts`)

| Evento | Datos | Consumidores previstos |
|---|---|---|
| `UserCreated` | UserId, Role, CreatedBy (`UserId?` de quien lo crea; en `CompleteSetup`, nulo); publicado en `CompleteSetup` y `CreateUser` desde 0048 | E2 (Espacio personal), E3 (asignación automática al admin creador) |
| `UserActivated` | UserId | - |
| `UserRoleChanged` | UserId, OldRole, NewRole, ChangedBy | E3 (limpieza de asignaciones; no hay caché de autorización), E9 (quita los avisos del sistema a quien deja de ser superadmin) |
| `UserDeactivated` | UserId, DeactivatedBy | E2 (marca de dueño inactivo y reasignación de Espacios), E4 (cancelar Ejecuciones), E8 (Approvals), E9 (desactiva sus canales), E10 (Destinos `owner_deactivated`) |
| `UserReactivated` | UserId | E10 (Destinos `owner_deactivated` vuelven a `Active`) |
| `DeviceLinked` | DeviceId, UserId, Platform | E2/E4 (crear `DeviceRoot`). No se publica al revincular un `Device` existente (Q34) |
| `DeviceRevoked` | DeviceId, UserId | E4 (cancelar subidas en curso), E9 (borra el canal Android), E10 (Destinos `device_revoked`) |
| `TokenRevoked` | TokenId, OwnerUserId | E8 (Approvals) |
| `DeviceRelinkRequired` (E9, §16.1) | DeviceId, UserId, Reason{`reuse_detected`, `released_by_agent`, `forced_by_owner`}, At | E9 |
| `PasswordResetIssued` (E9, §16.1) | UserId, IssuedByUserId?, InvitationId, At | E9 |
| `ClientGrantRevoked` (E8, §15.4) | GrantId, UserId, ClientId | E8 (Approvals) |
| `OAuthClientDisabled` (E8, §15.4) | ClientId | E8 (Approvals) |

Se publican tras el commit mediante `IIdentityEventPublisher`; en E1 no hay consumidores en otros módulos. Mecanismo entre módulos (decisión del usuario en [Q36](../research/05-preguntas-resueltas.md#q36), que concreta Q27): cada módulo define en su `Contracts` sus eventos y su interfaz de manejador (`IIdentityEventHandler<T>`); el publicador despacha en proceso **tras el commit**; el fallo de un manejador se registra y no afecta al caso de uso; los manejadores son **idempotentes** y cada consumidor tiene una **reconciliación periódica** que repara los eventos perdidos. **Sin outbox**: si el proceso cae entre el commit y el despacho, el evento se pierde hasta la reconciliación. Lo implementa el issue 0048.

### 7.2 Catálogo de eventos de auditoría de E1

Todas las entradas llevan principal, fecha, resultado y dirección de origen; nunca contraseñas, tokens, códigos ni hashes.

| Acción | Cuándo | Principal |
|---|---|---|
| `identity.setup.completed` | Asistente completado | Anónimo → superadmin |
| `identity.login.succeeded` / `identity.login.failed` | Login con contraseña (motivo en `Details`: `bad_password`, `unknown_user`, `locked`, `pending`, `deactivated`) | Anónimo (UserId si se conoce) |
| `identity.user.locked` / `identity.user.unlocked` | Bloqueo al quinto fallo (o al umbral por cuenta en el perfil Internet) / desbloqueo. `Details.scope` = `account` o `account_and_source` (0073) | Sistema / admin |
| `identity.password.changed` | Cambio propio o aceptación de restablecimiento | Usuario |
| `identity.password.reset_issued` | Admin genera enlace de restablecimiento | Admin |
| `identity.user.created` / `identity.invitation.issued` / `identity.invitation.accepted` | Alta e Invitaciones | Admin / invitado |
| `identity.user.role_changed` | Cambio de rol | Superadmin |
| `identity.user.deactivated` / `identity.user.reactivated` | Baja y reactivación | Admin |
| `identity.device.link_code_issued` / `identity.device.linked` / `identity.device.relinked` / `identity.device.revoked` | Vinculación, revinculación sobre el mismo `Device` (Q34) y revocación de Dispositivos | Usuario / Dispositivo / admin |
| `identity.device.relink_forced` | El propietario fuerza `RelinkRequired` desde la PWA (Q69, issue 0135) | Usuario |
| `identity.session.revoked` / `identity.session.reuse_detected` | Revocación manual y por reutilización | Usuario / Sistema |
| `identity.session.revocation_failed` | Falla la revocación de las demás Sesiones tras cambiar la propia contraseña (`500 session_revocation_failed`) | Usuario |
| `identity.token.issued` / `identity.token.revoked` | Emisión y revocación de Tokens | Usuario / admin |
| `identity.oauth_client.registered` / `identity.oauth_client.updated` / `identity.oauth_client.disabled` | Clientes OAuth | Superadmin |
| `identity.access.denied` | `403` en un caso de uso de identidad | Cualquiera |
| `identity.recovery.used` | Uso del comando de recuperación fuera de banda (Q32, issue 0040) | Sistema (operador del host) |

La escritura en auditoría se hace en su propia transacción justo después del commit del caso de uso; si falla, la operación no se deshace y se registra un error en los logs **(decisión local; E3 puede introducir un outbox)**.

## 8. Ajustes

Expuestos por `IIdentitySettings`, leídos de configuración (sección `Identity`) con estos valores por defecto. Se validan al arrancar: un valor fuera de rango impide arrancar el Host con un mensaje claro.

> **Desde E5** ([ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md)): `LockoutDuration` y `AccountLockoutThresholdInternet` son ajustes de negocio que se guardan en Settings y se editan desde la PWA; la configuración solo los siembra ([settings.md §2](settings.md#2-catálogo-de-ajustes)). El resto de esta tabla sigue en configuración.

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `AccessTokenLifetime` | 15 min | 5–60 min | Usuario |
| `PwaRefreshLifetime` (deslizante) | 30 días | 1–90 días | Usuario |
| `DeviceRefreshLifetime` (deslizante) | 180 días | 7–730 días | Decisión local ("larga duración") |
| `RefreshReuseLeeway` (Sesiones `Pwa` y `OAuthClient`) | 0 s | 0–30 s | Usuario ([Q33](../research/05-preguntas-resueltas.md#q33), resuelta) |
| `DeviceRefreshReuseLeeway` (Sesiones `Device`) | 10 s | 0–60 s | Usuario (gracia solo para `Device`, Q33); cifra: propuesta local, a revisar con el spike S3; rango: decisión local |
| `DeviceLinkCodeLifetime` | 10 min | 2–30 min | Usuario ("pocos minutos"), valor: decisión local |
| `InvitationLifetime` | 72 h | 1 h–14 días | Decisión local |
| `LockoutThreshold` | 5 (fijo, no configurable) | - | Usuario |
| `LockoutDuration` | 15 min | 1 min–24 h | Usuario (configurable), valor: decisión local |
| `LockoutScope` | `Account` | `Account`, `AccountAndSourceAddress` | Usuario ([Q32](../research/05-preguntas-resueltas.md#q32): por cuenta y dirección de origen en el perfil Internet). Elegirlo por configuración y no por detección del perfil: decisión local (issue 0073). Requiere Q35 resuelta (proxies de confianza) |
| `AccountLockoutThresholdInternet` | 50 | 20–500 | Usuario (confirmado, configurable; issue 0073): capa por cuenta del modo `AccountAndSourceAddress`. Rango: decisión local |
| `ApiTokenMaxLifetime` | 365 días | 1–730 días | Decisión local |
| `PublicUrls` | - (obligatorio) | URLs absolutas | ADR-0018. **La primera entrada es la URL canónica**: es la que usan los enlaces que genera el servidor (`{PublicUrl}` en Invitaciones, restablecimientos y recuperación fuera de banda) **(decisión local)** |
| `Argon2` (`MemoryKiB`, `Iterations`, `Parallelism`) | 65536, 3, 1 | mínimo OWASP: 19456, 2, 1 | Usuario ([Q21](../research/05-preguntas-resueltas.md#q21), resuelta: m = 64 MiB, t = 3, p = 1, configurables) |
| `RateLimits` (login, token, invitaciones, setup) | 10 peticiones/min por dirección (IPv4 completa; IPv6 agrupada por /64, como el bloqueo de 0073) | 1–1000 | Propuesta local (ADR-0018 exige limitar en el modo internet, no fija el valor; [Q35](../research/05-preguntas-resueltas.md#q35) la mantiene como propuesta). La dirección es la que resuelve `ForwardedHeaders` (§9) |

> **Implementado (issue 0019)**: `IdentitySettingsSnapshot` e `IdentitySettingsValidator` están en `Identity.Application` (`Settings/`); `IdentityOptions`, su validador y el adaptador `IdentitySettings` (sobre `IOptionsMonitor`) en `Identity.Infrastructure`; el Host enlaza la sección `Identity`. El snapshot incluye `RateLimitPerMinute` (nombre de la fila `RateLimits`) y `LockoutThreshold` (siempre 5; otro valor impide arrancar), pero **no** `Argon2`: son parámetros de infraestructura que el hasher lee una vez al arrancar desde la misma sección, con rango de 19456–1048576 KiB, 2–10 iteraciones y 1–16 de paralelismo (mínimo OWASP; los máximos son decisión local). El módulo solo se registra, y por tanto solo valida, si hay cadena de conexión (0017).

## 9. Seguridad

- **Contraseñas**: política NIST SP 800-63B de §2.3 ([Q15](../research/05-preguntas-resueltas.md#q15), resuelta): de 12 a 128 puntos de código tras NFKC, sin reglas de composición, contra una lista local de contraseñas comunes y contra el nombre de usuario. Se hashea la contraseña ya normalizada (NFKC, UTF-8) con Argon2id y parámetros en la cadena PHC; si los parámetros cambian, se rehashea en el siguiente login correcto. El bloqueo por cuenta y por dirección (Q32) no cambia.
- **Enumeración de usuarios**: login, Invitaciones y Códigos de vinculación responden igual sea cual sea el motivo del fallo. El login hace una verificación de Argon2id contra un hash ficticio cuando el usuario no existe, para igualar tiempos.
- **Secretos aleatorios** (Invitaciones, Códigos, Tokens): `RandomNumberGenerator`; se guarda solo su SHA-256; comparación en tiempo constante. Tokens y enlaces se muestran una sola vez.
- **OAuth**: PKCE `S256` obligatorio, sin flujo implícito ni *password grant*, `redirect_uri` con coincidencia exacta, `state` y `nonce` en la PWA, refresh tokens rotatorios con detección de reutilización, revocación inmediata.
- **Cookie de autorización**: prefijo `__Host-`, HttpOnly, Secure, SameSite=Strict y vida de 10 minutos. Los POST que dependen de ella exigen además una cabecera antiforgery.
- **PWA**: el refresh token queda en el almacenamiento del navegador (cliente público). Mitigaciones: rotación con detección de reutilización, CSP estricta servida por el Host, sin scripts de terceros.
- **Límite de peticiones** con el *rate limiter* de ASP.NET Core en login, `/connect/token`, Invitaciones y setup (`429` con Problem Details). Imprescindible en el modo internet de ADR-0018. Detrás de un proxy inverso (perfil 3 de ADR-0018) la "dirección de origen" del límite, del bloqueo por dirección (0073) y de `SourceAddress` en auditoría la da `ForwardedHeaders` (decisión del usuario en [Q35](../research/05-preguntas-resueltas.md#q35), resuelta): **desactivado por defecto**; con el perfil `proxy` (Caddy, issue 0012) se activa **solo** para los proxies declarados en configuración (`KnownProxies`/`KnownNetworks`). En el perfil `proxy`, Caddy tiene una IP fija en la red interna del compose y se declara en `KnownProxies` (no la subred), con `ForwardLimit = 1`: solo cuenta la última entrada de `X-Forwarded-For`, la que añade Caddy (revisión del PR #8). Un `X-Forwarded-For` que llega de cualquier otra dirección se ignora.
- **Bloqueo y recuperación (decisión del usuario en [Q32](../research/05-preguntas-resueltas.md#q32))**: la política de bloqueo no cambia (5 fallos, duración configurable). Con el bloqueo por cuenta, quien conozca un nombre de usuario puede mantener esa cuenta bloqueada indefinidamente enviando 5 intentos cada 15 minutos, y un superadmin solo puede desbloquearlo otro superadmin. Por eso:
  - **Recuperación fuera de banda** (issue 0040): `identity recover --user <nombre>` ejecutado en el contenedor, solo para superadmins y auditado (`identity.recovery.used`). Desbloquea la cuenta y escribe un enlace de restablecimiento en la salida estándar, nunca en los logs.
  - **Perfil expuesto a Internet** (perfil 3 de ADR-0018, issue 0073): `LockoutScope = AccountAndSourceAddress`. Los fallos se cuentan por par (cuenta, dirección de origen normalizada a /64 en IPv6) **además de por cuenta**. El par se bloquea a los 5 fallos, así que un tercero desde una dirección no bloquea al usuario legítimo; la cuenta se bloquea con `AccountLockoutThresholdInternet` (50, configurable, confirmado por el usuario), lo que acota los intentos de un atacante con muchas direcciones. El límite de peticiones también es por dirección y **no** frena ese caso: lo frena la capa por cuenta. Coste aceptado: con unas 10 direcciones o /64 distintas un tercero puede volver a bloquear la cuenta (recuperación con 0027 o 0040). **Precondición** ([Q35](../research/05-preguntas-resueltas.md#q35), resuelta): proxies de confianza declarados; si se confiara en un `X-Forwarded-For` falsificable, la capa por par y el límite por dirección quedarían anulados y solo protegería la capa por cuenta. Por eso el Host no arranca con `LockoutScope = AccountAndSourceAddress` salvo que `Network:ForwardedHeaders:Enabled = true` y la lista de proxies de confianza no esté vacía (issues 0012 y 0073).
  - En los perfiles LAN y VPN se mantiene el bloqueo por cuenta. Se recomienda crear un segundo superadmin.
- **Riesgo residual del cambio de contraseña (B1 de la revisión de E1)**: si falla la revocación tras cambiar la propia contraseña (`500 session_revocation_failed`), las demás Sesiones `Pwa` y `OAuthClient` del usuario **siguen vivas** hasta que el usuario las cierre desde la cuenta (la PWA se lo ofrece) o caduquen. Se acepta porque la contraseña ya está cambiada, el fallo se audita (`identity.session.revocation_failed`) y regenerar el `SecurityStamp` cerraría también la Sesión actual.
- **Transporte**: TLS fuera de la LAN (ADR-0018); cabeceras `Strict-Transport-Security`, `X-Content-Type-Options`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` en respuestas con secretos.
- **Logs**: nunca contraseñas, tokens, códigos, enlaces de Invitación ni cabeceras `Authorization` (refuerza la convención de 0011, que redacta en logs y trazas los secretos con prefijo `dc_ak_`, `dc_ai_`, `dc_rp_` y `dc_cs_`). Hay un test que lo comprueba (issue 0039). Única excepción, por diseño: el código de instalación de §6.2, que se escribe en la salida estándar (no por `ILogger`) solo mientras el primer arranque está pendiente.
- **Claves de firma y cifrado de OpenIddict y anillo de Data Protection**: se generan en el primer arranque y se guardan en PostgreSQL (las claves de OpenIddict, protegidas con Data Protection; el anillo, con `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`, dependencia aprobada). Decisión del usuario en [Q28](../research/05-preguntas-resueltas.md#q28), resuelta; E10 las excluye del volcado ([ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), §17). **El anillo se cifra en reposo con un certificado de la instalación** (`ProtectKeysWithCertificate`), montado como secreto fuera del volumen de PostgreSQL; sin él, o con otro, el Host no arranca (decisión del usuario en [Q133](../research/05-preguntas-resueltas.md#q133), [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md); detalle en §19).
- **Segundo factor**: no en E1. `UserCredential.Kind` y el flujo de login (que devuelve un `GrantDecision`) permiten añadir un paso adicional sin romper el contrato.

## 10. API REST

Prefijo `/api` para la API propia y `/connect` para OAuth/OIDC **(decisión local)**. Errores en formato Problem Details (RFC 9457) con la extensión `code` (los códigos de §5). Sin sesión: `401`. Con sesión pero sin permiso: `403` con `code` y entrada de auditoría `identity.access.denied`.

### 10.1 Setup, autenticación y perfil

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/setup/status` | - | `200 {setupRequired}` | - |
| `POST /api/setup` | `{installationCode, userName, displayName, password}` | `201 {userId}` | `400 invalid_username`, `400 password_policy_violation`, `403 installation_code_invalid`, `409 setup_already_completed`, `429` |
| `POST /api/auth/login` | `{userName, password}` | `204` + cookie `__Host-dc.auth` | `401 invalid_credentials`, `429` |
| `GET /api/auth/consent/{requestId}` | - (cookie) | `200 {client: {clientId, displayName, redirectHost}, scopes: [...]}` (`Cache-Control: no-store`) | `404 consent_request_invalid`, `401` |
| `POST /api/auth/consent` | `{requestId, approve}` (cookie y cabecera `X-DC-Antiforgery`, con cualquier valor) | `200 {redirectUri}` (`Cache-Control: no-store`) | `400 consent_request_invalid` (también sin la cabecera), `401` |
| `POST /api/auth/logout` | - (bearer) | `204` | `401` |
| `GET /api/me` | - | `200 {id, userName, displayName, role, principalType, scope?}` (`scope` solo con un Token) | `401` (`invalid_token` con un Token no válido) |
| `POST /api/me/password` | `{currentPassword, newPassword}` | `204` | `400 invalid_current_password`, `400 password_policy_violation`, `403 interactive_session_required`, `500 session_revocation_failed` (contraseña ya cambiada; se audita `identity.session.revocation_failed`) |
| `GET /api/me/sessions` | - | `200 [{id, kind, clientId, deviceId?, createdAt, lastUsedAt, current}]` | `403 interactive_session_required` |
| `DELETE /api/me/sessions/{id}` | - | `204` | `404 session_not_found` |

### 10.2 OAuth / OIDC (OpenIddict)

| Ruta | Uso |
|---|---|
| `GET /.well-known/openid-configuration`, `GET /.well-known/oauth-authorization-server`, `GET /.well-known/jwks` | Metadatos y claves públicas |
| `GET /connect/authorize` | Authorization Code + PKCE (`S256`). Redirige a `/login` o a `/consent?requestId=…` de la PWA cuando hace falta (§6.4) |
| `POST /connect/token` | `authorization_code`, `refresh_token`, `urn:devicecloud:params:oauth:grant-type:device_link_code`. Errores OAuth estándar (`invalid_grant`, `invalid_client`, `unsupported_grant_type`) |
| `POST /connect/revoke` | Revocación (RFC 7009) |
| `GET /connect/userinfo` | Clientes propios: `sub`, `name`, `preferred_username`, `dc_role`. Terceros: `sub`, y `name` y `preferred_username` solo con `profile` concedido; nunca `dc_role` (en el access token va cifrado y el `id_token` solo lleva `sub` como dato del usuario) |

### 10.3 Invitaciones

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `POST /api/invitations/inspect` | `{token}` | `200 {userName, displayName, purpose, expiresAt}` | `404 invitation_invalid`, `429` |
| `POST /api/invitations/accept` | `{token, password}` | `204` (la política de contraseñas se comprueba antes de consumir: una contraseña débil no quema el enlace) | `404 invitation_invalid`, `400 password_policy_violation` (con `reasons`), `429` |

### 10.4 Administración de usuarios (`superadmin`, `admin`)

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/users` | `?status=&role=&q=` | `200 [UserSummary]`: `{id, userName, displayName, role, status, locked}`; `locked` indica si el bloqueo está en vigor en el momento de la consulta (`LockoutEndsAt > now` con el reloj del servidor), sin `lockoutEndsAt` (está en el detalle). El `user` de `POST /api/admin/users` tiene la misma forma | `403` |
| `POST /api/admin/users` | `{userName, displayName, role}` | `201 {user, invitationUrl, expiresAt}` | `400 invalid_username`, `400 invalid_display_name`, `400 invalid_role`, `403 insufficient_role`, `403 role_not_assignable`, `409 username_taken` |
| `GET /api/admin/users/{id}` | - | `200 UserDetail` (incluye bloqueo de la cuenta, `lockedSourceCount` en el perfil Internet (0073) y nº de Dispositivos y Tokens activos) | `404 user_not_found` |
| `PATCH /api/admin/users/{id}` | `{displayName}` | `204` | `403 user_not_manageable`, `404` |
| `PUT /api/admin/users/{id}/role` | `{role}` | `204` | `403` (no superadmin), `409 last_superadmin`, `409 cannot_change_own_role` |
| `POST /api/admin/users/{id}/invitation` | - | `201 {invitationUrl, expiresAt}` | `404 user_not_found`, `409 user_not_pending`, `403 user_not_manageable`, `403 insufficient_role` |
| `POST /api/admin/users/{id}/password-reset` | - | `201 {resetUrl, expiresAt}` | `409 user_not_active`, `403 user_not_manageable` |
| `POST /api/admin/users/{id}/unlock` | - | `204` | `403 user_not_manageable`, `404` |
| `POST /api/admin/users/{id}/deactivate` | - | `204` | `409 last_superadmin`, `409 cannot_deactivate_self`, `403 user_not_manageable` |
| `POST /api/admin/users/{id}/reactivate` | - | `204` | `409 user_not_deactivated`, `403 user_not_manageable` |

### 10.5 Dispositivos

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `POST /api/devices/link-codes` | `{deviceId?}` (revinculación, Q34) | `201 {code, expiresAt, deviceId?}` | `403 interactive_session_required`, `404 device_not_found`, `409 device_not_relink_required` |
| `GET /api/devices` | `?userId=&includeRevoked=` | `200 [{id, name, platform, status, linkedAt, relinkedAt, lastSeenAt, revokedAt}]` (`status`: `active`, `relink_required`, `revoked`) | `403 user_not_manageable` (si `userId` ajeno) |
| `PATCH /api/devices/{id}` | `{name}` | `204` | `400 invalid_device_name`, `404 device_not_found`, `409 concurrent_update` (otra petición cambió el Dispositivo a la vez; revisión final de E1) |
| `POST /api/devices/{id}/revoke` | - | `204` | `404 device_not_found`, `409 device_already_revoked`, `403` |
| `POST /api/devices/{id}/force-relink` (Q69, issue 0135, implementado) | - | `204` sin cuerpo | `401` sin credencial, `403 session_kind_not_allowed` (Sesión `Device`), `403 interactive_session_required` (Token o Sesión `OAuthClient`), `404 device_not_found`, `409 device_not_active` |

La ruta `POST /devices/register` de la [arquitectura §6](../research/03-arquitectura-propuesta.md#6-api-resumen) se materializa como `POST /api/devices/link-codes` + el grant de vinculación en `/connect/token`.

### 10.6 Tokens

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `POST /api/tokens` | `{name, kind, scopeNodeIds[], scopeActions[], expiresAt}` | `201 {id, prefix, token, expiresAt, …}` (`token` solo aquí) | `400 forbidden_scope_action`, `400 invalid_scope` (con `nodeId` si el Nodo no existe o está inactivo), `403 node_action_denied` (con `nodeId`, sin `token.issue`; issue 0088), `400 invalid_token_kind`, `400 invalid_token_name`, `400 expiration_required`, `400 expiration_too_long`, `403 interactive_session_required` |
| `GET /api/tokens` | `?ownerId=&includeRevoked=` | `200 [{id, name, kind, prefix, scopeNodeIds, scopeActions, createdAt, expiresAt, lastUsedAt, revokedAt}]` | `403 user_not_manageable` |
| `POST /api/tokens/{id}/revoke` | - | `204` | `404 token_not_found`, `409 token_already_revoked`, `403` |

### 10.7 Clientes OAuth (`superadmin`)

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/admin/oauth-clients` | - | `200 [{clientId, displayName, kind, redirectUris, allowedScopes, createdAt, disabledAt}]` (`kind`: `first_party_pwa`, `first_party_agent`, `third_party`; `createdAt` es `null` en los de primera parte) | `403` |
| `POST /api/admin/oauth-clients` | `{displayName, redirectUris[], allowedScopes[]}` | `201 {clientId}` | `400 invalid_display_name`, `400 invalid_redirect_uri`, `400 invalid_scope`, `403` |
| `PATCH /api/admin/oauth-clients/{clientId}` | `{displayName?, redirectUris?, allowedScopes?}` | `204` | `409 client_is_first_party`, `404 client_not_found`, `409 concurrent_update` |
| `POST /api/admin/oauth-clients/{clientId}/disable` | - | `204` | `409 client_is_first_party`, `404 client_not_found` |

Las URI *loopback* se guardan y se listan **sin puerto** (el cliente queda como nativo y se acepta cualquier puerto, RFC 8252 §7.3); una URI `https` debe coincidir literalmente en `/connect/authorize` (puerto incluido; si no, `400` sin redirección), y `127.0.0.1` y `localhost` no son intercambiables. Un access token de un cliente de terceros sin el scope `dc.api` no sirve en la API (`401`).

- **Retirar scopes** (decisión local): un `PATCH` que reduce `allowedScopes` revoca las Sesiones activas del cliente que tengan algún scope retirado (`identity.session.revoked`, motivo `client_scopes_reduced`), y `/connect/token` responde `invalid_grant` si el token guardado tiene un scope ya no permitido. Reducir solo `redirectUris` no revoca nada. Un `PATCH` que pierde una carrera con otra escritura del cliente responde `409 concurrent_update`. Un cliente deshabilitado sigue admitiendo `PATCH`; no recupera el acceso.
- **Deshabilitar** es definitivo y repetirlo responde `204`; al repetirlo se completa lo que una interrupción dejara pendiente (revocar y auditar las Sesiones que sigan activas y, si faltaba, `identity.oauth_client.disabled`) sin duplicar la auditoría.

E8 amplía esta tabla con los clientes confidenciales y la rotación de su secreto ([§15.9](#159-clientes-oauth-confidenciales-q118), Q118).

MCP: E1 no expone tools. `manage_user`, `set_acl`, `issue_token` y `configure_replication` (ADR-0009) se especifican en E8 y, por [Q26](../research/05-preguntas-resueltas.md#q26), solo se ejecutan tras una aprobación humana fuera de banda (Approvals), nunca directamente con un Token ni con una Sesión `OAuthClient`. La discrepancia con el catálogo de ADR-0009 la resuelve [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), que lo complementa sin editarlo.

## 11. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio | Política de contraseñas (tabla de casos: longitud en puntos de código tras NFKC, espacios y Unicode, lista común, nombre de usuario), bloqueo (umbral, duración, reinicio), transiciones de estado del usuario, reglas de gestión por rol (tabla de verdad rol actor × rol objetivo × operación), restricciones de Token, caducidad y consumo de Invitaciones y Códigos | `tests/Unit` |
| Aplicación | Cada caso de uso con fakes de puertos: camino feliz, cada código de error, permiso denegado y auditoría emitida | `tests/Unit` |
| Contrato | Suite abstracta de `IIdentityProvider` heredada por el adaptador OpenIddict (issue 0034) | `tests/Contracts` |
| Integración | Repositorios EF Core y migraciones con PostgreSQL (Testcontainers); flujos HTTP completos con `WebApplicationFactory` + PostgreSQL: setup, login con PKCE, refresh, reutilización, vinculación y revinculación, Tokens, desactivación | `tests/Integration` |
| Arquitectura | `Identity.Domain` sin dependencias de EF Core, ASP.NET Core ni OpenIddict; el adaptador OpenIddict solo referencia `Identity.Application`/`Contracts`; Identity solo usa `Audit.Contracts` del módulo Audit | `tests/Architecture.Tests` |
| E2E | PWA: primer arranque, login y logout, Invitación, cambio de contraseña, administración de usuarios, vinculación (código mostrado), Tokens (secreto mostrado una vez), clientes OAuth, redirección a login sin sesión | `tests/E2E` (Playwright, base de 0014) |
| Seguridad | Enumeración, límite de peticiones, PKCE obligatorio, `redirect_uri` exacta, reutilización de refresh, secretos fuera de los logs, cookies y cabeceras | `tests/Integration` (issue 0039) |

## 12. Ampliaciones de E5

> **Ampliado por E5** (issues [0151](../../issues/05-pwa/0151-avisar-de-un-restablecimiento-de-contrasena-hecho-por-un-admin.md), [0172](../../issues/05-pwa/0172-mostrar-el-aviso-de-restablecimiento-y-la-actividad-de-seguridad.md) y [0141](../../issues/05-pwa/0141-servir-el-contenido-de-usuario-de-forma-segura-con-tickets-de-descarga.md)). Las pantallas de E1 (0035–0038) se construyen con Tailwind CSS y el Angular CDK ([ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)); su alcance no cambia.

### 12.1 Aviso de restablecimiento por un admin (Q62)

Decisión del usuario (2026-11-07): tras el primer inicio de sesión después de un restablecimiento hecho por un admin, la PWA avisa con **quién y cuándo** hasta que el usuario lo marca como leído; también aparece en «Mi cuenta», en la actividad reciente de seguridad.

```
PasswordResetNotice(Id, UserId, InvitationId, IssuedByUserId?, IssuedAt, AcceptedAt,
                    AcknowledgedAt?, AcknowledgedSessionId?)
     -- IssuedByUserId null: restablecimiento por el comando de recuperación fuera de banda (0040)
     -- índice (UserId, AcknowledgedAt)
```

- Se crea en la **misma transacción** que `AcceptInvitation` cuando la Invitación es de propósito `PasswordReset` y la generó otro usuario (un `admin` o un `superadmin`) o el comando de recuperación. Si el propio usuario se generó el enlace (un superadmin sobre sí mismo), no se crea **(decisión local)**.
- `GET /api/me/security-notices` (Sesión `Pwa`): `200 [{id, kind: "password_reset_by_admin", issuedBy?: {id, userName, displayName}, issuedAt, acceptedAt}]` con los avisos sin leer. La PWA lo consulta tras cada inicio de sesión y muestra un diálogo que no se cierra sin marcarlo como leído.
- `POST /api/me/security-notices/{id}/acknowledge` (Sesión `Pwa`, idempotente): fija `AcknowledgedAt` y la Sesión; audita `identity.security_notice.acknowledged`. Un aviso de otro usuario → `404 notice_not_found`.
- `GET /api/me/security-activity` (Sesión `Pwa`): `200 {passwordChangedAt?, resets: [{issuedBy?, issuedAt, acceptedAt, acknowledgedAt?}]}` con los restablecimientos de los últimos 365 días (como mucho 20) **(propuesta local)**, leídos o no. No se pueden borrar.
- Un Token o una Sesión `OAuthClient` → `403 interactive_session_required`; una Sesión `Device` → `403 session_kind_not_allowed` (regla D2).
- `issuedBy` se resuelve aunque ese admin esté desactivado (su fila se conserva, Q42).
- **Límite conocido** (riesgo de Q62 aceptado): si el admin usa él mismo el enlace y entra como el usuario, el primer inicio de sesión es el suyo y puede marcar el aviso como leído. El restablecimiento sigue en la actividad de seguridad del usuario y en la auditoría (`identity.password.reset_issued`, `identity.security_notice.acknowledged` con la dirección de origen), y el usuario legítimo descubre que su contraseña ya no vale.

### 12.2 Consulta de Sesión activa

`IIdentityQueries.IsSessionActiveAsync(Guid sessionId)` (aditivo): `true` si la Sesión existe, no está revocada y su usuario está `Active`. La usan los tickets de descarga de Storage en cada petición ([storage.md §12.4](storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)). Lectura sin bloqueos.

### 12.3 Auditoría de E5

| Acción | Cuándo | Principal |
|---|---|---|
| `identity.security_notice.acknowledged` | El usuario marca como leído un aviso de restablecimiento | Usuario |

## 13. Ampliaciones de E6

> **Ampliado por E6** (2026-11-09; issue [0182](../../issues/06-agente-pc/0182-desvincular-el-dispositivo-desde-el-agente.md)). El agente PC ([agente-pc.md](agente-pc.md)) vincula, refresca y revincula con los flujos de §6.5 y §6.6 sin cambios; descarta la respuesta de un refresh cancelado por timeout y reintenta con el mismo refresh dentro de la gracia de 10 s ([agente-pc.md §7.2](agente-pc.md#72-refresco-rotatorio-gracia-y-persistencia-atómica)). Solo se añade la desvinculación desde el propio agente.

### 13.1 Desvincular desde el agente

Decisión del usuario: el CLI tiene `unlink`. Hasta E5, una Sesión `Device` solo podía revocar su propia Sesión (`POST /connect/revoke`), lo que dejaba el `Device` `Active` con una credencial muerta (el caso de Q69). Propuesta aplicada y confirmada por el usuario el 2026-11-09 ([Q101](../research/05-preguntas-resueltas.md#q101), resuelta):

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `POST /api/devices/me/unlink` | `{revoke: false \| true}` | `204` | `403 device_session_required`, `409 device_not_active` |

- Solo con **Sesión `Device`** (política `DeviceSession`, 0108): actúa sobre **su** `Device` (el del claim `dc_device`), nunca sobre otro; un Token o una Sesión `Pwa` u `OAuthClient` reciben `403 device_session_required`.
- `revoke: false` (por defecto) → caso de uso `ReleaseOwnDeviceCredential`: `CredentialId` pasa a null con una actualización condicional (`WHERE Id = @device AND CredentialId = @session AND RevokedAt IS NULL`, como Q64) y, solo si afecta a una fila, se revoca la Sesión actual. El `Device` queda en `RelinkRequired` y se puede **revincular sobre el mismo `Device`** (Q34) con su `DeviceRoot`, sus Jobs y su historial. Si no afecta a ninguna fila, `409 device_not_active`. Sin evento: Backup cierra sus Ejecuciones como en cualquier `relink_required` (backup.md §6.11).
- `revoke: true` → `RevokeDevice` con el principal del Dispositivo: `RevokedAt`, `RevokedByUserId = null` (lo revocó el propio Dispositivo; la auditoría lo dice), Sesión revocada, código de revinculación vigente invalidado y `DeviceRevoked` publicado (Backup cancela sus Ejecuciones). Para volver hace falta un `Device` nuevo.
- Auditoría `identity.device.unlinked` con `Details.revoke` y principal el Dispositivo.
- **Respuesta perdida** (revisión del PR #14, N6): el agente no reintenta a ciegas; si repite la llamada y recibe `401` (su Sesión ya está revocada) o `409 device_not_active`, lo trata como éxito. El servidor no tiene que hacer nada especial: la segunda llamada falla así de forma natural.
- **Riesgo aceptado**: una credencial de Dispositivo robada puede desvincularlo o revocarlo. Es una denegación de servicio sobre ese Dispositivo, menor que lo que ya puede hacer con su `DeviceRoot` (escribir y enviar a la papelera), y el propietario lo ve en la PWA y en la auditoría.

### 13.2 Auditoría de E6

| Acción | Cuándo | Principal |
|---|---|---|
| `identity.device.unlinked` | El agente desvincula su Dispositivo (`Details.revoke`) | Dispositivo |

## 14. Ampliaciones de E7

> **Ampliado por E7** (2026-11-10; issues [0222](../../issues/07-app-android/0222-registrar-el-cliente-oauth-de-la-app-android.md) y [0223](../../issues/07-app-android/0223-admitir-cors-para-el-origen-de-la-app-android.md)). La app Android ([app-android.md](app-android.md)) vincula, refresca, revincula y desvincula su Dispositivo con los flujos de §6.5, §6.6 y §13 sin cambios (grant de vinculación con `client_id=devicecloud-agent` y `platform=android`). Lo nuevo es que la PWA empaquetada en el APK inicia sesión como un cliente de primera parte propio, en un WebView aislado de la app ([ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md), decisión del usuario U1 del 2026-11-10), y llama a la API desde otro origen (aceptado por el usuario en [Q106](../research/05-preguntas-resueltas.md#q106), resuelta el 2026-11-10, [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md)); además, la respuesta de la vinculación dice de qué cuenta es el Dispositivo (§14.3).

### 14.1 Cliente OAuth `devicecloud-android`

- Tercer cliente de **primera parte** sembrado al arrancar, como `devicecloud-pwa` y `devicecloud-agent` (§6.8: no se modifica desde la API): **público**, sin secreto, `authorization_code` + `refresh_token`, PKCE `S256` obligatorio, `redirect_uri` exacta **`https://app.devicecloud.invalid/oauth/callback`** (ADR-0034: dominio reservado por RFC 2606 que nunca resuelve; la app la captura en su WebView antes de cargarla), mismos *scopes* que la PWA (`openid profile offline_access dc.api`), sin consentimiento.
- Crea **Sesiones `Pwa`** (es la misma PWA en otro contenedor): `dc_kind = pwa`, `PwaRefreshLifetime`, `RefreshReuseLeeway` = 0 s, control total del superadmin y acciones sensibles como cualquier Sesión `Pwa` (ADR-0025). La lista «Sesiones» de la cuenta muestra el cliente («App Android») para distinguirlas **(decisión local)**.
- El flujo es el de §6.4 dentro de la `AuthActivity` de la app (WebView sin puente, en su propio proceso y con su propio almacén de cookies): `/connect/authorize` redirige a la ruta `/login` de la PWA que sirve el propio servidor, la cookie `__Host-dc.auth` vive en el origen del servidor **solo en ese WebView** y, al terminar, el servidor redirige a la `redirect_uri`, que la app captura sin cargarla. Bloqueo, política de contraseñas y auditoría (`identity.login.*`) no cambian.
- **Errores (N13)**: una petición de autorización de `devicecloud-android` con una `redirect_uri` distinta de la registrada, sin `code_challenge` o con un método distinto de `S256` responde **siempre** `400` con el error OAuth `invalid_request` y sin redirigir (el servidor no redirige a una URI no registrada). Intentar modificar o deshabilitar un cliente de primera parte por la API de clientes OAuth responde **siempre** `409 client_is_first_party`, el mismo código que el resto de la API de clientes OAuth (§10.7; unificado en la auditoría de coherencia del 2026-11-24, I7).
- **Riesgo**: ninguna otra app puede recibir el código, porque no hay esquema ni enlace que Android despache. El WebView embebido se aparta de RFC 8252; ADR-0034 explica por qué se acepta en un cliente de primera parte.

### 14.2 CORS para el origen de la app

- La PWA del APK se sirve desde `https://localhost` y llama a la API del servidor vinculado. El Host admite CORS **solo** para los orígenes de `Network:Cors:AppOrigins` (por defecto `["https://localhost"]`; vacío lo desactiva) **(decisión local)**.
- **Solo** en las rutas que se autentican con `Authorization` o que no necesitan credencial: `/api/*` (salvo las de la cookie de autorización: `/api/auth/login` y `/api/auth/consent`), `/connect/token`, `/connect/revoke`, `/connect/userinfo`, `/.well-known/*`, `/uploads` (tus de la subida interactiva) y, solo `GET` y `HEAD`, **`/api/content/*`** (tickets de contenido: la PWA del APK carga imágenes, vídeo y audio con `crossorigin="anonymous"`, revisión del PR #16, N2; su `Cross-Origin-Resource-Policy` no cambia, porque una petición CORS con `Access-Control-Allow-Origin` no la necesita). **Nunca** en `/connect/authorize` ni en las rutas que usan la cookie `__Host-dc.auth`.
- `Access-Control-Allow-Credentials` **no** se envía (la API no usa cookies, [pwa.md §2.4](pwa.md#24-autenticación-y-llamadas-a-la-api)); métodos `GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS`; cabeceras permitidas `Authorization`, `Content-Type`, `If-Match`, `If-None-Match` y las de tus (`Tus-Resumable`, `Upload-Length`, `Upload-Offset`, `Upload-Metadata`, `Upload-Defer-Length`); cabeceras permitidas también `Range`; cabeceras expuestas `ETag`, `Location`, `Retry-After`, `Content-Range`, `Accept-Ranges`, `Content-Length`, `Upload-Offset`, `Upload-Length`, `Upload-Expires`, `Tus-Resumable`, `Tus-Version`, `Tus-Extension`, `Tus-Max-Size`, `DeviceCloud-Upload-Result`, `Upload-Error`, `Date`; `Access-Control-Max-Age` 600 s.
- Un origen que no está en la lista no recibe cabeceras CORS (el navegador bloquea la respuesta). Por qué no añade riesgo: sin cookies, una página de otro origen solo puede llamar a la API con un *bearer* que ya tenga; y una app nativa del móvil no está limitada por CORS.
- Un error no controlado en una petición con un origen de la app se contesta dentro de CORS (Problem Details sin `code`, con el estado 500 o el de la petición mal formada, sin el mensaje de la excepción), porque Kestrel pierde las cabeceras CORS cuando la aplicación lanza y la app lo confundiría con falta de red.
- El límite de peticiones y el resto de cabeceras de seguridad (§9) no cambian; las respuestas a la *preflight* no cuentan en los límites de la API.

### 14.3 Cuenta dueña en la respuesta de la vinculación

Revisión del PR #16 (N11) **(decisión local; cambio aditivo)**: la app confirma, **tras** canjear el código, para qué cuenta va a hacer copias ([app-android.md §8.1](app-android.md#81-vinculación-automática)). La respuesta de `/connect/token` con el grant de vinculación (y con el de revinculación) gana dos parámetros opcionales: `dc_owner_user_name` y `dc_owner_display_name` del usuario dueño del Dispositivo. El caso de uso del canje los devuelve con su decisión (`GrantDecision.Granted.Owner`): no se lee nada con el código ya consumido. Un agente que no los conoce los ignora (el agente PC no cambia). No dan nada que la credencial no dé ya: son los datos del propio usuario del Dispositivo. Si el usuario los rechaza en la app, la app revoca el Dispositivo con `POST /api/devices/me/unlink {revoke: true}` (§13).

### 14.4 Auditoría de E7

Sin acciones nuevas: el inicio de sesión desde la app se audita como cualquier `identity.login.*`, con el cliente en `Details.client`; la vinculación desde la app, como `identity.device.linked` con `platform: android`.

## 15. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issues [0259](../../issues/08-mcp/0259-modelar-la-concesion-de-cliente-y-cargar-su-alcance-en-la-sesion.md)–[0263](../../issues/08-mcp/0263-gestionar-las-conexiones-de-ia-del-usuario.md) y [0301](../../issues/08-mcp/0301-elegir-la-aprobacion-fuera-de-banda-al-emitir-tokens-de-ia-en-la-pwa.md); revisión del PR #18 con las decisiones del usuario U1, U3 y U6). Decisión del usuario sobre [Q25](../research/05-preguntas-resueltas.md#q25): el usuario elige en el consentimiento las carpetas y las acciones que concede a un cliente OAuth, como al emitir un Token de IA. Registrada en [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md). El adaptador MCP está en [mcp.md](mcp.md). **A revisar con S2**: el registro de clientes (0032 sigue condicionado a 0003 y 0004) y que los clientes MCP reales envían `resource`. Las resoluciones del usuario del 2026-11-11 añaden los clientes OAuth **confidenciales** ([Q118](../research/05-preguntas-resueltas.md#q118), §15.9, issues [0308](../../issues/08-mcp/0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md) y [0309](../../issues/08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md)) y la **reautenticación** para aprobar operaciones sensibles ([Q117](../research/05-preguntas-resueltas.md#q117), §15.10, [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md), issues [0303](../../issues/08-mcp/0303-emitir-y-consumir-pruebas-de-reautenticacion-con-la-contrasena.md) y [0311](../../issues/08-mcp/0311-purgar-las-pruebas-de-reautenticacion-y-limitar-su-emision.md)); la rotación del secreto de los confidenciales es [0310](../../issues/08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md).

### 15.1 Concesión de cliente (Q25)

```
ClientGrant(Id, UserId, ClientId, ScopeNodeIds uuid[], ScopeActions text[], GrantedScopes text[],
            RequireOutOfBandApproval bool,
            CreatedAt, UpdatedAt, LastUsedAt?, RevokedAt?, RevokedByUserId?, RevocationAuditedAt?, Version int)
     -- RevocationAuditedAt: la revocación ya se auditó y publicó; sin él, el reintento los repone (0259)
     -- GrantedScopes: scopes OAuth consentidos; pedir cualquier otro exige consentir de nuevo (N2)
     -- RequireOutOfBandApproval: «exigir aprobación fuera de banda» (U3); se elige en el consentimiento, false por defecto
     -- como mucho una vigente (RevokedAt null) por (UserId, ClientId): índice único parcial
     -- ScopeNodeIds no vacío; ScopeActions no vacío, del catálogo de ADR-0007, sin share, admin ni token.issue
     -- Version: concurrencia optimista (If-Match en §15.5)
```

- Reglas: las mismas que un Token de IA ([§2.3](#23-reglas-de-dominio) y [Q24](../research/05-preguntas-resueltas.md#q24)): cada Nodo existe y está activo (`invalid_scope`) y el usuario tiene `token.issue` sobre él (`node_action_denied`), con `ITokenScopeValidator` (0088); sin caducidad propia: la limita la Sesión (`PwaRefreshLifetime`, deslizante) **(decisión local)**. Como mucho `Identity:ClientGrantMaxNodes` (50, **propuesta local**) Nodos.
- **Toda Sesión `OAuthClient` de un cliente de terceros va ligada a una concesión vigente** (claim `dc_grant` y propiedad de la autorización de OpenIddict). Se aplica también a los clientes que solo piden `dc.api`: toda conexión OAuth de terceros elige su alcance en el consentimiento (**decisión del usuario U6, 2026-11-11**, revisión del PR #18; resuelve [Q115](../research/05-preguntas-resueltas.md#q115)).
- **Migración**: al desplegar E8, una migración revoca las Sesiones `OAuthClient` de clientes de terceros que no tengan concesión (las de E1); sus refresh tokens fallan con `invalid_grant` y el cliente vuelve a pedir consentimiento, ya con la selección de alcance. Se audita `identity.session.revoked` agregado con `Details.reason = grant_migration` (0259).
- **Vuelta atrás**: volver al binario anterior exige revocar antes las Sesiones `OAuthClient`, porque ese binario ignora `dc_grant` y las dejaría sin límite.
- Puerto nuevo `IClientGrantRepository` (`GetActiveAsync(userId, clientId)`, `GetAsync(id)`, `ListActiveByUserAsync`, `ListActiveByClientAsync`, `AddAsync`, `UpdateIfVersionAsync`, `RevokeAsync`, `MarkRevocationAuditedAsync`, `TouchLastUsedAsync`), en el esquema `identity` (tabla `client_grants`). La desactivación de un usuario revoca sus concesiones dentro de la transacción de §6.9; deshabilitar un cliente las revoca una a una (0259).
- `ValidateSessionAsync` (tabla de [§6.5](#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización)) añade a la fila `OAuthClient`: **concesión vigente** con el id de `dc_grant`, del mismo usuario y cliente. Si no, la Sesión se revoca (`400 invalid_grant` al refrescar, `401` en la API). Devuelve el alcance actual junto al `SessionSubject` (`SessionGrant`: id, alcance y aprobación fuera de banda); `SessionSubject.GrantId` lleva el `dc_grant` recibido. `LastUsedAt` de la concesión se actualiza como mucho una vez por minuto.
- **Revocar** una concesión revoca las Sesiones que llevan su id (`dc_grant`), no todas las del par usuario y cliente: volver a conceder no deja vivas las viejas ni cierra la nueva. **Cambiar** su alcance no revoca nada: se aplica en la petición siguiente, porque el alcance se lee de la base de datos.
- Desactivar el usuario (§6.9) revoca sus concesiones; deshabilitar el cliente (§6.8) revoca las de ese cliente.

### 15.2 Consentimiento con selección de alcance

Cambia el consentimiento de E1 (0032, 0038) para los clientes de terceros (los de primera parte no piden consentimiento):
1. `/connect/authorize` de un cliente de terceros redirige a `/consent` de la PWA con un `requestId` (como en E1).
2. `GET /api/auth/consent/{requestId}` (cookie `__Host-dc.auth`) **(nuevo)**: `200 {client: {clientId, displayName, redirectHost, registeredBy?: {userName, displayName}, registeredAt}, scopes: [...], user: {id, userName}, resource?, existingGrant?: {scopeNodeIds, scopeActions, version, requireOutOfBandApproval, nodes: [{id, name, path} | {id, missing: true}]}}`. `404 consent_request_invalid` si no existe, caducó, ya se respondió (aprobado o denegado) o es de otro usuario. `redirectHost` es el dominio en ASCII (*punycode*) con el puerto cuando no es el del esquema. `user` es el de la cookie de login. `path` usa el formato y el recorte de las migas (un tramo no legible es `…`); un Nodo borrado o que el usuario ya no puede ver sale sin nombre, con `missing: true`. `registeredBy` es opcional: el servidor lo omite cuando no se conoce (clientes registrados antes de guardarse quién lo hizo).
3. El usuario elige carpetas (con el selector de carpetas de la PWA, que solo ofrece las que tienen `token.issue`), acciones y si exige aprobación fuera de banda. `POST /api/auth/consent` gana `{requestId, approve, scopeNodeIds[], scopeActions[], requireOutOfBandApproval?, ifMatch?}` (`requireOutOfBandApproval` es `false` si no llega; U3):
   - `approve = false` → `access_denied`, como en E1.
   - `approve = true` sin alcance → `400 grant_scope_required`; con acciones sensibles → `400 forbidden_scope_action`; Nodo inexistente o sin `read` → `404 node_not_found` (Q90); Nodo legible pero en la papelera → `400 invalid_scope`; sin `token.issue` → `403 node_action_denied`. Los errores de una carpeta llevan `nodeId`; más de `ClientGrantMaxNodes` carpetas, un id mal formado o una acción desconocida → `400 invalid_scope` sin `nodeId`. Un intento rechazado no emite código y el `requestId` sigue sirviendo para corregir; respondido con éxito (aprobar o denegar) no vale otra vez.
   - Crea la concesión o actualiza la vigente (con una concesión vigente `ifMatch` es obligatorio y lleva su versión; `412 grant_version_mismatch` si falta, si cambió o si ya no existe la concesión; al actualizar, `requireOutOfBandApproval` ausente conserva el valor que había), y emite el código con `dc_grant`. Sin concesión vigente que cubra los scopes pedidos, `/connect/authorize` nunca emite un código: vuelve a pedir consentimiento (con `prompt=none`, `consent_required`). Tras guardar la concesión se vuelve a comprobar que el cliente y el usuario siguen activos; si no, la concesión se revoca y se responde `consent_request_invalid` sin emitir código. La auditoría de la concesión lleva `grantedScopes` y, al actualizar, `previousGrantedScopes`.
4. **Recordado**: si el usuario ya tiene una concesión vigente con ese cliente y los scopes pedidos son un subconjunto de sus `GrantedScopes`, `/connect/authorize` emite el código sin mostrar el consentimiento **(decisión local, la de E1)**. Solo se recuerda con `redirect_uri` `https`: con loopback `http` se pregunta siempre, con la concesión vigente como punto de partida (Q150). Cualquier scope que no esté en `GrantedScopes` exige consentir de nuevo, y al aprobar se guarda la unión (N2). Revocar la concesión obliga a consentir otra vez.
5. **Claridad** (consentimiento engañoso): el nombre del cliente se sanea como los nombres de MCP ([mcp.md §5.5](mcp.md#55-textos-de-confirmación-y-resúmenes)) y se muestra junto al `client_id`, al **dominio** de la `redirect_uri` y a quién lo registró y cuándo; el alcance se lista por carpeta con su ruta completa y por acción en lenguaje claro; y siempre aparece el aviso de que el cliente no podrá compartir, administrar, emitir Tokens, gestionar usuarios ni Jobs sin una aprobación aparte en la PWA. Lo hace la pantalla (0293).
6. Se audita `identity.client_grant.created` o `identity.client_grant.updated` con el alcance antes y después, y `identity.consent.denied` al denegar.

### 15.3 Scope `dc.mcp`, indicadores de recurso y audiencias

- Scope nuevo **`dc.mcp`**: acceso al recurso MCP. Se puede incluir en `allowedScopes` de un cliente de terceros (0032). Los clientes de primera parte no lo tienen.
- **Recurso MCP**: `{PublicUrl}/mcp` para cada entrada de `PublicUrls`. Con `dc.mcp`, el parámetro `resource` (RFC 8707) es obligatorio en `/connect/authorize` y en `/connect/token` y tiene que ser uno de esos URIs (si no, `invalid_target`); el access token lleva ese URI en `aud` (`SetResources` de OpenIddict). Sin `dc.mcp`, un `resource` de MCP también es `invalid_target`.
- Un cliente de terceros no puede tener `dc.mcp` y `dc.api` a la vez en `allowedScopes`: registrarlo o editarlo así responde `400 invalid_scope` (0032, 0261); por tanto tampoco puede pedirlos juntos (`invalid_scope`) (**decisión del usuario U1, 2026-11-11**).
- **API REST** (incluido `/connect/userinfo`; el rechazo no cierra la Sesión): rechaza (`401`) los access tokens con `dc.mcp` o cuya `aud` contiene un recurso MCP. `/mcp` rechaza los que no lo contienen ([mcp.md §3.1](mcp.md#31-credenciales-admitidas)).
- **Tokens de IA solo en `/mcp`** (**decisión del usuario U1, 2026-11-11**, revisión del PR #18; resuelve [Q112](../research/05-preguntas-resueltas.md#q112)). El *policy scheme* de §6.1 cambia: el manejador de Tokens opacos de `DeviceCloud.Api` solo acepta `dc_ak_…`; un bearer `dc_ai_…` en cualquier ruta de `/api/*` responde `401 invalid_token` con `WWW-Authenticate: Bearer error="invalid_token"`, `code = token_kind_not_allowed` en el cuerpo y auditoría `identity.access.denied` agregada con `reason = token_kind_not_allowed`. `/mcp` hace lo simétrico con `dc_ak_…`. **Cambia el contrato de E1** (0030: el escenario «usar el token» con `GET /api/me` y un Token `ai` pasa a responder `401`; nota de cambio en el issue). Una IA que necesite la API REST usa una API key o un cliente OAuth con `dc.api`.
  - **Implementado en 0261.** El recurso MCP se señala con el metadato de endpoint `McpResourceEndpoint` (`Identity.Contracts`); todo lo que no lo lleve, o no resuelva a ningún endpoint, rechaza el Token `ai` por defecto. `ValidateToken.ExecuteAsync(bearer, acceptsAiTokens, sourceAddress)` devuelve `TokenValidation(Principal, ErrorCode)`: el Token se valida primero (inexistente, revocado, caducado o de un propietario no activo siguen dando `invalid_token`) y solo uno válido recibe `token_kind_not_allowed`, sin escribir `lastUsedAt`; se audita `identity.access.denied` agregado con `reason = token_kind_not_allowed` y `operation = api.request`. `OpaqueTokenAuthentication.UseTokenKindRestriction()` lo aplica a todas las rutas, también las anónimas y las que responden `401` sin pasar por el esquema de Tokens.
  - **Para 0265.** `/mcp` añade `.WithMetadata(new McpResourceEndpoint())`. `ValidateSessionOnAccessToken` (`Adapters.Identity.OpenIddict`), que hoy rechaza todo access token con audiencia MCP, debe usar el mismo metadato: aceptarlo solo en los endpoints marcados y exigir allí `dc.mcp`. Hasta entonces ninguna ruta admite access tokens MCP.
- Metadatos del servidor de autorización: `scopes_supported` añade `dc.mcp`; se anuncia el soporte de `resource`.
- El canje por `refresh_token` conserva el recurso de la autorización original; pedir otro recurso al refrescar es `invalid_target`.
- **Implementado en 0261** (alcance, recurso, audiencia y metadatos): la comparación es exacta con `{PublicUrl}/mcp` (solo se normalizan las mayúsculas del esquema y del host y el puerto por defecto; sin barra final, query, fragmento ni credenciales) y una petición admite un único `resource`. El endpoint de token compara él mismo el `resource` (al canjear el código es obligatorio; al refrescar, ausente conserva el autorizado) y un rechazo no consume el código ni el refresh token. `dc.mcp` junto a `dc.api`, o pedido por un cliente de primera parte, es `invalid_scope` antes que la comprobación de permisos del cliente. La validación de recursos propia de OpenIddict está desactivada. Los metadatos no tienen un campo estándar para anunciar `resource`: no se añade ninguno. `token_endpoint_auth_methods_supported` añade `none` y ya no anuncia `private_key_jwt`. Cambiar entre dos `PublicUrls` con los mismos scopes no vuelve a pedir consentimiento. `GET /api/auth/consent/{id}` devuelve `resource` (§15.2).

### 15.4 Principal de una credencial de IA

- **«Exigir aprobación fuera de banda»** (**decisión del usuario U3, 2026-11-11**): `Token` gana `RequireOutOfBandApproval` (aditivo). `POST /api/tokens` acepta `requireOutOfBandApproval`, que por defecto es **`true` para `kind = ai`** y no aplica a `api_key` (que no vale en `/mcp`); `PATCH /api/tokens/{id}` `{requireOutOfBandApproval}` (Sesión `Pwa` del propietario, `404 token_not_found` si es ajeno, auditado `identity.token.updated`) lo cambia. En una concesión se elige en el consentimiento (§15.2) y en las conexiones (§15.5).
- `CurrentPrincipal` gana, de forma aditiva, `ClientId?` (Sesiones `OAuthClient`), `GrantId?`, `RequireOutOfBandApproval` (de su Token o de su concesión) y `CredentialExpiresAt?` (el `ExpiresAt` de su Token; para una concesión, null: `issue_token` aplica entonces `ApiTokenMaxLifetime`, N3); y `TokenKind?` (`TokenCredentialKind`: `ApiKey` \| `Ai`, solo con `Type = Token`; con él Approvals distingue un Token `ai` de un `api_key`); `Scope` (`TokenScope`) pasa a rellenarse también para las Sesiones `OAuthClient` con el alcance de la concesión. Una Sesión `OAuthClient` de terceros sin concesión no llega a construirse (`401`).
- `IIdentityQueries.GetAiCredentialPrincipalAsync(AiCredentialRef credential)` (aditivo; `AiCredentialRef` = `Token(TokenId)` o `ClientGrant(GrantId)`): devuelve el `CurrentPrincipal` **actual** de esa credencial si sigue vigente (Token no revocado ni caducado, de tipo `Ai`; concesión vigente; dueño `Active`), o `null`. Una concesión está vigente si no está revocada y su cliente existe, no está deshabilitado y conserva `dc.mcp`: una deshabilitación cortada a medias no deja aprobar sus solicitudes. Lo usa Approvals para revalidar al aprobar ([approvals.md §6.2](approvals.md#62-aprobar)). Para una concesión, el principal es el de su usuario con `SessionKind = OAuthClient` y sin `SessionId` **(decisión local)**.
- **«Exigir aprobación fuera de banda» sobre REST** (Q160, opción a). En REST no hay solicitud que una persona pueda aprobar: una Sesión `OAuthClient` con `RequireOutOfBandApproval` recibe `403 out_of_band_approval_required` (`IdentityErrorCodes`) y no se ejecuta nada. Regla única (`OutOfBandApprovalRule`, `DeviceCloud.Api`) en `DELETE /api/nodes/{id}`, `DELETE /api/trash/{nodeId}`, `POST /api/spaces/{id}/trash/empty` y `DELETE /api/nodes/{id}/versions/{versionId}`; lo que el cliente no puede leer sigue siendo `404 node_not_found` (o `space_not_found`). `PATCH /api/nodes/{id}` (cuando el movimiento pediría `confirm`, se envíe o no) y `POST /api/nodes/{id}/versions/{versionId}/restore` (cuando la restauración perdería alguna Versión) responden lo mismo; sin pérdida no cambian. Sesiones `Pwa`/`Device`, Tokens y clientes sin la opción no se ven afectados, y el cambio de la opción se aplica en la siguiente petición. No necesitan la regla `DELETE /api/spaces/{id}` y las ACL (exigen Sesión interactiva) ni los ajustes de versionado (exigen `admin`, que ninguna concesión incluye). Un test recorre las rutas `DELETE` y falla si aparece una sin la regla ni excepción declarada.
- Eventos nuevos (`DeviceCloud.Identity.Contracts`): `ClientGrantRevoked(GrantId, UserId, ClientId)` y `OAuthClientDisabled(ClientId)`, que consume Approvals; `TokenRevoked` ya existe (consumidor previsto: E8).

### 15.5 Conexiones de IA

Solo **Sesión `Pwa`** (`403 interactive_session_required` para Tokens y `OAuthClient`; `403 session_kind_not_allowed` para `Device`, regla D2):

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `GET /api/me/connections` | - | `200 [{grantId, client: {clientId, displayName, redirectHost}, scopeNodeIds, scopeActions, nodes: [{id, name, path}], requireOutOfBandApproval, createdAt, updatedAt, lastUsedAt, activeSessions, version}]` | - |
| `PUT /api/me/connections/{grantId}` | `If-Match`, `{scopeNodeIds[], scopeActions[], requireOutOfBandApproval}` | `200 {version}` | los de §15.2 paso 3, `404 grant_not_found`, `412 grant_version_mismatch`, `428 grant_version_required` |
| `DELETE /api/me/connections/{grantId}` | - | `204` (revoca la concesión y sus Sesiones) | `404 grant_not_found` |

- Una concesión de otro usuario → `404 grant_not_found` (también para admin y superadmin) **(decisión local: las conexiones son del usuario; el superadmin corta un cliente deshabilitándolo)**.
- Las rutas de `nodes` se recortan como las migas ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)); un Nodo que ya no existe aparece como `{id, missing: true}`.
- `lastUsedAt` se omite si la conexión aún no se ha usado; `redirectHost` sale de la primera URI de redirección registrada del cliente.
- El `PUT` aplica la validación del consentimiento (§15.2) sin tocar los scopes OAuth concedidos; si omite `requireOutOfBandApproval`, se conserva el que había. Una concesión revocada responde `404 grant_not_found` y no se recrea.
- El `DELETE` revoca con el motivo `user_revoked`; repetido, responde `404 grant_not_found` y, si la revocación anterior quedó sin auditar, la completa.
- La lista de Tokens de E1 (`GET /api/tokens`) no cambia: los Tokens de IA se gestionan allí.

### 15.6 Auditoría de E8

| Acción | Cuándo | Principal |
|---|---|---|
| `identity.client_grant.created` / `identity.client_grant.updated` | Consentimiento o edición (`Details`: cliente, alcance antes y después) | Usuario |
| `identity.client_grant.revoked` | Revocación por el usuario, por desactivación o por deshabilitar el cliente (`Details.reason`) | Usuario / admin / Sistema |
| `identity.consent.denied` | El usuario deniega un consentimiento | Usuario |
| `identity.token.updated` | El propietario cambia `requireOutOfBandApproval` de un Token (U3) | Usuario |
| `identity.oauth_client.registered` (ampliada) | Alta de un cliente: `Details.clientType` (`public` \| `confidential`) (Q118) | Superadmin |
| `identity.oauth_client.secret_rotated` | Rotación del secreto de un cliente confidencial (Q118) | Superadmin |
| `identity.oauth_client.authentication_failed` | Un cliente confidencial no se autentica en `/connect/token` o `/connect/revoke` (agregado por cliente y dirección de origen) (Q118) | Anónimo (`Details.clientId`) |
| `identity.reauthentication.succeeded` / `identity.reauthentication.failed` | Reautenticación para aprobar (Q117); `Details`: `purpose`, `targetId` y, si falla, `reason` (`bad_password`, `locked`) | Usuario |
| `identity.reauthentication.proof_rejected` | Approvals presenta una prueba que no vale (agregado; `Details.reason`) (Q117) | Usuario |

### 15.7 Ajustes de E8

| Ajuste | Por defecto | Rango | Origen |
|---|---|---|---|
| `Identity:ClientGrantMaxNodes` | 50 | 1–500 | Propuesta local |
| `Identity:Reauthentication:ProofLifetime` | 5 min | 1–15 min | Propuesta local (Q117: «ventana corta») |

### 15.8 Cambios en issues de E1

- [0032](../../issues/01-identidad/0032-registrar-manualmente-clientes-oauth.md): el consentimiento crea una concesión con alcance (lo implementa 0260); `dc.mcp` entre los scopes permitidos (0261). Nota de cambio en el issue.
- [0038](../../issues/01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md): la pantalla `/consent` gana la selección de alcance (lo implementa 0293). Nota de cambio en el issue.
- [0030](../../issues/01-identidad/0030-emitir-y-validar-tokens-opacos-con-scopes.md): un Token de IA solo vale en `/mcp` y la API REST lo rechaza (U1, lo implementa 0261); los Tokens de IA ganan `RequireOutOfBandApproval` (U3, 0259). Nota de cambio en el issue.
- [0037](../../issues/01-identidad/0037-crear-las-pantallas-de-dispositivos-y-tokens.md): la emisión de Tokens de IA muestra la casilla «Exigir aprobación fuera de banda», marcada por defecto (lo implementa 0301).
- [0078](../../issues/03-autorizacion/0078-aplicar-los-limites-de-tokens-dispositivos-y-clientes-oauth.md) (E3): el filtro de alcance se aplica también a las Sesiones `OAuthClient` (lo implementa 0262). Nota de cambio en el issue.
- [0032](../../issues/01-identidad/0032-registrar-manualmente-clientes-oauth.md) y [0038](../../issues/01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md) otra vez (Q118, 2026-11-11): desaparece «sin clientes confidenciales»; los confidenciales los implementan 0308 (servidor) y 0309 (pantalla de alta con el secreto mostrado una vez), y la rotación del secreto, 0310. Nota de cambio en los dos issues; sus escenarios no cambian.

### 15.9 Clientes OAuth confidenciales (Q118)

Decisión del usuario (2026-11-11; resuelve [Q118](../research/05-preguntas-resueltas.md#q118)): el superadmin puede registrar clientes **confidenciales**, por ejemplo para el conector remoto de claude.ai, que pide introducir a mano un `client_id` y un secreto. Cambia la decisión local de E1 «sin clientes confidenciales» (§6.8, 0032). [ADR-0008](../adr/0008-identidad-puerto-openiddict.md) no restringe el tipo de cliente, así que no hace falta un ADR nuevo **(decisión del agente)**. Lo implementan [0308](../../issues/08-mcp/0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md) (alta y autenticación), [0309](../../issues/08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md) (pantalla de alta) y [0310](../../issues/08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md) (rotación, servidor y botón de la PWA; sale de 0308 en la revisión del PR #19, N11).
- **Mismo flujo que los públicos** (revisión del PR #19, N4): un confidencial solo tiene los *grants* `authorization_code` y `refresh_token` (permisos de OpenIddict), pasa por el **consentimiento con selección de alcance** (§15.2) y su Sesión `OAuthClient` va ligada a una **concesión**, exactamente como un público. Pedir `client_credentials` (o cualquier otro *grant*) responde `400 unauthorized_client`: un secreto nunca da acceso sin un usuario que consienta.

- **Alta**: `POST /api/admin/oauth-clients` gana `clientType` (`public` por defecto \| `confidential`). Con `confidential`, el servidor genera el secreto, lo devuelve **una sola vez** en `201 {clientId, clientSecret}` con `Cache-Control: no-store` y no lo vuelve a mostrar. Formato **(decisión local)**: `dc_cs_` seguido de 256 bits aleatorios (`RandomNumberGenerator`) en base64url, para que la limpieza de logs de 0011 y 0039 lo reconozca como los Tokens.
- **Solo como hash**: el adaptador lo entrega a OpenIddict como `ClientSecret` de una aplicación con `ClientType = confidential`; `OpenIddictApplicationManager` lo guarda derivado con PBKDF2 (sal aleatoria) y lo compara en tiempo constante (`ValidateClientSecretAsync`). Sin dependencias nuevas. El secreto nunca va a la auditoría, a los logs ni a la respuesta de `GET`.
- **Autenticación en `/connect/token` y `/connect/revoke`**: obligatoria para los confidenciales, con **`client_secret_basic`** o **`client_secret_post`** (OpenIddict admite los dos). No se ofrecen `client_secret_jwt` ni `private_key_jwt` (no hay claves de cliente registradas) **(decisión local)**. Los metadatos anuncian `token_endpoint_auth_methods_supported` = `none`, `client_secret_basic` y `client_secret_post`. Sin secreto o con un secreto incorrecto → `401 invalid_client` (error OAuth estándar), auditado `identity.oauth_client.authentication_failed` (agregado) y contado en el límite de peticiones de `/connect/token` por dirección (§8).
- **PKCE `S256` sigue siendo obligatorio** también para los confidenciales (`Requirements.Features.ProofKeyForCodeExchange` en cada cliente, además del requisito global de E1), como recomienda la especificación MCP 2026-07-28.
- **`redirect_uri`**: un cliente confidencial solo admite `https` (sin *loopback*): un cliente nativo no puede guardar un secreto **(decisión local)**. Si no, `400 invalid_redirect_uri` con `reason: "loopback_not_allowed_for_confidential"`. La regla se aplica al registrar **y al editar** (`PATCH` con `redirectUris`) (revisión del PR #19, N5).
- **El tipo no cambia**: `clientType` se fija al registrar; `PATCH` con `clientType` responde `400 client_type_immutable`. Para pasar de público a confidencial se registra otro cliente y se deshabilita el anterior **(decisión local)**.
- **Rotación sin solape** (propuesta del agente **aceptada por el usuario el 2026-11-11**, revisión del PR #19, D3; issue 0310): `POST /api/admin/oauth-clients/{clientId}/secret` genera un secreto nuevo, **sustituye el hash al momento** (el anterior deja de valer) y **revoca todas las Sesiones del cliente** (`RevokeSessionsAsync` con filtro por cliente); las concesiones (§15.1) se conservan, así que los usuarios vuelven a autorizar sin repetir el consentimiento. Responde `200 {clientSecret, rotatedAt}` con `no-store`. Por qué sin solape: OpenIddict guarda un solo secreto por cliente (`UpdateAsync(application, secret)`); un periodo de solape exigiría un segundo hash y sobrescribir la validación del gestor de OpenIddict, más código propio en una zona delicada, y en un servidor doméstico el superadmin que rota es el mismo que actualiza el secreto en el cliente. Si se rota porque el secreto se filtró, revocar las Sesiones corta también a quien lo tuviera.
- **Errores de la rotación**: `404 client_not_found`, `409 client_is_first_party`, `409 client_not_confidential`, `409 client_disabled`, `409 concurrent_update` (otra rotación o edición del cliente ganó la carrera); solo `superadmin` en Sesión `Pwa` (`403` y `identity.access.denied` para los demás).
- **Atomicidad y auditoría**: el hash nuevo, la fecha de rotación y la revocación de las Sesiones van en una sola transacción. Después se auditan `identity.oauth_client.secret_rotated` y un `identity.session.revoked` con `reason: client_secret_rotated` por Sesión.
- **Listado**: `GET /api/admin/oauth-clients` añade `clientType` y `secretRotatedAt?` (fecha del alta o de la última rotación, en las propiedades del cliente, como quién lo registró).
- Deshabilitar, el consentimiento con alcance (§15.2), las concesiones y la regla «nunca `dc.api` y `dc.mcp` juntos» (§15.3) no cambian.
- **A revisar con S2**: que el conector de claude.ai complete el flujo con un cliente confidencial, con `client_secret_basic` o `client_secret_post`, y envíe `resource` (0003, 0299).

| Método y ruta | Request | Respuesta | Errores |
|---|---|---|---|
| `POST /api/admin/oauth-clients` | `{displayName, redirectUris[], allowedScopes[], clientType?}` | `201 {clientId, clientSecret?}` (`clientSecret` solo con `confidential`, una vez) | Los de §10.7 y `400 invalid_redirect_uri` (`reason: loopback_not_allowed_for_confidential`) |
| `PATCH /api/admin/oauth-clients/{clientId}` | Igual que en §10.7 | `204` | Los de §10.7, `400 client_type_immutable` y `400 invalid_redirect_uri` (`reason: loopback_not_allowed_for_confidential`) |
| `POST /api/admin/oauth-clients/{clientId}/secret` | - | `200 {clientSecret, rotatedAt}` | `404 client_not_found`, `409 client_is_first_party`, `409 client_not_confidential`, `409 client_disabled`, `409 concurrent_update`, `403` |

### 15.10 Reautenticación para aprobar (Q117)

Decisión del usuario (2026-11-11; resuelve [Q117](../research/05-preguntas-resueltas.md#q117)), registrada en [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md): aprobar `set_acl`, `issue_token`, `manage_user`, `configure_replication` (cuando exista) y, por decisión del usuario del 2026-11-11 en la revisión del PR #19 (D1), también **crear y editar Jobs** (`backup.create_job`, `backup.update_job`) pide la contraseña otra vez. El resto de aprobaciones no la pide. Identity emite una **prueba de reautenticación** que Approvals consume ([approvals.md §6.2](approvals.md#62-aprobar)); el mecanismo lo confirmó el usuario (D2). Lo implementan [0303](../../issues/08-mcp/0303-emitir-y-consumir-pruebas-de-reautenticacion-con-la-contrasena.md) (emitir y consumir) y [0311](../../issues/08-mcp/0311-purgar-las-pruebas-de-reautenticacion-y-limitar-su-emision.md) (purga y partición del límite de peticiones).

| Término | Definición |
|---|---|
| **Prueba de reautenticación** | Valor aleatorio de un solo uso y de vida corta que Identity entrega tras volver a comprobar la contraseña del usuario de una Sesión `Pwa`, ligado a esa Sesión, a un propósito y a un objetivo (la solicitud de aprobación) |

```
ReauthenticationProof(Id uuid v7, UserId, SessionId, Purpose, TargetId uuid, ProofHash, CreatedAt, ExpiresAt, ConsumedAt?)
     -- ProofHash: SHA-256 de la prueba (se muestra una vez, como los Tokens)
     -- Purpose: "approval" (único en E8)
     -- índice único (ProofHash); índice (UserId, CreatedAt)
     -- purga diaria de las caducadas hace más de 24 h: trabajo en DeviceCloud.Jobs, sobre la infraestructura de 0060 (issue 0311)
     --   borra por lotes de 500 las caducadas o consumidas hace más de 24 h; cerrojo consultivo propio
     --   `identity:maintenance:reauth-proofs` (puerto IIdentityMaintenanceLock); no es un tipo de la API de mantenimiento
```

- **Emitir**: `POST /api/auth/reauthenticate` `{password, purpose: "approval", targetId}`, solo con **Sesión `Pwa`** autenticada por **`Authorization: Bearer`** (`403 interactive_session_required` para Tokens y Sesiones `OAuthClient`; `403 session_kind_not_allowed` para una Sesión `Device`, regla D2). La cookie `__Host-dc.auth` **no** autentica este endpoint (solo vale en `/connect/authorize` y `/api/auth/consent`, §6.1): una petición que solo traiga la cookie recibe `401` (revisión del PR #19, N9). Caso de uso `Reauthenticate`:
  1. Si la cuenta está bloqueada, `403 account_locked` con `retryAfterSeconds`, sin verificar la contraseña **(código: decisión local; el usuario ya está autenticado, así que no hay enumeración que evitar)**.
  2. Verifica la contraseña normalizada con Argon2id como `AuthenticatePassword` (§6.4), con rehash si cambian los parámetros. El rehash (también en el inicio de sesión) y el cambio de contraseña se guardan solo si el hash almacenado sigue siendo el verificado (`IUserRepository.TryReplacePasswordSecretAsync`): un cambio o restablecimiento confirmado entretanto gana; el rehash se descarta y `ChangeOwnPassword` responde `invalid_current_password`. El acierto solo se registra (`IUserLockoutStore.TryRegisterSuccessfulLoginAsync`, en la misma sentencia) si el hash almacenado sigue siendo el verificado; si otro inicio de sesión lo reescribió con la misma contraseña, se vuelve a verificar y se registra; si la contraseña cambió, responde como contraseña errónea (`invalid_current_password`, auditoría `bad_password`) sin contar un fallo ni emitir la prueba. Si al registrar el acierto el usuario ya no está `Active`, la respuesta es `invalid_current_password`, no `account_locked`. Un fallo → `400 invalid_current_password` (el código de `ChangeOwnPassword`) y **cuenta para el bloqueo** de E1 igual que un inicio de sesión fallido; al quinto fallo se bloquea la cuenta y se audita `identity.user.locked`. Un acierto reinicia los contadores, como el inicio de sesión. **Alcance del bloqueo** (N10): sin 0073 implementado (o con `LockoutScope = Account`), el bloqueo es **solo por cuenta**; con `AccountAndSourceAddress` (0073, perfil Internet), los fallos cuentan por par cuenta y dirección y por cuenta, como en el inicio de sesión.
  3. Crea la prueba (`dc_rp_` seguido de 256 bits aleatorios en base64url, revisión del PR #19, N6: el prefijo permite que el componente de redacción por prefijo de 0011 la reconozca como los Tokens; se guarda el SHA-256 de la prueba completa) con `ExpiresAt = ahora + Identity:Reauthentication:ProofLifetime` (5 min, **propuesta local**) y responde `200 {reauthProof, expiresAt}` con `Cache-Control: no-store`.
  - No comprueba que `targetId` exista ni sea del usuario: lo comprueba Approvals al consumirla, y una prueba para una solicitud ajena no sirve para nada **(decisión local)**.
  - Sin `targetId` (o vacío), `400 invalid_request`.
  - Límite de peticiones: el del inicio de sesión (`RateLimits`, 10 por minuto y dirección, §8), en una partición propia (0311): política `reauthenticate`, `429` con `Retry-After` antes de verificar la contraseña.
  - Issue 0028: `/connect/token` usa la política `token` (`RateLimiting.TokenPolicy`, mismo `RateLimitPerMinute` de `IIdentitySettings` y agrupación IPv6 /64), aplicada a todo el endpoint.
  - Se audita `identity.reauthentication.succeeded` o `identity.reauthentication.failed`.
- **Consumir**: contrato nuevo en `DeviceCloud.Identity.Contracts`, que usa Approvals:
  ```csharp
  public interface IReauthenticationVerifier
  {
      // Consume la prueba si es de este usuario y de esta Sesión, del propósito y el objetivo dados, no ha caducado y no se usó.
      // Una sola actualización condicional con TODAS las condiciones en el WHERE (revisión del PR #19, B1):
      //   UPDATE … SET ConsumedAt = @ahora
      //   WHERE ProofHash = @h AND UserId = @u AND SessionId = @s AND Purpose = @p AND TargetId = @t
      //     AND ConsumedAt IS NULL AND ExpiresAt > @ahora
      Task<ReauthenticationCheck> ConsumeAsync(CurrentPrincipal principal, string purpose, Guid targetId,
                                               string proof, CancellationToken ct);
  }
  // ReauthenticationCheck = Valid | Invalid(reason)   reason ∈ unknown, expired, consumed, other_session, other_target
  ```
  - Si la actualización afecta a una fila → `Valid`. **Solo si no afecta a ninguna**, una lectura posterior por `ProofHash` calcula el motivo, en este orden: no existe → `unknown`; ya consumida → `consumed`; caducada → `expired`; de otro usuario u otra Sesión → `other_session`; de otro propósito u objetivo → `other_target`. La lectura nunca consume nada: una prueba presentada para otra solicitud (o desde otra Sesión) **no se gasta** y sigue valiendo para la suya mientras no caduque (B1).
  - Un `Invalid` se audita `identity.reauthentication.proof_rejected` (agregado) y Approvals responde `403 reauthentication_invalid` con el `reason`.
- La prueba no cambia la Sesión ni emite tokens: no hay *step-up* de OIDC (`prompt=login`, `max_age`, `auth_time`); ADR-0037 explica por qué.
- **Segundo factor**: evolución futura, fuera del MVP. Cuando exista, `Reauthenticate` podrá pedirlo antes de emitir la prueba sin cambiar `IReauthenticationVerifier` ni la API de Approvals.
- **Riesgo aceptado**: quien tenga una Sesión `Pwa` robada puede bloquear la cuenta probando contraseñas aquí, igual que con el cambio de contraseña de E1; la recuperación es la de E1 (0027, 0040).

### 15.11 Operaciones aprobables `identity.issue_token` e `identity.manage_user`

`IssueTokenApproval` (`Identity.Application`, `ApprovalOnly`, pide la contraseña; Identity depende para ello de `Approvals.Contracts`). Parámetros: `name`, `kind?` (`ai` por defecto), `scopeNodeIds[]`, `scopeActions[]`, `expiresAt` y `requireOutOfBandApproval?` (`true` si falta, U3; con `api_key` no aplica, como en `IssueToken`). Si es `false` en un Token `ai`, la vista dice «desactivada» y el resumen y `warnings` avisan de que el Token podrá confirmar operaciones destructivas en la conversación, sin pasar por la PWA.

Al pedir: acciones sensibles `forbidden_scope_action`; acciones fuera de las de la IA `scope_exceeds_requester`; `expiresAt` posterior a `CredentialExpiresAt` (o, para una concesión, a ahora + `ApiTokenMaxLifetime`) `expiration_exceeds_requester`; carpeta que la IA no puede leer `node_not_found`. Al ejecutar emite `IssueToken` con quien aprueba (`Public` = `{tokenId, prefix, kind, expiresAt}`, `ShownOnce` = `{secret}`). La vista enseña carpetas, acciones, caducidad y, para una API key, el aviso de que vale en la API REST; el nombre que escribe la IA va en `aiText` como `[{label, value}]`; cada carpeta de `targets` lleva `role` = `target`.

`ManageUserApproval` (`identity.manage_user`, `ApprovalOnly`, pide la contraseña, issue 0289). Parámetros: `operation` (`create`, `deactivate`, `reactivate`, `unlock`, `update_profile`), `userName` y `displayName` (solo en `create` y `update_profile`); cualquier otro campo u operación es `invalid_request`.

- Al pedir exige que el dueño sea `admin` o `superadmin` (`user_management_not_allowed`). La respuesta, el resumen y los `targets` (vacíos) no dependen de que el usuario exista; la huella es un resumen opaco del estado y `HidesTargetChange` es verdadero.
- La vista lleva `principal` = `{type, name, displayName, exists}` (`displayName` solo si quien aprueba puede ver a ese usuario en la PWA), `details` con la operación y el cambio y, al desactivar, un aviso de que se cierran sus Sesiones. El nombre visible escrito por la IA va en `aiText`.
- Al ejecutar usa `CreateUser` (rol `user`), `DeactivateUser`, `ReactivateUser`, `UnlockUser` o `UpdateUserProfile` con quien aprueba. Todo fallo de ejecución queda oculto a la IA (`HiddenFromRequester`). `ShownOnce` = `{url, expiresAt}` al crear; `Public` = `{operation, userName, userId}`.
- Esos casos de uso ya no atienden la cancelación después del commit: auditoría, eventos y enlace no se pierden.

## 16. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issue [0319](../../issues/09-notificaciones/0319-publicar-en-identity-la-revinculacion-necesaria-y-el-restablecimiento-de-contrasena.md)). Notifications ([notifications.md](notifications.md)) avisa de la revinculación necesaria y del restablecimiento de contraseña por un admin, que hasta ahora no tenían evento. Cambios aditivos en `DeviceCloud.Identity.Contracts`; ningún caso de uso cambia su respuesta.

### 16.1 Eventos nuevos

| Evento | Datos | Cuándo | Consumidores |
|---|---|---|---|
| `DeviceRelinkRequired` | DeviceId, UserId, Reason{`reuse_detected`, `released_by_agent`, `forced_by_owner`}, At | Tras el commit de la transición a `RelinkRequired`: reutilización de un refresh (§6.5), `unlink` con `revoke: false` desde el agente (§13.1) y `ForceDeviceRelink` (Q69) | E9 (no avisa con `forced_by_owner`: lo hizo el propio dueño) |
| `PasswordResetIssued` | UserId, IssuedByUserId?, InvitationId, At | `IssuePasswordReset` cuando quien lo emite **no** es el propio usuario, y `RecoverAccess` (con `IssuedByUserId` nulo) | E9 (`security.password_reset`, aviso obligatorio) |

- Se publican con `IIdentityEventPublisher` tras el commit (Q36). **Si se pierden, los repara la reconciliación de Notifications** (decisión del usuario U1, 2026-11-14, revisión del PR #20; [notifications.md §7.5](notifications.md#75-reconciliación)), con las consultas de §16.2. El aviso de Q62 en la PWA (§12.1) sigue existiendo y no depende de ellos.
- El aviso sale **al emitir** el enlace, antes de que nadie lo use: así el usuario legítimo se entera aunque el admin use el enlace él mismo (riesgo de Q62).
- Notifications consume también `UserDeactivated` (desactiva sus canales), `UserRoleChanged` (quita los avisos del sistema a quien deja de ser superadmin) y `DeviceRevoked` (borra el canal Android), y usa `GetSessionStateAsync` (§16.2, issue 0319) para las suscripciones Web Push; `IsSessionActiveAsync` (§12.2) queda para los tickets de descarga (auditoría de coherencia, 2026-11-24, hallazgo I8).
- La Sesión `Device` gana un único uso nuevo fuera del protocolo: el *feed* del canal Android de su propio Dispositivo ([ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md), aceptado por el usuario U3 el 2026-11-14; [notifications.md §9](notifications.md#9-canal-android)), que **amplía** la lista de rutas de U1 de E6; la API REST de Nodos y Storage sigue cerrada.

### 16.2 Consultas para Notifications

Aditivas en `IIdentityQueries` (issues [0319](../../issues/09-notificaciones/0319-publicar-en-identity-la-revinculacion-necesaria-y-el-restablecimiento-de-contrasena.md) y [0346](../../issues/09-notificaciones/0346-reconciliar-los-avisos-con-el-estado-vigente-de-los-modulos.md)):

| Consulta | Devuelve | Para qué |
|---|---|---|
| `ListDevicesInRelinkRequiredAsync(since)` | `(DeviceId, UserId, RelinkRequiredAt, Reason)` de los Dispositivos en `RelinkRequired` desde `since` | Reconciliación de `device.relink_required` |
| `ListPasswordResetsIssuedAsync(since)` | `(InvitationId, UserId, IssuedByUserId?, IssuedAt)` de las Invitaciones `PasswordReset` emitidas por otro usuario o por la recuperación | Reconciliación de `security.password_reset` |
| `GetSessionStateAsync(sessionId)` | `(Active, RevokedAt?)` | Web Push: no enviar a una Sesión cerrada, salvo los avisos de seguridad creados antes de cerrarse (N7) |

- Para la primera, `Device` gana las columnas `RelinkRequiredAt` y `RelinkRequiredReason` (`reuse_detected`, `released_by_agent`, `forced_by_owner`), que se fijan en la misma transacción que la transición y se limpian al revincular **(decisión local)**.

## 17. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0358](../../issues/10-export-disco/0358-ampliar-la-reautenticacion-con-el-proposito-export-dump.md), [0359](../../issues/10-export-disco/0359-catalogar-las-tablas-con-secretos-y-excluirlas-del-volcado.md) y [0372](../../issues/10-export-disco/0372-definir-los-pasos-de-reinicio-y-reiniciar-identity-y-approvals.md)). Aplica la decisión del usuario sobre [Q28](../research/05-preguntas-resueltas.md#q28) (§9: «E10 decide si el volcado excluye o cifra esas tablas»), registrada en [ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md). Cambios aditivos.

### 17.1 Tablas de Identity en el volcado

Identity aporta con `IDumpExclusionContribution` ([replication.md §3.3](replication.md#33-fachadas-públicas-devicecloudreplicationcontracts)):

| Tabla | Decisión |
|---|---|
| Anillo de Data Protection y claves de firma y cifrado de OpenIddict (0022) | **Excluidas** (decisión del usuario). Se regeneran en el primer arranque del servidor reconstruido |
| Certificado del anillo ([ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md), Q133) | **No es una tabla**: está fuera de la base de datos y del volumen, montado como secreto; nunca va al volcado, a los exports ni a la réplica (nota de referencia, §19.6). El servidor reconstruido genera el suyo al instalarse |
| `oidc_tokens`, `oidc_authorizations` | **Excluidas**: Sesiones y refresh tokens no sobreviven a la reconstrucción |
| `DeviceLinkCode` | **Excluida**: hash de un código corto, invertible por fuerza bruta |
| `ReauthenticationProof` | **Excluida**: vida de 5 minutos |
| `UserCredential`, **todos los `Kind`** (Argon2id; `Totp` y `Passkey` reservados) | **Excluida** (decisión del usuario U1, revisión del PR #22, resuelve [Q127](../research/05-preguntas-resueltas.md#q127)). Un TOTP futuro sería un secreto compartido: queda excluido con el resto |
| `LoginLockout` | **Excluida**: estado transitorio, con direcciones de origen |
| `Token` (`SecretHash`), `Invitation` (`TokenHash`), `oidc_applications` (`ClientSecret`, `ConcurrencyToken`, `JsonWebKeySet`), `oidc_scopes` (`ConcurrencyToken`) | **Incluidas, con esas columnas en la lista explícita de permitidas** (criterios de [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md); `ConcurrencyToken` es una marca de concurrencia y `JsonWebKeySet`, claves públicas de cliente que no se usan; las de OpenIddict se comprueban contra su modelo real en 0359): solo guardan hashes de secretos de 256 bits (o PBKDF2 de ellos); se revocan o invalidan al restaurar |
| `User`, `Device`, `ClientGrant`, `Installation` | Incluidas. `Device.CredentialId` casa con el patrón `*Credential*` y es **columna permitida** (C3, id de la Sesión). Además apunta a una Sesión de `oidc_authorizations` (excluida): es una **referencia resuelta** por el paso de reinicio, que la pone a `null` |

### 17.2 Reinicio tras reconstruir

Paso `IPostRestoreStep` de Identity (orden 10, issue 0372), idempotente y en una transacción:
- Todos los `Token` sin `RevokedAt` → revocados con `RevokedByUserId` nulo y motivo `restored_from_export` en la auditoría.
- Todos los `Device` no revocados → `CredentialId = null` (estado `RelinkRequired`) con `RelinkRequiredAt = ahora` y `RelinkRequiredReason = restored_from_export` (valor nuevo). No publica `DeviceRelinkRequired` uno a uno: la reconciliación de Notifications (`ListDevicesInRelinkRequiredAsync`, §16.2) crea los avisos `device.relink_required` **(decisión local)**. El dueño revincula sobre el mismo `Device` (Q34) desde la PWA.
- `Invitation` vigentes → `InvalidatedAt = ahora`; los usuarios `PendingActivation` necesitan una Invitación nueva.
- Las concesiones de cliente (`ClientGrant`) se conservan: el cliente vuelve a pedir consentimiento solo si cambia de alcance; sus Sesiones ya no existen.
- **Contraseñas** (U1): ningún usuario tiene `UserCredential` tras restaurar, así que nadie inicia sesión con contraseña. Los usuarios `Active` siguen `Active` (no pasan a `PendingActivation`: conservan su rol, sus Espacios y su auditoría). El superadmin ejecuta `identity recover --user <superadmin>` en el contenedor (§9, 0040), que emite un enlace de restablecimiento aunque no haya credencial, fija su contraseña y emite desde la PWA Invitaciones `PasswordReset` al resto (las mismas de E1; el aviso `security.password_reset` les llega por la reconciliación de E9) **(decisión local: sin pantalla nueva; la PWA de administración de usuarios ya permite emitirlas)**.
- Auditoría `identity.restore.reset` con los recuentos.

### 17.3 Reautenticación para el volcado

ADR-0037 define el propósito `approval`. E10 añade **`export_dump`** ([ADR-0042](../adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md), punto 6): `POST /api/auth/reauthenticate {password, purpose: "export_dump", targetId}` con las mismas reglas (solo Sesión `Pwa` con `Authorization: Bearer`, Argon2id, bloqueo de E1, límite de peticiones, prueba `dc_rp_` de 5 minutos y un solo uso). `targetId` es el Destino o, al registrarlo, el candidato. Replication la consume con `IReauthenticationVerifier.ConsumeAsync(principal, "export_dump", targetId, proof)`. Un propósito desconocido → `400 invalid_purpose`.

## 18. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23, con la revisión del PR #23; issues [0404](../../issues/11-replica/0404-ampliar-la-reautenticacion-con-el-proposito-replica-key.md) y [0405](../../issues/11-replica/0405-generar-la-clave-maestra-y-entregar-el-kit-una-sola-vez.md)). [ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), puntos 7 y 8. Cambios aditivos y una nota de configuración (§18.3).

### 18.1 Reautenticación para la clave y la conexión de la réplica

Propósito nuevo **`replica_key`**: `POST /api/auth/reauthenticate {password, purpose: "replica_key", targetId}`, con las mismas reglas que `approval` y `export_dump` (solo Sesión `Pwa` con `Authorization: Bearer`, Argon2id, bloqueo de E1, límite de peticiones, prueba `dc_rp_` de 5 minutos y un solo uso, ligada a la Sesión y al objetivo). `targetId` es el Destino S3 o, en el alta, el `draftId` que genera la PWA al empezar el asistente ([replication-s3.md §9](replication-s3.md#9-casos-de-uso)). Lo exigen: el alta de un Destino de réplica (también en los modos «conectar» y «solo lectura»; el kit llega en la misma respuesta), generar un kit nuevo si se perdió esa respuesta, cambiar la conexión o las credenciales, probar las credenciales guardadas contra otra conexión, activar Object Lock, cambiar su modo o alargar la papelera remota con Object Lock activo (U1 de la revisión del PR #23), reconectar y dar de baja borrando lo remoto. Replication la consume con `IReauthenticationVerifier.ConsumeAsync(principal, "replica_key", targetId, proof)`.

### 18.2 Volcado y reconstrucción

Identity no añade tablas al catálogo de exclusiones en E11 ni cambia su paso de reinicio. La reconstrucción desde la réplica ([replication-s3.md §16](replication-s3.md#16-restauración)) deja Identity igual que la de E10 (§17.2): sin contraseñas, con `identity recover` e Invitaciones `PasswordReset`.

### 18.3 Nombre de aplicación fijo de Data Protection

**Nota de cambio** (revisión del PR #23; afecta también a E1 y a E9): el anillo de Data Protection se configura con `SetApplicationName("DeviceCloud")` **fijo**. Sin él, el aislamiento por defecto depende de la ruta de la aplicación, y mover el contenedor o cambiar su ruta de instalación dejaría ilegibles todos los secretos protegidos: las claves de OpenIddict y las cookies (E1, 0022), los secretos de los webhooks y las claves VAPID (E9) y la clave maestra y las credenciales de la réplica (E11, que entonces marcaría sus Destinos `Disabled(secrets_unreadable)`). Lo aplica la configuración de Data Protection de Identity; 0405 lo comprueba con un test que cambia la ruta de contenido y relee un secreto.

## 19. Cifrado del anillo en reposo (Q133)

> **Ampliado por la resolución de [Q133](../research/05-preguntas-resueltas.md#q133)** (2026-11-23, decisión del usuario; [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)). Issues [0022](../../issues/01-identidad/0022-configurar-openiddict-como-servidor-de-autorizacion.md) (cifrado y fallo si falta el certificado), [0448](../../issues/01-identidad/0448-generar-el-certificado-del-anillo-en-la-instalacion-y-comprobarlo-al-arrancar.md) (generación, montaje, comprobación del anillo y rotación), [0449](../../issues/11-replica/0449-regenerar-las-claves-tras-perder-el-certificado-del-anillo.md) (certificado perdido) y [0450](../../issues/11-replica/0450-probar-el-robo-de-la-base-de-datos-y-que-el-certificado-no-se-exporta.md) (robo de la base de datos y exclusión del certificado). Cambia la configuración de Data Protection de E1; los contratos de los módulos no cambian. Cifras: **propuesta local**.

### 19.1 Configuración

`AddDataProtection().SetApplicationName("DeviceCloud").PersistKeysToDbContext<…>().ProtectKeysWithCertificate(actual).UnprotectKeysWithAnyCertificate(actual, anteriores…)`, en el adaptador `DeviceCloud.Adapters.Identity.OpenIddict`. El actual también va en la lista de descifrado para no depender del almacén X509 del contenedor (ADR-0046, punto 1).

| Ajuste | Por defecto | Notas |
|---|---|---|
| `DataProtection:CertificatePath` | `/run/secrets/dataprotection_cert` | PFX con clave privada, sin contraseña (ADR-0046, punto 2). Obligatorio en todos los entornos; los tests generan uno efímero |
| `DataProtection:PreviousCertificatePaths` | vacía | Certificados anteriores, solo para descifrar (rotación, §19.4) |

Certificado (propuesta local): autofirmado, RSA de 3072 bits, `CN=DeviceCloud Data Protection`, uso `KeyEncipherment`, 100 años de validez.

### 19.2 Instalación

`deploy/init-secrets.sh` ejecuta una vez, antes del primer `docker compose up`, el comando del contenedor `devicecloud-server keyring create-certificate --out /out/dataprotection.pfx` con `deploy/secrets/` montado en `/out`:
- crea el PFX con `CertificateRequest` y no sobrescribe uno existente (`certificate_exists`, código distinto de 0);
- imprime la huella SHA-1 y la SHA-256 del fichero y recomienda guardar una copia fuera del servidor (gestor de contraseñas o soporte cifrado, nunca junto a los discos de export ni en la nube de la réplica).

El compose monta `deploy/secrets/dataprotection.pfx` como el secreto `dataprotection_cert`, de solo lectura y fuera del volumen `postgres-data`. `deploy/secrets/` está en `.gitignore`. Lo especifica 0448 y lo documenta en `deploy/README.md`.

### 19.3 Comprobaciones al arrancar

Antes de arrancar los servicios alojados y antes de que nada llame a Data Protection (de modo que no se cree ninguna clave), el Host comprueba lo siguiente. Si algo falla, **no arranca**: código de salida distinto de 0 y un mensaje en la salida de error con el código, las huellas implicadas y el enlace a la guía. Nunca regenera en silencio.

| Comprobación | Código | Issue |
|---|---|---|
| El certificado actual existe, se lee, es RSA y tiene clave privada (también cada anterior) | `certificate_missing`, `certificate_invalid` | 0022 |
| Toda clave del anillo está cifrada con `CertificateXmlEncryptor` | `key_ring_unencrypted_key` | 0448 |
| La huella de cada clave está entre los certificados montados y la clave se descifra (se fuerza el descriptor de cada `IKey`) | `key_ring_certificate_mismatch` | 0448 |
| El anillo no está vacío si hay claves de OpenIddict guardadas | `key_ring_missing` | 0448 |
| La base de datos responde (sin ella no se puede comprobar el anillo; también con `ApplyMigrationsOnStartup = false`) | `key_ring_unreachable` | revisión final de E1 |

Al arrancar bien, el log (no la auditoría) registra la huella y la caducidad del actual y avisa de cada anterior que ya no usa ninguna clave.

### 19.4 Caducidad y rotación

- Un certificado caducado sigue cifrando y descifrando (`CertificateXmlEncryptor` no comprueba fechas ni cadena). 0448 lo prueba. No hay aviso de caducidad.
- La rotación es manual (ADR-0046, punto 7):
  - se genera otro certificado con `keyring create-certificate`, se monta como actual y el anterior pasa a `PreviousCertificatePaths`;
  - las claves nuevas se cifran con el actual y las antiguas siguen cifradas con el anterior;
  - el anterior se conserva mientras alguna clave lo use, en la práctica siempre. Retirarlo es perderlo (§19.5).

### 19.5 Certificado perdido

Procedimiento (0449; guía en `deploy/README.md`):
1. Generar un certificado nuevo y montarlo.
2. Ejecutar `devicecloud-server keyring reset --lost-certificate`:
   - comprueba que el anillo no se descifra (`key_ring_readable` si se descifra);
   - vacía las tablas del catálogo de exclusiones de ADR-0042 salvo `UserCredential` y `LoginLockout`;
   - ejecuta los pasos de reinicio con el origen `KeyRingReset`;
   - es reanudable;
   - audita `identity.keyring.reset` con los recuentos.
3. Arrancar.

Para Identity, el paso de reinicio de §17.2 se aplica igual, con el motivo `key_ring_reset` en lugar de `restored_from_export`:
- Tokens revocados;
- Dispositivos en `RelinkRequired` (`RelinkRequiredReason = key_ring_reset`, valor nuevo);
- Invitaciones vigentes invalidadas.

Las Sesiones y los refresh tokens desaparecen con `oidc_tokens` y `oidc_authorizations`, y las claves de OpenIddict se regeneran al arrancar. Los usuarios **conservan su contraseña** y entran sin `identity recover`.

### 19.6 Volcado, exports y réplica

El certificado no está en ninguna tabla: el anillo solo guarda, en cada clave cifrada, la parte pública y la huella, y está excluido del volcado. La clasificación de secretos de ADR-0042 (§17.1 y [replication.md §7.2](replication.md#72-cómo)) lleva una nota de referencia «Certificado del anillo: fuera de la base de datos y del volumen; nunca se exporta». No es una entrada de `IDumpExclusionContribution`, porque no hay tabla que excluir. El código del export y de la réplica no lee `/run/secrets`. Un servidor reconstruido desde un export o desde la réplica genera su propio certificado al instalarse; no necesita el antiguo.

### 19.7 Riesgo residual

El robo del host entero con el disco sin cifrar, o `root` en el host en marcha, da la base de datos y el certificado juntos. La mitigación sigue siendo el cifrado del disco del host (LUKS, [ADR-0014](../adr/0014-cifrado.md)).

### 19.8 Tests (ADR-0017)

| Capa | Qué se prueba | Issue |
|---|---|---|
| Integración | Las filas del anillo en PostgreSQL llevan `encryptedSecret` y ningún `masterKey` en claro; reinicio con el mismo certificado; Host sin certificado o sin clave privada que no arranca; descifrado en un proceso nuevo con el certificado cargado de un fichero | 0022 |
| Integración | Certificado equivocado, clave en claro y anillo vacío con claves de OpenIddict: no arranca y el anillo no cambia; certificado caducado que sigue descifrando; rotación con un anterior; comando de generación que no sobrescribe | 0448 |
| Integración | `keyring reset` y sus efectos en todos los módulos, reanudación y negativa con el anillo legible | 0449 |
| Seguridad | Copia de la base de datos entera en un servidor con otro certificado; certificado ausente del volcado, del export y de la réplica | 0450 |
| Configuración | `KeyManagementOptions.XmlEncryptor` es un `CertificateXmlEncryptor` en el Host compuesto | 0022 |

#### Implementado en el issue 0448

- **Generación**: `DataProtectionCertificateFactory.Create(path)` (adaptador, carpeta `Certificates`) crea el PFX con `CertificateRequest`: RSA 3072, SHA-256 y PKCS#1, `CN=DeviceCloud Data Protection`, `KeyUsage = KeyEncipherment` (crítica), `BasicConstraints` de no CA y `SubjectKeyIdentifier`; validez desde ahora menos un día hasta 100 años después; sin contraseña. Se escribe con `FileMode.CreateNew` y modo `0400` (en Unix); si el fichero ya existe lanza `DataProtectionCertificateException` con el código nuevo `certificate_exists` y no lo toca. Devuelve la huella SHA-1, el SHA-256 del fichero y la caducidad.
- **Orden** `keyring create-certificate --out <ruta>` del modo de línea de órdenes del Host (0040, `KeyringCreateCertificateCommand`): no registra Identity, OpenIddict ni la base de datos y no necesita certificado. Salida `0` con las huellas, la caducidad y la recomendación de copia; `1` con `certificate_exists` u otro error de fichero; `2` con opciones incorrectas.
- **Comprobación del anillo**: `DataProtectionKeyRingCheck` (`IHostedLifecycleService`; su `StartingAsync` corre antes del `StartAsync` de todos los servicios alojados, también del que crea las claves de OpenIddict). Lee las filas de `data_protection_keys` y si hay filas en `oidc_keys`; ignora los elementos `revocation`; aplica las comprobaciones de §19.3 en este orden: `key_ring_unencrypted_key`, `key_ring_missing`, huella no montada (`key_ring_certificate_mismatch`), y por último fuerza `IKey.Descriptor` de `IKeyManager.GetAllKeys()` (`key_ring_certificate_mismatch` con «cannot be decrypted»). Lanza `DataProtectionKeyRingException` (`Code`); `Program` la captura alrededor de `app.Run()`, escribe `Device Cloud cannot start: <código>: …` en la salida de error y termina con `1`. El mensaje lleva las huellas esperadas y las montadas y remite a `deploy/README.md`, sección «Certificado del anillo».
- **Decisiones locales**: una base sin tablas todavía (primer arranque) pasa. Revisión final de E1: la comprobación se registra **siempre**, también con `ApplyMigrationsOnStartup = false` (entonces el Host no migra, pero lee el anillo antes de usar Data Protection), y falla en cerrado: si la base no responde, el Host no arranca con el código `key_ring_unreachable` (`cannot connect to PostgreSQL at <host>:<puerto> (database '<base>')`, sin la contraseña) y sale con `1`. Como la comprobación es lo primero que corre, ese es el mensaje de una base inaccesible también con las migraciones activadas.
- **Log al arrancar**: `Data Protection ring encrypted with certificate {Thumbprint}, which expires on {NotAfter} (expiry has no effect)` y un aviso `Previous Data Protection certificate {Thumbprint} is used by no key of the ring: it could be retired` por cada anterior sin claves.
- **Despliegue**: `deploy/init-secrets.sh` ejecuta la orden con `docker run --rm --user 1654:1654 --network none --read-only` sobre un directorio temporal dentro de `deploy/secrets/` y mueve el fichero, que queda con propietario 1654 y modo `0400`. Si ya existe, no hace nada. Si la imagen no existe, la construye. El compose declara el secreto `dataprotection_cert` (`file: ${DATAPROTECTION_CERT_FILE:-./secrets/dataprotection.pfx}`; la variable solo la usan los tests) y fija `DataProtection__CertificatePath`. El bloque del anterior va comentado. `deploy/verify-compose.sh` y `tests/E2E/stack.sh` generan su certificado con el mismo script.
- **Arquitectura** (`KeyringRulesTests`): solo el adaptador usa `DataProtectionCertificateLoader` y las extensiones de `DataProtectionBuilderExtensions`; solo el adaptador y `DeviceCloud.Host.CommandLine` usan `DataProtectionCertificateFactory` y `X509CertificateLoader`. Las rutas de la API no llegan al certificado (test de integración sobre la lista de endpoints).
