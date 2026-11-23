---
id: 0359
titulo: Catalogar por columna las tablas con secretos de cada módulo y excluirlas del volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0008, ADR-0038]
depende_de: [0022, 0270, 0313, 0350]
estado: pendiente
---

## Contexto
Decisión del usuario (Q28): el volcado excluye las claves de OpenIddict y el anillo de Data Protection; en el disco no queda ningún secreto. En la revisión del PR #22 (U1, resuelve Q127) se excluyen también los hashes de contraseña. La clasificación de cada tabla y columna está en [ADR-0042](../../docs/adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md).

## Alcance
- `IDumpExclusionContribution` en `Replication.Contracts`, con tres listas por módulo: **tablas excluidas** (con su motivo), **columnas permitidas** de tablas incluidas (con su justificación por columna) y **referencias resueltas** (clave foránea de una tabla incluida a una excluida, con el paso de reinicio que la arregla).
- Contribuciones:
  - Identity: excluidas el anillo, las claves de OpenIddict, `oidc_tokens`, `oidc_authorizations`, `UserCredential` (todos los `Kind`), `DeviceLinkCode`, `ReauthenticationProof` y `LoginLockout`; permitidas `Token.SecretHash`, `Token.Prefix`, `Invitation.TokenHash` y `oidc_applications.ClientSecret`; referencia resuelta `Device.CredentialId`.
  - Notifications: excluidas `VapidKey`, `WebPushSubscription` y `WebhookChannel`.
  - Approvals: excluida `ConfirmationNonce`.
- Catálogo agregado en el Host (`IDumpExclusionCatalog`) con los nombres reales de esquema, tabla y columna de EF Core.
- **Tests de catálogo**:
  - falla si una columna con nombre de secreto (`*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*`, `*Credential*`) no está en una tabla excluida ni en la lista de columnas permitidas;
  - falla si una exclusión o una permitida apunta a algo que no existe;
  - falla si una **clave foránea** de una tabla incluida apunta a una excluida sin estar en las referencias resueltas.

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

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
