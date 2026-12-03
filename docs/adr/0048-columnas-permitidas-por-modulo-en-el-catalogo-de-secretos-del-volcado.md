# ADR-0048: Columnas permitidas por módulo en el catálogo de secretos del volcado

- Estado: Aceptado (decisión del usuario D3 del 2026-11-24, auditoría de coherencia del proyecto: se mantienen los patrones estrictos y cada módulo declara sus columnas permitidas con justificación; la forma de la aportación, los criterios de admisión y la clasificación de cada columna son propuesta del agente)
- Fecha: 2026-11-24
- Complementa a [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (no lo sustituye ni cambia su decisión) y **corrige una afirmación de su punto 2**: «Las tablas de Storage, Authorization, Backup, Ingest, Approvals (`ApprovalRequest`), Audit, Settings y Replication no tienen columnas con nombre de secreto». Relacionado con [ADR-0046](0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)

## Contexto y problema
[ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) blinda el catálogo de exclusiones del volcado con un test que recorre los modelos de EF Core. El test falla si una columna con nombre de secreto no está en una tabla excluida ni en la lista explícita de permitidas. Los patrones son `*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*` y `*Credential*`.

ADR-0042 afirma además que las tablas de Storage, Authorization, Backup, Ingest, Approvals, Audit, Settings y Replication no tienen columnas con nombre de secreto. No es cierto: la auditoría de coherencia del 2026-11-24 (hallazgo I1) encontró columnas como `FileVersion.BlobHash`, `Upload.GrantKey`, `ApprovalRequest.ParamsHash`, `NoticeSource.SourceKey`, `BackupRunEntry.NormalizedKey` o `DeviceExportVolume.VolumeKey`. Ninguna es un secreto, pero todas casan con los patrones. El issue 0359 solo preveía columnas permitidas para Identity y Replication, así que el test fallaría desde el primer día.

Decisión del usuario (D3, 2026-11-24): **se mantienen los patrones estrictos** y **cada módulo declara sus columnas permitidas**, con una justificación por columna, mediante `IDumpExclusionContribution`. El issue 0359 enumera las aportaciones de cada módulo.

## Opciones consideradas
- **A.** Relajar los patrones (por ejemplo, quitar `*Key*` y `*Hash`): menos falsos positivos, pero un secreto nuevo con esos nombres pasaría sin revisión. Descartada por el usuario.
- **B.** Una lista central de columnas permitidas en Replication: concentra en un módulo el conocimiento de las tablas de los demás.
- **C. Cada módulo declara sus columnas permitidas en su propia aportación**, con justificación, y el test las une.

## Decisión
**Opción C.**

1. **Aportación por módulo.** Todos los módulos con tablas en PostgreSQL (Identity, Storage, Authorization y Audit, Backup, Ingest, Approvals, Notifications, Settings y Replication) registran una implementación de `IDumpExclusionContribution`. Un módulo sin columnas que casen con los patrones aporta una lista vacía, para que el test detecte a quien falte. La aportación declara:
   - las **tablas excluidas** con su motivo (como hasta ahora);
   - las **columnas permitidas** de las tablas incluidas: esquema, tabla, columna y **justificación**;
   - las **referencias resueltas** (claves foráneas hacia tablas excluidas) con el paso de reinicio que las arregla, como ya preveía ADR-0042.

   La forma concreta del contrato (por ejemplo, un `DumpAllowedColumn(Schema, Table, Column, Justification)` junto a `DumpExclusion`) la fija [replication.md §3.3](../modules/replication.md#33-fachadas-públicas-devicecloudreplicationcontracts) con el issue 0359 **(propuesta del agente)**.
2. **Criterios de admisión.** Una columna que casa con un patrón solo se admite si cumple uno de estos criterios y su justificación lo dice:
   - **C1. Hash de contenido**: SHA-256 de un Blob o de unos datos que el volcado ya lleva en claro. No revela nada que no esté en el disco.
   - **C2. Clave natural, de agregación o de deduplicación**: texto derivado de identificadores o nombres que también viajan, sin valor como credencial.
   - **C3. Identificador de otra entidad**: el nombre lleva `Key`, `Token` o `Credential`, pero el valor es un id. Si apunta a una tabla excluida, además es una referencia resuelta.
   - **C4. Huella no invertible de un secreto de alta entropía** (256 bits, o un PBKDF2 de él) que el paso de reinicio revoca o invalida. Ya era la regla de ADR-0042 para `Token`, `Invitation` y `oidc_applications`.
   - **C5. Dato público o de comprobación**: no permite descifrar ni autenticar (claves públicas, comprobaciones truncadas de un HMAC).

   Un hash de un secreto **corto** o invertible por fuerza bruta (como `DeviceLinkCode.CodeHash`) no se admite: su tabla se excluye. Un valor protegido con Data Protection (`*Protected`) nunca se admite.
3. **Clasificación inicial** (comprobada contra el modelo de datos de cada documento de módulo el 2026-11-24). La lista definitiva es la que aporta cada módulo y prueba 0359:

   | Módulo | Tabla.columna | Criterio | Justificación |
   |---|---|---|---|
   | Identity | `Token.SecretHash` | C4 | SHA-256 de un secreto de 256 bits; los Tokens se revocan al restaurar (ADR-0042) |
   | Identity | `Invitation.TokenHash` | C4 | Igual; las Invitaciones vigentes se invalidan al restaurar (ADR-0042) |
   | Identity | `oidc_applications.ClientSecret` | C4 | PBKDF2 de un secreto de 256 bits (Q118); el kit de recuperación recomienda rotarlo (ADR-0042) |
   | Identity | `oidc_applications.ConcurrencyToken`, `oidc_scopes.ConcurrencyToken` | C3 | Marca de concurrencia optimista de OpenIddict, sin valor como credencial. Se confirma contra el modelo real de OpenIddict en 0359 |
   | Identity | `oidc_applications.JsonWebKeySet` | C5 | Claves **públicas** de un cliente, si las registrara; el proyecto no las usa. Se confirma contra el modelo real en 0359 |
   | Identity | `Device.CredentialId` | C3 | Id de la Sesión `Device` en `oidc_authorizations` (excluida); referencia resuelta: el paso de reinicio la pone a `null` (ADR-0042) |
   | Storage | `Blob.Hash`, `FileVersion.BlobHash`, `Thumbnail.BlobHash`, `Thumbnail.ThumbBlobHash`, `ThumbnailTask.BlobHash`, `StrayObject.Hash` | C1 | SHA-256 del contenido de un Blob; los Blobs viajan en claro en el mismo export |
   | Backup | `BackupRunBatch.RequestHash` | C1 | SHA-256 del cuerpo canónico de un lote del manifiesto, para la idempotencia; el lote no lleva secretos |
   | Backup | `BackupRunEntry.NormalizedKey` | C2 | Ruta normalizada (origen y segmentos) para la unicidad; la ruta viaja en `RelativePath` |
   | Ingest | `Upload.GrantKey` | C2 | `EntryId` de Backup (más el intento en un `replan`), para la idempotencia del registro |
   | Ingest | `Upload.StagingKey` | C3 | Nombre del fichero de staging en el disco del servidor; el staging no viaja |
   | Ingest | `Upload.FinalizeToken` | C3 | Identificador del *lease* de la finalización, interno del servidor y que nunca recibe un cliente; los pasos de reinicio caducan las subidas (ADR-0042) |
   | Approvals | `ApprovalRequest.ParamsHash` | C1 | SHA-256 de `ParamsJson`, que viaja en la misma fila |
   | Approvals | `ApprovalRequest.RequesterCredentialId` | C3 | Id del Token o de la concesión de cliente que pidió la solicitud; no es la credencial |
   | Audit | `audit_entries.AggregationKey` | C2 | Clave de agregación de entradas repetidas (authorization.md §8.3 y §8.5) |
   | Notifications | `Notice.GroupKey` | C2 | Clave de agregación de avisos (notifications.md §7.4) |
   | Notifications | `NoticeSource.SourceKey` | C2 | Clave del hecho de origen por destinatario (tipo, ids y usuario) |
   | Settings | `Setting.Key` | C2 | Nombre del ajuste de negocio; los ajustes de negocio no son secretos (los de infraestructura solo están en el entorno, ADR-0029) |
   | Replication | `DeviceExportVolume.VolumeKey` | C2 | Identificador de un volumen que informa el agente PC |
   | Replication | `S3TargetSettings.KeyId` | C3 | Número de la clave maestra, no la clave (ADR-0043) |
   | Replication | `S3TargetSettings.KeyCheck` | C5 | Comprobación de 128 bits de un HMAC, no invertible (ADR-0043, replication-s3.md §8) |
   | Replication | `S3TargetSettings.CredentialsRejectedSince` | C3 | Fecha desde la que el proveedor rechaza las credenciales; no las contiene |

   Las tablas excluidas que ya clasificó ADR-0042 (`UserCredential`, `DeviceLinkCode`, `ReauthenticationProof`, `LoginLockout`, `oidc_tokens`, `oidc_authorizations`, el anillo y las claves de OpenIddict, `VapidKey`, `WebPushSubscription`, `WebhookChannel`, `ConfirmationNonce` y `ReplicationTargetSecret`) no necesitan columnas permitidas: sus columnas no viajan. En el modelo de datos actual no hay más columnas que casen con los patrones.
4. **Columnas nuevas.** Un issue que añade una columna que casa con un patrón la clasifica en la aportación de su módulo y en su documento de módulo, con su criterio y su justificación. No hace falta un ADR nuevo si encaja en C1–C5. Si no encaja, la tabla se excluye o se abre una pregunta al usuario.
5. **Tests.** Siguen los tres de ADR-0042, con la regla de que una columna permitida sin justificación también hace fallar el test. El issue 0359 los aplica a las aportaciones de todos los módulos.

## Consecuencias
- Positivas:
  - El test del catálogo puede pasar desde el primer día sin relajar los patrones.
  - Cada módulo responde de sus propias columnas, con una justificación revisable.
  - Un secreto nuevo con un nombre sospechoso sigue sin poder entrar en silencio.
- Negativas:
  - Cada módulo con tablas tiene que registrar una aportación, aunque sea vacía.
  - Las columnas de OpenIddict dependen de su modelo y se confirman al implementar 0359.
- Implementación: [replication.md §3.3 y §7.2](../modules/replication.md#72-cómo), [identity.md §17.1](../modules/identity.md#171-tablas-de-identity-en-el-volcado), los documentos de módulo de Storage, Authorization, Backup, Ingest, Approvals, Notifications y Settings, y el issue 0359 (el PR 2 del plan de la auditoría lo propaga).
