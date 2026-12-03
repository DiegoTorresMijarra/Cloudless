---
id: 0406
titulo: Excluir del volcado los secretos de la réplica y clasificar sus columnas
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0042, ADR-0043, ADR-0048]
depende_de: [0359, 0400]
estado: pendiente
---

## Contexto
ADR-0042 reservaba para E11 la fila «Secretos de Destinos remotos: excluida». Las credenciales S3 y la clave maestra están protegidas con Data Protection, cuyo anillo no viaja. Ver [replication-s3.md §8](../../docs/modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave).

## Alcance
- `IDumpExclusionContribution` de Replication: `ReplicationTargetSecret` **excluida** (motivo: credenciales y clave maestra protegidas con el anillo).
- Columnas permitidas con su criterio de [ADR-0048](../../docs/adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md) y su justificación: `S3TargetSettings.KeyId` (C3: número de la clave, no la clave), `S3TargetSettings.KeyCheck` (C5: 16 bytes de un HMAC, no invertible) y `S3TargetSettings.CredentialsRejectedSince` (C3: fecha; no contiene credenciales; auditoría de coherencia, 2026-11-24).
- Comprobar que ninguna tabla incluida tiene una clave foránea hacia `ReplicationTargetSecret` (la relación va al revés).
- Las tablas `Replica*` viajan enteras (sin columnas sensibles).

## Fuera de alcance
- Los pasos de reinicio de los Destinos S3 (0426).

## Criterios de aceptación
```gherkin
Escenario: secretos fuera del volcado
  Dado un Destino S3 con credenciales y clave guardadas
  Cuando se hace un volcado de servidor completo
  Entonces la tabla ReplicationTargetSecret existe vacía en el volcado

Escenario: columna sin clasificar
  Dado una columna nueva "ProviderTokenHash" en S3TargetSettings sin clasificar
  Cuando se ejecutan los tests del catálogo
  Entonces fallan

Escenario: estado de réplica en el volcado
  Cuando se restaura el volcado
  Entonces ReplicaObject, ReplicaNode y ReplicaCommit están completos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los tres tests del catálogo de 0359 sobre los modelos de E11; `pg_dump` con la exclusión |

## Notas de diseño
- El dato del kit no está en ninguna tabla.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
