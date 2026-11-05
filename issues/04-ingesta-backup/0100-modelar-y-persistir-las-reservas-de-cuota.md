---
id: 0100
titulo: Modelar y persistir las reservas de cuota en Storage
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0006, ADR-0013]
depende_de: [0045, 0056]
estado: pendiente
---

## Contexto
Decisión del usuario para E4: **plan completo + reserva**. Al cerrar el plan de una Ejecución, el servidor reserva en los contadores del Espacio y del usuario los bytes que hay que subir o enlazar, hasta que se crea cada Versión o la Ejecución termina o caduca. Eso amplía el modelo de cuotas de E2 (storage.md §2.6). Este issue pone el modelo, la tabla y la nueva regla de admisión; la fachada y el consumo llegan en 0101. Ver [storage.md §2.7](../../docs/modules/storage.md#27-reservas-de-cuota-e4) y [backup.md §2.5](../../docs/modules/backup.md#25-reserva-de-cuota).

## Alcance
- Agregado `QuotaReservation` en `Storage.Domain` (`HolderKind`, `HolderId`, `SpaceId`, `UserId`, `ReservedBytes`, `RemainingBytes`, `State{Active|Released}`, `ExpiresAt`, `ReleaseReason`) con sus reglas: `0 ≤ RemainingBytes ≤ ReservedBytes`; consumir como mucho lo que queda; liberar es idempotente; prorrogar nunca mueve `ExpiresAt` hacia atrás; una reserva `Released` no se consume ni se prorroga.
- Columna `UsageCounter.ReservedBytes` y nueva regla de admisión en la aritmética de cuotas del dominio (0042): `UsedBytes + ReservedBytes + delta ≤ QuotaBytes`. Sin cuota (`null`) siempre cabe.
- Tabla `storage.QuotaReservation` con índice único (`HolderKind`, `HolderId`) e índice (`State`, `ExpiresAt`); migración del esquema `storage`.
- Puerto `IQuotaReservationRepository` (storage.md §3.1) y su adaptador EF Core.
- `IUsageCounterStore.TryAddAsync` aplica la regla nueva (las altas de Versión sin reserva y las restauraciones de 0055–0058 ya ven lo reservado).
- `reservedBytes` en las respuestas de `GET /api/me/storage`, `GET /api/spaces/{id}` y `GET /api/admin/users/{id}/storage`.

## Fuera de alcance
- `ReserveQuotaAsync`, el consumo en `CommitVersionAsync` y la liberación (0101). Caducidad, recálculo y eliminación de Espacios (0102). La Ejecución de Backup (0113).

## Criterios de aceptación
```gherkin
Escenario: lo reservado cuenta en la admisión
  Dado un Espacio con cuota 100 MB, 60 MB usados y una reserva Active de 30 MB insertada con IQuotaReservationRepository desde el harness (ReservedBytes del contador = 30 MB)
  Cuando se confirma una Versión de 15 MB sin reserva con CommitVersionAsync
  Entonces el resultado es QuotaExceeded(space) y el uso sigue en 60 MB

Escenario: cabe con lo reservado
  Dado el mismo Espacio
  Cuando se confirma una Versión de 10 MB sin reserva
  Entonces se crea y UsedBytes pasa a 70 MB con ReservedBytes en 30 MB

Escenario: una reserva por titular
  Dado una reserva del titular (BackupRun, R1)
  Cuando se intenta insertar otra con el mismo titular
  Entonces la base de datos la rechaza por el índice único

Escenario: reglas del dominio de la reserva
  Dado una reserva de 100 bytes con 30 restantes
  Cuando se consumen 50 bytes
  Entonces solo se consumen 30, RemainingBytes queda en 0 y la reserva sigue Active

Escenario: error, consumir una reserva liberada
  Dado una reserva Released
  Cuando el dominio intenta consumirla o prorrogarla
  Entonces devuelve NotActive y no cambia nada

Escenario: el uso reservado se ve en la consulta del propio usuario
  Dado "lucia" con 40 MB usados y 10 MB reservados en su contador de usuario
  Cuando llama a GET /api/me/storage
  Entonces la respuesta incluye usedBytes 40 MB y reservedBytes 10 MB

Escenario: permiso denegado al consultar el uso de otro usuario
  Dado "pablo" con rol user
  Cuando llama a GET /api/admin/users/{id}/storage de "lucia"
  Entonces responde 403 user_not_manageable, no expone reservedBytes y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas de `QuotaReservation` (tabla de casos) y la regla de admisión con lo reservado (propiedad: tras una admisión, `UsedBytes + ReservedBytes` nunca supera la cuota) |
| Integración | Migración, índice único por titular, `TryAddAsync` con `ReservedBytes` y commits concurrentes al límite, respuestas REST con `reservedBytes` |

## Notas de diseño
- `ReservedBytes` del contador es la suma de `RemainingBytes` de las reservas `Active` de ese ámbito; el recálculo que lo comprueba llega en 0102.
- Los umbrales del 80 % y del 100 % siguen contando solo `UsedBytes` (decisión local, storage.md §2.7).
- Orden de bloqueos: la reserva va en el nivel 5 bis, después de los contadores ([storage.md §6.4](../../docs/modules/storage.md#64-crear-mover-y-renombrar-nodos)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
