---
id: 0101
titulo: Reservar cuota y consumir la reserva al crear Versiones
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0006, ADR-0013]
depende_de: [0100]
estado: pendiente
---

## Contexto
Backup reserva la cuota al cerrar el plan, e Ingest y Backup la consumen al crear cada Versión. Decisión del usuario: la reserva dura hasta que se crea cada Versión o la Ejecución termina o caduca, y la Ejecución que no cabe entera se rechaza antes de transferir nada. Este issue añade la fachada de reserva a `IStorageIngestion` y el consumo en `CommitVersionAsync`, respetando el orden global de bloqueos. Ver [storage.md §2.7](../../docs/modules/storage.md#27-reservas-de-cuota-e4) y [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C1–C3).

## Alcance
- En `IStorageIngestion`: `ReserveQuotaAsync` (idempotente por titular; bloquea la fila `Space` con `FOR SHARE` y exige `Active`; `Reserved`, `Insufficient` con el déficit por ámbito, `SpaceDeleting` o `Busy`), `ExtendQuotaReservationAsync`, `ReleaseQuotaReservationAsync` **por titular** (idempotente, con motivo; devuelve los bytes que libera, 0 si la reserva ya no estaba `Active`, para la auditoría de Q82 en 0127) y `ListActiveQuotaReservationsAsync`.
- `CommitVersionRequest` añade `QuotaReservationId?` y `ReservedShareBytes`. En el paso 6 de storage.md §6.5: tras bloquear los contadores, bloquea la reserva (nivel 5 bis), consume `min(ReservedShareBytes, RemainingBytes)` si está `Active` y coincide en Espacio y usuario, suma el delta real a `UsedBytes` sin volver a comprobar la parte cubierta y comprueba solo el exceso con la regla de admisión. Si no corresponde o no está `Active`, regla normal. La reserva se lee primero sin bloquear: una de otro Espacio o de otro usuario nunca se bloquea (N15).
- `Unchanged` y `Superseded` no consumen nada.
- Orden: reservar, consumir, prorrogar y liberar bloquean siempre los dos contadores (localizados sin bloquear) antes que la reserva, y la vuelven a comprobar bajo el bloqueo.
- Reintento ante `40P01`/`40001` con `IStorageUnitOfWork` (resultado `Busy`).

## Fuera de alcance
- Caducidad, recálculo y eliminación de Espacios (0102). Quién reserva y cuándo (0113). Test de propiedades con el GC (0129).

## Criterios de aceptación
```gherkin
Escenario: reservar lo que cabe
  Dado un Espacio con cuota 1 GB y 600 MB usados, y "lucia" sin cuota de usuario
  Cuando se llama a ReserveQuotaAsync con 300 MB para el titular (BackupRun, R1)
  Entonces devuelve Reserved y ReservedBytes del contador del Espacio pasa a 300 MB

Escenario: error, la reserva no cabe
  Dado un Espacio con cuota 1 GB y 900 MB usados
  Cuando se llama a ReserveQuotaAsync con 300 MB
  Entonces devuelve Insufficient con scope space, requiredBytes 300 MB, availableBytes 100 MB y missingBytes 200 MB, y no cambia ningún contador

Escenario: reserva idempotente por titular
  Dado una reserva Active de R1
  Cuando se vuelve a llamar a ReserveQuotaAsync para R1
  Entonces devuelve la misma reserva y ReservedBytes no cambia

Escenario: consumir la reserva al crear la Versión
  Dado una reserva de R1 con 300 MB y un Blob H de 100 MB Present
  Cuando se confirma una Versión de 100 MB con QuotaReservationId de R1 y ReservedShareBytes 100 MB
  Entonces UsedBytes sube 100 MB, y ReservedBytes y RemainingBytes bajan 100 MB

Escenario: la parte reservada se respeta aunque baje la cuota (Q80)
  Dado una reserva de R1 con 100 MB y el superadmin que baja la cuota del Espacio por debajo del uso con PUT /api/spaces/{id}/quota
  Cuando se confirma una Versión de 100 MB con su parte de 100 MB
  Entonces se crea la Versión

Escenario: tras liberar se aplica la regla normal
  Dado una reserva de R1 liberada con ReleaseQuotaReservationAsync(BackupRun, R1) y el Espacio sin hueco libre
  Cuando se confirma una Versión con QuotaReservationId de R1
  Entonces el resultado es QuotaExceeded y no cambia nada

Escenario: reserva y commits concurrentes no superan la cuota
  Dado un Espacio con cuota 100 MB y 0 usados
  Cuando a la vez se reservan 60 MB para R1 y 10 commits sin reserva intentan sumar 10 MB cada uno
  Entonces UsedBytes + ReservedBytes nunca supera 100 MB y ninguna transacción termina en 500

Escenario: liberar es idempotente y va por titular
  Dado una reserva de R1 con 40 MB restantes
  Cuando se libera dos veces con ReleaseQuotaReservationAsync(BackupRun, R1)
  Entonces ReservedBytes baja 40 MB una sola vez, la primera llamada devuelve 40 MB y la segunda 0

Escenario: permiso denegado al consumir fuera del alcance
  Dado un Dispositivo de "lucia" con su DeviceRoot (0054) y una reserva de R1 a su nombre
  Cuando confirma con esa reserva una Versión en una carpeta fuera de su DeviceRoot
  Entonces el resultado es Denied, la reserva no cambia y se audita storage.access.denied

Escenario: error, Espacio en eliminación
  Dado un Espacio en Deleting
  Cuando se llama a ReserveQuotaAsync para él
  Entonces devuelve SpaceDeleting y no se crea ninguna reserva ni cambia ningún contador

Escenario: error, prórroga de una reserva ya liberada
  Dado la reserva de R1 en estado Released
  Cuando se llama a ExtendQuotaReservationAsync para R1
  Entonces devuelve Released, no cambia ExpiresAt y no vuelve a Active

Escenario: error, bloqueo cruzado reintentado
  Dado dos reservas y commits que se bloquean entre sí (40P01)
  Cuando se agotan los reintentos de IStorageUnitOfWork
  Entonces el resultado es Busy, sin efectos parciales, y el llamante puede repetirlo

Escenario: error, reservar de nuevo tras la liberación (R8)
  Dado la reserva de R1 liberada con ReleaseQuotaReservationAsync(BackupRun, R1)
  Cuando se vuelve a llamar a ReserveQuotaAsync para R1
  Entonces devuelve Released y no se crea ninguna reserva
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Fachada con fakes: cada resultado, idempotencia, consumo parcial, reserva de otro Espacio o usuario |
| Integración | PostgreSQL: orden de bloqueos (contadores y después reserva) sin interbloqueos no reintentados; reservas y commits concurrentes; liberación concurrente con un commit (sin doble descuento) |

## Notas de diseño
- `QuotaShortfall(Scope, RequiredBytes, AvailableBytes, MissingBytes)`; `AvailableBytes = QuotaBytes − UsedBytes − ReservedBytes` (nunca negativo).
- Garantía de la reserva frente a una cuota que baja: decisión del usuario en [Q80](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta (la parte reservada se respeta aunque baje la cuota).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
