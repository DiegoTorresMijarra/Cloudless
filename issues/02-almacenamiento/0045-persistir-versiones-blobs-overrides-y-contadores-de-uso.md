---
id: 0045
titulo: Persistir Versiones, índice de Blobs, overrides de versionado, cuotas y contadores de uso
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0006]
depende_de: [0042, 0044]
estado: pendiente
---

## Contexto
ADR-0004 guarda `Node → FileVersion → Blob(hash)` en PostgreSQL y exige integridad transaccional entre la Versión y la referencia al Blob. Este issue crea las tablas y los repositorios del resto del modelo de [storage.md §2.1](../../docs/modules/storage.md#21-agregados-y-tablas).

## Alcance
- Puertos `IFileVersionRepository`, `INodeVersioningOverrideRepository`, `IBlobIndex` (sin las operaciones de GC, que llegan en 0063), `IUsageCounterStore` e `IUserQuotaRepository` (firmas de §3.1).
- Migración con `FileVersion`, `Blob`, `NodeVersioningOverride`, `UserQuota` y `UsageCounter`.
- Índice único parcial "como mucho una `IsCurrent` por `NodeId`"; índices por `BlobHash` y por `UploadedByUserId`.
- Estados del Blob `Pending`, `Present` y `Deleting` y columnas `ReservedAt` y `DeletingSince` (se fija en toda transición a `Deleting`).
- `LockManyAsync` (varias filas de Blob en orden de hash, orden global de storage.md §6.4); los contadores se bloquean en orden de (`ScopeType`, `ScopeId`).
- `IBlobIndex.ReserveAsync` (antes del PUT, con la fila bloqueada: sin fila → `Pending`; `Pending` → renueva `ReservedAt`; `Present` → `AlreadyPresent` y limpia `OrphanedAt`; `Deleting` → `Unavailable`) y `ConfirmAsync` (después del PUT: `Pending`/`Present` → `Present` y limpia `OrphanedAt`; sin fila o `Deleting` → `Unavailable`; **nunca inserta**), `LockAsync` (`SELECT … FOR UPDATE`), `AddReferenceAsync` (`RefCount++`, `OrphanedAt = null`) y `RemoveReferenceAsync`.
- `IUsageCounterStore.TryAddAsync` como actualización condicional atómica (`UPDATE … SET UsedBytes = UsedBytes + @d WHERE … AND (@quota IS NULL OR UsedBytes + @d <= @quota) RETURNING …`), `SubtractAsync` y `RecomputeAsync` (suma de `FileVersion.Size`).
- `FindNearestAsync` del override por `NodeClosure` (ancestro más cercano).

## Fuera de alcance
- Mark, sweep y objetos sueltos (0063). Tablas de miniaturas (0066). Casos de uso.

## Criterios de aceptación
```gherkin
Escenario: una sola Versión actual por File
  Dado un File con una Versión actual
  Cuando se intenta guardar otra Versión actual sin desmarcar la anterior
  Entonces la base de datos la rechaza

Escenario: reservar un Blob ya presente
  Dado un Blob H en estado Present
  Cuando se llama a ReserveAsync con H
  Entonces devuelve AlreadyPresent y no duplica la fila

Escenario: reservar un Blob que se está borrando
  Dado un Blob H en estado Deleting
  Cuando se llama a ReserveAsync con H
  Entonces devuelve Unavailable

Escenario: confirmar sin reserva
  Dado que no existe fila para el Blob H (o está en Deleting)
  Cuando se llama a ConfirmAsync con H
  Entonces devuelve Unavailable y no inserta ninguna fila

Escenario: reservar y confirmar
  Dado que no existe fila para el Blob H
  Cuando se llama a ReserveAsync y después a ConfirmAsync
  Entonces la fila pasa de Pending a Present

Escenario: contador sin superar la cuota con commits concurrentes
  Dado un contador con cuota de 100 bytes y 0 usados
  Cuando 20 transacciones concurrentes intentan sumar 10 bytes cada una
  Entonces exactamente 10 lo consiguen, las demás reciben Exceeded y el uso final es 100

Escenario: override más cercano
  Dado overrides en /A y en /A/B
  Cuando se busca el más cercano para /A/B/C
  Entonces se obtiene el de /A/B

Escenario: deriva corregida
  Dado un contador de Espacio con 50 bytes y Versiones que suman 70
  Cuando se llama a RecomputeAsync
  Entonces el contador queda en 70 y devuelve una deriva de 20

Escenario: reservar un Blob huérfano lo protege
  Dado un Blob H Present con OrphanedAt hace 8 días
  Cuando se llama a ReserveAsync con H
  Entonces devuelve AlreadyPresent y OrphanedAt queda vacío

# Sin principal: el caso de permiso denegado no aplica a este issue.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Repositorios con PostgreSQL (Testcontainers): restricciones, bloqueo de filas de Blob, actualización condicional del contador bajo concurrencia, override más cercano |

## Notas de diseño
- `RefCount` se mantiene en la misma transacción que la Versión, pero el GC no se fía de él (0063).
- `Blob.EncryptionInfo` se crea como columna nula reservada (ADR-0014).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
