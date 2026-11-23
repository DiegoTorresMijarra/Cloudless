# ADR-0042: Volcado de la base de datos sin secretos y reconstrucción del servidor desde un export

- Estado: Aceptado (la exclusión de las claves y de los hashes de contraseña es decisión del usuario del 2026-11-23, también en la revisión del PR #22, U1, que resuelve Q127; la clasificación del resto de tablas, la reanudación y la reautenticación para el volcado son propuesta del agente)
- Fecha: 2026-11-23
- Complementa a [ADR-0019](0019-export-disco-externo.md), [ADR-0008](0008-identidad-puerto-openiddict.md) y [ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) (no los sustituye ni cambia su decisión). Resuelve lo que [Q28](../research/04-handoff-especificador.md#preguntas-abiertas) dejó a E10

## Contexto y problema
[ADR-0019](0019-export-disco-externo.md) incluye en el export de «servidor completo» un volcado de PostgreSQL (`db-dump/`) que «permite reconstruir un servidor tal cual». [ADR-0004](0004-versionado-en-dominio-cas.md) lo exige: sin la base de datos, los Blobs no tienen nombre. Con [Q28](../research/04-handoff-especificador.md#preguntas-abiertas) las claves de firma y cifrado de OpenIddict y el anillo de Data Protection viven en PostgreSQL, y E10 tenía que decidir si el volcado las excluye o las cifra. Varios módulos guardan además secretos protegidos con ese anillo (secretos HMAC y URLs de webhooks, claves VAPID, suscripciones Web Push), verificadores (hashes de contraseña) o valores de un solo uso. El export de E10 va **en claro** (decisión del usuario): lo que se escriba en el disco lo puede leer quien lo tenga.

Decisiones del usuario (2026-11-23):
- El volcado **excluye** las claves de OpenIddict y el anillo de Data Protection. Al restaurar se **regeneran**, con estas consecuencias: Sesiones, refresh tokens y Tokens (`dc_ai_`, `dc_ak_`) revocados o inválidos; Dispositivos que deben revincularse; secretos de canales de avisos y suscripciones Web Push que se reintroducen o renuevan; cursores opacos inválidos. **En el disco no queda ningún secreto.** El agente revisa el resto de tablas con secretos y decide cada una.
- **Hashes de contraseña** (revisión del PR #22, U1, resuelve [Q127](../research/04-handoff-especificador.md#preguntas-abiertas)): también se **excluyen**, con todos los tipos de credencial. Tras reconstruir, el superadmin entra con `identity recover` y emite Invitaciones `PasswordReset` al resto de usuarios.
- E10 especifica y **prueba** la reconstrucción de un servidor desde un export completo con volcado; el import de exports parciales con historial es del módulo Migration (MVP+1).

## Opciones consideradas
- **A.** Volcado completo cifrado con una clave del kit de recuperación: deja secretos en el disco (cifrados) y una clave más que custodiar; el export de E10 es en claro.
- **B. Volcado sin las tablas que guardan secretos o verificadores**, con un catálogo cerrado por módulo y por columna, y pasos de reinicio al restaurar que dejan coherente lo que dependía de ellas.
- **C.** Volcado completo en claro: incumple la decisión del usuario.

## Decisión
**Opción B.**

1. **Volcado**: `pg_dump` en formato *custom*, desde la instantánea de la Ejecución de export (`--snapshot`, la misma con la que se hace el inventario de Blobs), con `--exclude-table-data` para las tablas del **catálogo de exclusiones**. El esquema de esas tablas sí va (la restauración crea las tablas vacías).
2. **Catálogo de exclusiones**: cada módulo declara con `IDumpExclusionContribution` sus tablas **excluidas** y la **lista explícita de columnas permitidas** de las tablas incluidas que tienen columnas sensibles, cada una con su justificación. Tres tests lo blindan:
   - recorre los modelos de EF Core de todos los módulos y **falla** si una columna con nombre de secreto (`*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*`, `*Credential*`) no está en una tabla excluida ni en la lista explícita de permitidas;
   - falla si una exclusión o una permitida apunta a una tabla o columna que no existe;
   - falla si una **clave foránea** de una tabla incluida apunta a una tabla excluida, salvo que esté en la lista de **referencias resueltas** con el paso de reinicio que la arregla (p. ej. `Device.CredentialId` → la Sesión de `oidc_authorizations`, que el paso de Identity pone a `null`).

   Clasificación:

   | Tabla | Columnas sensibles | Decisión | Por qué |
   |---|---|---|---|
   | Anillo de Data Protection (Identity, 0022) | Claves maestras | **Excluida** | Decisión del usuario |
   | Claves de firma y cifrado de OpenIddict (Identity, 0022) | Claves privadas | **Excluida** | Decisión del usuario |
   | `oidc_tokens`, `oidc_authorizations` (Identity) | Refresh tokens, códigos, Sesiones | **Excluidas** | Las Sesiones quedan revocadas (decisión del usuario) |
   | `UserCredential` (Identity), **todos los `Kind`** | `Secret` (Argon2id; `Totp` y `Passkey` reservados) | **Excluida** | Decisión del usuario (U1, Q127). El TOTP, cuando exista, es un secreto compartido, no un verificador; queda excluido con el resto |
   | `DeviceLinkCode` (Identity) | `CodeHash` de un código **corto** | **Excluida** | Un código corto se recupera de su hash por fuerza bruta; caduca en minutos |
   | `ReauthenticationProof` (Identity, ADR-0037) | `ProofHash` | **Excluida** | Vida de 5 minutos |
   | `LoginLockout` (Identity) | Direcciones de origen | **Excluida** | Estado transitorio; tras restaurar no hay bloqueos que conservar |
   | `Token` (Identity) | `SecretHash` (SHA-256 de 256 bits), `Prefix` | **Incluida, columnas permitidas**; al restaurar, revocados | El hash de un secreto de 256 bits no se puede invertir; se conserva el historial y la auditoría |
   | `Invitation` (Identity) | `TokenHash` (SHA-256 de 256 bits) | **Incluida, columna permitida**; al restaurar, invalidadas | Igual |
   | `oidc_applications` (Identity) | `ClientSecret` (PBKDF2 de 256 bits, Q118) | **Incluida, columna permitida** | Igual; el kit de recuperación recomienda rotar esos secretos |
   | `VapidKey`, `WebPushSubscription`, `WebhookChannel` (Notifications) | `PrivateKeyProtected`; `Endpoint`, `P256dh`, `Auth`; `UrlProtected`, `NtfyTokenProtected`, `SecretProtected`, `PreviousSecretProtected` | **Excluidas** | Secretos protegidos con el anillo; la URL de un webhook es un secreto (ADR-0038) |
   | `ConfirmationNonce` (Approvals) | `Jti` | **Excluida** | Tokens de confirmación firmados con claves que se regeneran |
   | Secretos de Destinos remotos (Replication, E11) | Credenciales de nubes | **Excluida** (la añade E11) | Mismo motivo |

   Las tablas de Storage, Authorization, Backup, Ingest, Approvals (`ApprovalRequest`), Audit, Settings y Replication no tienen columnas con nombre de secreto; viajan enteras y el test lo comprueba. `ClientPath` de los Jobs, nombres y auditoría son datos del usuario, como sus ficheros.
3. **Coherencia con los Blobs**: el volcado y el inventario salen de la **misma instantánea**; el volcado se escribe como temporal y solo se coloca en `db-dump/` al **confirmar** la Ejecución, cuando se han intentado copiar **todos los Blobs del inventario**. Se confirma aunque falte alguno (`blob_missing` en el servidor); los que faltan se anotan en `dump-info.json` (`missingBlobs`) y la restauración los trata como Versiones sin contenido (punto 5). La purga de la papelera del disco nunca borra un Blob que referencie el volcado confirmado. Con perfil «solo la Versión actual», el volcado referencia Versiones cuyo contenido no viaja: la reconstrucción las descarta y lo avisa. Si una Ejecución no se confirma, el volcado anterior sigue siendo el bueno y el panel de salud muestra desde cuándo (`dumpStaleSince`).
4. **Versiones y límites de PostgreSQL**: el servidor lleva `pg_dump`/`pg_restore` de la **misma versión mayor** que la imagen de PostgreSQL del despliegue; el export se niega si `pg_dump` es de una versión mayor anterior a la del servidor (`dump_tool_too_old`). `dump-info.json` registra las versiones de PostgreSQL, de `pg_dump`, de la aplicación y la última migración de cada esquema. Limitaciones documentadas: `nice`/`ionice` solo afectan al proceso `pg_dump`, no al proceso del servidor de PostgreSQL que lee los datos; la transacción de la instantánea retiene el horizonte de VACUUM mientras dura; un `idle_in_transaction_session_timeout` del servidor la cortaría. Por eso el volcado tiene un tiempo máximo (`DumpMaxDuration`) y, si se supera, `Failed(dump_timeout)`.
5. **Reconstrucción** (`devicecloud-server restore-from-export <ruta>`, comando del contenedor como `identity recover`):
   - **Reanudable**: guarda su progreso (el `runId` del volcado y el último paso terminado) en un fichero de progreso junto a los datos del servidor y en una tabla del esquema `replication` en cuanto existe. La comprobación de «base de datos y almacén vacíos» solo se aplica si no hay progreso, o si el progreso es de otro volcado; con progreso del mismo volcado, los pasos 3–6 siguen desde el último terminado.
   - Valida formato, manifiesto, suma del volcado y versiones (rechaza un volcado de una versión de la aplicación **posterior**); restaura con `pg_restore`; aplica las migraciones pendientes; importa cada Blob desde el disco comprobando su SHA-256; descarta las Versiones cuyo Blob no está (y los `File` que se quedan sin ninguna) y recalcula los contadores.
   - Ejecuta los **pasos de reinicio** de cada módulo (`IPostRestoreStep`, idempotentes): Tokens revocados; Dispositivos en `relink_required`; Invitaciones vigentes invalidadas; usuarios sin credencial (todos, por U1); solicitudes de aprobación caducadas; Ejecuciones de backup y de export interrumpidas; reservas liberadas; subidas caducadas; canales webhook desactivados (`secret_unreadable`); canales Web Push borrados; miniaturas reencoladas; **todos los Destinos de export en `Disabled(server_restored)`**, para que ninguna Ejecución automática pise el volcado bueno del disco de origen (el superadmin los reactiva a mano).
   - Después, el superadmin entra con `identity recover --user <superadmin>` y emite Invitaciones `PasswordReset` al resto de usuarios desde la PWA.
   - El anillo, las claves de OpenIddict y las claves VAPID se generan en el primer arranque, como en una instalación nueva. Se audita `replication.restore.completed`.
   - **Identificador de instancia**: el volcado lleva el `InstanceId` de Replication, así que el servidor reconstruido reconoce sus discos. Si el servidor original sigue vivo, habría dos servidores con el mismo `InstanceId`: la opción `--new-instance-id` del comando lo regenera (y los discos se adoptan de nuevo); el kit de recuperación lo explica.
6. **Reautenticación para el volcado** (propuesta del agente, que el usuario pidió decidir): registrar un Destino con volcado, activarlo, lanzar una Ejecución que lo añade al perfil o adoptar un disco con volcado exige una **prueba de reautenticación** de Identity ([ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)) con el propósito nuevo `export_dump`. Motivo: el volcado saca de la máquina datos que ninguna API expone (la auditoría completa, la configuración, los permisos de todos), así que una Sesión `Pwa` robada del superadmin no debe bastar para ordenarlo. Las Ejecuciones de un Destino que ya lleva el volcado en su perfil no la piden.

## Consecuencias
- Positivas:
  - En el disco no hay claves, Sesiones, refresh tokens, hashes de contraseña ni secretos de canales: perder el disco no da acceso al servidor, ni a los webhooks del usuario, ni a ataques de diccionario sin conexión.
  - La reconstrucción es un comando reanudable y probado de extremo a extremo (ADR-0017, «Recuperación»).
  - Los tests impiden que un módulo añada un secreto nuevo, o una referencia a una tabla excluida, sin clasificarlo.
- Negativas:
  - Tras reconstruir, todos los usuarios necesitan una Invitación de restablecimiento (el superadmin, la recuperación fuera de banda); los Dispositivos se revinculan; los Tokens y las conexiones de IA se emiten de nuevo; los webhooks y Web Push se configuran otra vez; los Destinos de export se reactivan a mano.
  - La imagen del servidor gana el cliente de PostgreSQL (`pg_dump`, `pg_restore`) y hay que mantener su versión mayor alineada con la de la imagen de PostgreSQL.
  - Un volcado largo retiene el horizonte de VACUUM; se acota con `DumpMaxDuration`.
- Implementación: [replication.md §7 y §8](../modules/replication.md#7-volcado-de-la-base-de-datos), [identity.md §17](../modules/identity.md#17-ampliaciones-de-e10) e issues 0358, 0359, 0363, 0365, 0370–0373 y 0398.
