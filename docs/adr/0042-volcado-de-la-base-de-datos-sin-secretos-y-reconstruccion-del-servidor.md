# ADR-0042: Volcado de la base de datos sin secretos y reconstrucción del servidor desde un export

- Estado: Aceptado (la exclusión de las claves y su consecuencia son decisión del usuario del 2026-11-23; la clasificación del resto de tablas y la reautenticación para el volcado son propuesta del agente)
- Fecha: 2026-11-23
- Complementa a [ADR-0019](0019-export-disco-externo.md), [ADR-0008](0008-identidad-puerto-openiddict.md) y [ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) (no los sustituye ni cambia su decisión). Resuelve lo que [Q28](../research/04-handoff-especificador.md#preguntas-abiertas) dejó a E10

## Contexto y problema
[ADR-0019](0019-export-disco-externo.md) incluye en el export de «servidor completo» un volcado de PostgreSQL (`db-dump/`) que «permite reconstruir un servidor tal cual». [ADR-0004](0004-versionado-en-dominio-cas.md) lo exige: sin la base de datos, los Blobs no tienen nombre. Con [Q28](../research/04-handoff-especificador.md#preguntas-abiertas) las claves de firma y cifrado de OpenIddict y el anillo de Data Protection viven en PostgreSQL, y E10 tenía que decidir si el volcado las excluye o las cifra. Varios módulos guardan además secretos protegidos con ese anillo (secretos HMAC y URLs de webhooks, claves VAPID, suscripciones Web Push) o valores de un solo uso. El export de E10 va **en claro** (decisión del usuario): lo que se escriba en el disco lo puede leer quien lo tenga.

Decisiones del usuario (2026-11-23):
- El volcado **excluye** las claves de OpenIddict y el anillo de Data Protection. Al restaurar se **regeneran**, con estas consecuencias: Sesiones, refresh tokens y Tokens (`dc_ai_`, `dc_ak_`) revocados o inválidos; Dispositivos que deben revincularse; secretos de canales de avisos y suscripciones Web Push que se reintroducen o renuevan; cursores opacos inválidos. **En el disco no queda ningún secreto.** El agente revisa el resto de tablas con secretos y decide cada una.
- E10 especifica y **prueba** la reconstrucción de un servidor desde un export completo con volcado; el import de exports parciales con historial es del módulo Migration (MVP+1).

## Opciones consideradas
- **A.** Volcado completo cifrado con una clave del kit de recuperación: deja secretos en el disco (cifrados) y una clave más que custodiar; el export de E10 es en claro.
- **B. Volcado sin las tablas que guardan secretos**, con un catálogo cerrado por módulo, y un paso de reinicio al restaurar que deja coherente lo que dependía de ellas.
- **C.** Volcado completo en claro: incumple la decisión del usuario.

## Decisión
**Opción B.**

1. **Volcado**: `pg_dump` en formato *custom*, desde la instantánea de la Ejecución de export (`--snapshot`, la misma con la que se hace el inventario de Blobs), con `--exclude-table-data` para las tablas del **catálogo de exclusiones**. El esquema de esas tablas sí va (la restauración crea las tablas vacías).
2. **Catálogo de exclusiones**: cada módulo declara sus tablas con secretos con `IDumpExclusionContribution` (tabla y motivo). Un test recorre los modelos de EF Core de todos los módulos y **falla** si una columna cuyo nombre indica un secreto (`*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*`) no está en una tabla excluida ni en la lista de **incluidas con justificación** de abajo. Clasificación inicial:

   | Tabla | Qué guarda | Decisión | Por qué |
   |---|---|---|---|
   | Anillo de Data Protection (Identity, 0022) | Claves maestras | **Excluida** | Decisión del usuario |
   | Claves de firma y cifrado de OpenIddict (Identity, 0022) | Claves privadas | **Excluida** | Decisión del usuario |
   | `oidc_tokens` y `oidc_authorizations` (Identity) | Refresh tokens, códigos y Sesiones | **Excluida** | Las Sesiones quedan revocadas (decisión del usuario); no hay nada que conservar |
   | `DeviceLinkCode` (Identity) | Hash de un código **corto** | **Excluida** | Un código corto se puede recuperar de su hash por fuerza bruta; caduca en minutos |
   | `ReauthenticationProof` (Identity, ADR-0037) | Hash de pruebas `dc_rp_` | **Excluida** | Vida de 5 minutos; no tiene sentido tras restaurar |
   | `UserCredential` (Identity) | Hash Argon2id de la contraseña | **Incluida** (provisional, [Q127](../research/04-handoff-especificador.md#preguntas-abiertas)) | Es un verificador, no una credencial: sin él nadie podría iniciar sesión en el servidor reconstruido. Su riesgo es un ataque de diccionario sin conexión, mitigado por Argon2id y la política NIST; el disco ya contiene todos los ficheros en claro |
   | `Token`, `Invitation` (Identity) | SHA-256 de 256 bits aleatorios | **Incluida**; al restaurar, Tokens revocados e Invitaciones invalidadas | El hash de un secreto de 256 bits no se puede invertir; se conserva el historial y la auditoría |
   | `oidc_applications` (Identity) | Clientes OAuth; hash PBKDF2 del secreto de los confidenciales (Q118) | **Incluida** | Mismo motivo; el kit de recuperación recomienda rotar esos secretos |
   | `VapidKey`, `WebPushSubscription`, `WebhookChannel` (Notifications) | Clave VAPID privada; *endpoints* y claves de suscripción; URL, token de ntfy y secreto HMAC | **Excluida** | Secretos protegidos con el anillo; además, la URL de un webhook es un secreto (ADR-0038) |
   | `ConfirmationNonce` (Approvals) | Tokens de confirmación de MRTR ya canjeados | **Excluida** | Firmados con claves que se regeneran |
   | Secretos de Destinos remotos (Replication, E11) | Credenciales de nubes | **Excluida** (la añade E11) | Mismo motivo |
   | Resto (Storage, Authorization, Backup, Ingest, Approvals, Audit, Settings, Replication) | Sin secretos | Incluida | `ClientPath` de los Jobs, nombres y auditoría son datos del usuario, como sus ficheros |

3. **Coherencia con los Blobs**: el volcado y el inventario salen de la **misma instantánea**; el volcado se escribe como temporal y solo se coloca en `db-dump/` al **confirmar** la Ejecución, cuando todos los Blobs que referencia están en el disco (árbol, `versions/` o papelera del disco). La purga de la papelera del disco nunca borra un Blob que referencie el volcado confirmado. Con perfil «solo la Versión actual», el volcado referencia Versiones cuyo contenido no viaja: la reconstrucción las descarta (punto 5) y lo avisa.
4. **Versiones de PostgreSQL**: el servidor lleva `pg_dump`/`pg_restore` de la **misma versión mayor** que la imagen de PostgreSQL del despliegue; el export se niega si `pg_dump` es de una versión mayor anterior a la del servidor (`dump_tool_too_old`). `dump-info.json` registra las versiones de PostgreSQL, de `pg_dump`, de la aplicación y la última migración de cada esquema.
5. **Reconstrucción** (`devicecloud-server restore-from-export <ruta>`, comando del contenedor como `identity recover`): exige base de datos y almacén de Blobs vacíos; valida formato, manifiesto, suma del volcado y versiones (rechaza un volcado de una versión de la aplicación **posterior**); restaura con `pg_restore`; aplica las migraciones pendientes; importa cada Blob desde el disco comprobando su SHA-256; descarta las Versiones cuyo Blob no está (y los `File` que se quedan sin ninguna) y recalcula los contadores; ejecuta los **pasos de reinicio** que aporta cada módulo (`IPostRestoreStep`): Tokens revocados, Dispositivos en `relink_required`, Invitaciones invalidadas, solicitudes de aprobación caducadas, Ejecuciones de backup y de export interrumpidas, reservas liberadas, subidas caducadas, canales webhook desactivados (`secret_unreadable`), canales Web Push borrados, miniaturas reencoladas. El anillo, las claves de OpenIddict y las claves VAPID se generan en el primer arranque, como en una instalación nueva. Se audita `replication.restore.completed`.
6. **Reautenticación para el volcado** (propuesta del agente, que el usuario pidió decidir): registrar un Destino con volcado, activarlo en uno existente, lanzar una Ejecución que lo añade al perfil o adoptar un disco con volcado exige una **prueba de reautenticación** de Identity ([ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)) con el propósito nuevo `export_dump`. Motivo: el volcado saca de la máquina datos que ninguna API expone (hashes de contraseñas, la auditoría completa, la configuración), así que una Sesión `Pwa` robada del superadmin no debe bastar para ordenarlo. Las Ejecuciones de un Destino que ya lleva el volcado en su perfil no la piden.

## Consecuencias
- Positivas:
  - En el disco no hay claves, Sesiones, refresh tokens ni secretos de canales: perder el disco no da acceso al servidor ni a los webhooks del usuario.
  - La reconstrucción es un comando probado de extremo a extremo (ADR-0017, «Recuperación»).
  - Un test impide que un módulo añada un secreto nuevo sin clasificarlo.
- Negativas:
  - Tras reconstruir, todos los usuarios vuelven a iniciar sesión; los Dispositivos se revinculan; los Tokens y las conexiones de IA se emiten de nuevo; los webhooks y Web Push se configuran otra vez.
  - Los hashes de contraseña sí viajan (Q127): quien robe el disco puede intentar un ataque de diccionario sin conexión. Se recomienda cifrar el volumen.
  - La imagen del servidor gana el cliente de PostgreSQL (`pg_dump`, `pg_restore`) y hay que mantener su versión mayor alineada con la de la imagen de PostgreSQL.
- Implementación: [replication.md §7 y §8](../modules/replication.md#7-volcado-de-la-base-de-datos), [identity.md §17](../modules/identity.md#17-ampliaciones-de-e10) e issues 0358, 0359, 0363, 0365 y 0370–0373.
