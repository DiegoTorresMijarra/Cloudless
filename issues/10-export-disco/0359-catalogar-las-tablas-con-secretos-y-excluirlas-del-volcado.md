---
id: 0359
titulo: Catalogar por columna las tablas con secretos de cada módulo y excluirlas del volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0048, ADR-0008, ADR-0038]
depende_de: [0022, 0089, 0106, 0107, 0136, 0270, 0313, 0350]
estado: pendiente
---

## Contexto
Decisión del usuario (Q28): el volcado excluye las claves de OpenIddict y el anillo de Data Protection; en el disco no queda ningún secreto. En la revisión del PR #22 (U1, resuelve Q127) se excluyen también los hashes de contraseña. La clasificación de cada tabla y columna está en [ADR-0042](../../docs/adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md).

> **Nota de cambio (auditoría de coherencia, 2026-11-24; decisión del usuario D3, [ADR-0048](../../docs/adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md))**: se mantienen los patrones estrictos y **todos los módulos con tablas** aportan su `IDumpExclusionContribution`, aunque sea vacía, con sus columnas permitidas y su justificación por columna (criterios C1–C5 de ADR-0048). Antes solo aportaban Identity, Notifications y Approvals, y el test habría fallado desde el primer día con columnas como `FileVersion.BlobHash` o `Upload.GrantKey` (hallazgo I1).

## Alcance
- `IDumpExclusionContribution` en `Replication.Contracts`, con tres listas por módulo: **tablas excluidas** (con su motivo), **columnas permitidas** de tablas incluidas (con su justificación por columna) y **referencias resueltas** (clave foránea de una tabla incluida a una excluida, con el paso de reinicio que la arregla).
- Contribuciones (todas las de E1–E10; las de E11 las añade 0406). Cada columna permitida lleva su criterio de ADR-0048 y su justificación:
  - **Identity**: excluidas el anillo, las claves de OpenIddict, `oidc_tokens`, `oidc_authorizations`, `UserCredential` (todos los `Kind`), `DeviceLinkCode`, `ReauthenticationProof` y `LoginLockout`. Permitidas:
    - `Token.SecretHash` y `Invitation.TokenHash` (C4: SHA-256 de un secreto de 256 bits; revocados o invalidados al restaurar);
    - `oidc_applications.ClientSecret` (C4: PBKDF2 de un secreto de 256 bits, Q118);
    - `oidc_applications.ConcurrencyToken` y `oidc_scopes.ConcurrencyToken` (C3: marca de concurrencia optimista);
    - `oidc_applications.JsonWebKeySet` (C5: claves públicas de cliente; el proyecto no las usa);
    - `Device.CredentialId` (C3; además, referencia resuelta: el paso de reinicio la pone a `null`).
  - **Storage**: permitidas `Blob.Hash`, `FileVersion.BlobHash`, `Thumbnail.BlobHash`, `Thumbnail.ThumbBlobHash`, `ThumbnailTask.BlobHash` y `StrayObject.Hash` (C1: SHA-256 de Blobs que viajan en el mismo export).
  - **Authorization y Audit**: permitida `audit_entries.AggregationKey` (C2: clave de agregación).
  - **Backup**: permitidas `BackupRunBatch.RequestHash` (C1: SHA-256 del cuerpo canónico de un lote) y `BackupRunEntry.NormalizedKey` (C2: ruta normalizada).
  - **Ingest**: permitidas `Upload.GrantKey` (C2: `EntryId` y el intento), `Upload.StagingKey` (C3: nombre del fichero de staging, que no viaja) y `Upload.FinalizeToken` (C3: identificador interno del *lease*; las subidas caducan al restaurar).
  - **Approvals**: excluida `ConfirmationNonce`. Permitidas `ApprovalRequest.ParamsHash` (C1: SHA-256 de `ParamsJson`) y `ApprovalRequest.RequesterCredentialId` (C3: id del Token o de la concesión).
  - **Notifications**: excluidas `VapidKey`, `WebPushSubscription` y `WebhookChannel`. Permitidas `Notice.GroupKey` y `NoticeSource.SourceKey` (C2: claves de agregación y de deduplicación).
  - **Settings**: permitida `Setting.Key` (C2: nombre del ajuste de negocio, que no es secreto).
  - **Replication** (E10): permitida `DeviceExportVolume.VolumeKey` (C2: identificador del volumen que informa el agente).
- **Verificación explícita de OpenIddict**: las columnas de `oidc_applications` y `oidc_scopes` de ADR-0048 salen del modelo publicado de OpenIddict y no se han comprobado contra la versión fijada en el CPM. El test de catálogo las lista desde el modelo de EF Core real; si difieren (otra columna que case con los patrones, o alguna que no exista), se corrige la aportación de Identity con su criterio y se anota en el PR. ADR-0048 no se edita: su tabla es el inventario inicial.
- Catálogo agregado en el Host (`IDumpExclusionCatalog`) con los nombres reales de esquema, tabla y columna de EF Core.
- **Tests de catálogo**:
  - falla si una columna con nombre de secreto (`*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*`, `*Credential*`) no está en una tabla excluida ni en la lista de columnas permitidas;
  - falla si una exclusión o una permitida apunta a algo que no existe;
  - falla si una **clave foránea** de una tabla incluida apunta a una excluida sin estar en las referencias resueltas;
  - falla si una columna permitida no tiene justificación (ADR-0048);
  - falla si un módulo con tablas en PostgreSQL no registra su aportación.

## Fuera de alcance
- Ejecutar `pg_dump` (0363) y los pasos de reinicio (0372, 0398).

## Criterios de aceptación
```gherkin
Escenario: catálogo completo
  Dados los modelos de todos los módulos
  Cuando corren los tests de catálogo
  Entonces toda columna con nombre de secreto está clasificada y no hay claves foráneas sin resolver

Escenario: contraseñas excluidas
  Cuando se calcula la lista de exclusiones
  Entonces contiene UserCredential, sea cual sea su Kind

Escenario: columnas con nombre de secreto que no lo son
  Dados FileVersion.BlobHash, Upload.GrantKey, ApprovalRequest.ParamsHash y NoticeSource.SourceKey
  Cuando corren los tests de catálogo
  Entonces pasan, porque cada una está en la aportación de su módulo con su justificación

Escenario: error, permitida sin justificación
  Dada una columna permitida con la justificación vacía
  Cuando corren los tests
  Entonces fallan nombrando el módulo y la columna

Escenario: error, módulo sin aportación
  Dado un módulo con tablas en PostgreSQL que no registra IDumpExclusionContribution
  Cuando corren los tests
  Entonces fallan nombrando el módulo

Escenario: secreto nuevo sin clasificar
  Dado un módulo que añade la columna "ApiKeyProtected" en una tabla incluida
  Cuando corren los tests
  Entonces fallan nombrando la tabla y la columna

Escenario: clave foránea a una tabla excluida
  Dada una columna nueva de una tabla incluida con FK a oidc_authorizations, fuera de las referencias resueltas
  Cuando corren los tests
  Entonces fallan

Escenario: error, exclusión huérfana
  Dada una exclusión de una tabla renombrada
  Cuando corren los tests
  Entonces fallan

Escenario: permiso denegado, el anillo nunca se incluye
  Cuando se intenta quitar por configuración el anillo o las claves de OpenIddict de la lista
  Entonces no es posible: la lista no es configurable
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Tests de catálogo con los modelos de EF Core reales |
| Unidad | Agregación de contribuciones y nombres |

## Notas de diseño
- Las tablas sin columnas sensibles viajan enteras; el test lo comprueba, no hace falta enumerarlas.
- `Token.Prefix` ya no figura entre las permitidas: no casa con ningún patrón (auditoría de coherencia, 2026-11-24).
- Las aportaciones de Audit, Backup, Ingest y Settings exigen que sus tablas existan: por eso 0359 depende también de 0089, 0106, 0107 y 0136 (auditoría de coherencia, 2026-11-24, I1). Storage y Approvals ya los cubrían los prerrequisitos de la fase B de E10.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
