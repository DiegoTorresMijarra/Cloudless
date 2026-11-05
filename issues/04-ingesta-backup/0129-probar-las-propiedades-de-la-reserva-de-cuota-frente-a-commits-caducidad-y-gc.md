---
id: 0129
titulo: Probar las propiedades de la reserva de cuota frente a commits, caducidad y GC
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0004, ADR-0017]
depende_de: [0064, 0102]
estado: pendiente
---

## Contexto
La reserva de cuota amplía el núcleo de Storage que más riesgo tiene: cuotas, contadores y GC. En E1–E3, los fallos bloqueantes fueron de concurrencia y de pérdida de datos. ADR-0017 pide tests de propiedades en el dominio crítico; 0064 ya prueba el GC con subidas concurrentes. Este issue extiende ese modelo con las reservas. Ver [storage.md §2.7](../../docs/modules/storage.md#27-reservas-de-cuota-e4), [§6.15](../../docs/modules/storage.md#615-reservas-de-cuota-caducidad-recálculo-y-eliminación-de-espacios-e4) y [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C1–C3, C7).

## Alcance
- Test basado en modelo (la biblioteca de 0064, CsCheck o FsCheck) contra la implementación real (PostgreSQL con Testcontainers + FileSystem), con varias tareas concurrentes que generan: `ReserveQuotaAsync` (titulares nuevos y repetidos), `CommitVersionAsync` con y sin reserva (partes exactas, menores y mayores que lo que queda), `Unchanged` y `Superseded`, `ExtendQuotaReservationAsync`, `ReleaseQuotaReservationAsync`, caducidad (`ExpireQuotaReservations` con el reloj avanzando), `RecomputeUsage`, cambios de cuota (subirla y bajarla) y `MarkAsync`/sweep del GC. Restauración, retención, papelera y purga quedan fuera del modelo: sus efectos sobre los contadores ya los prueba 0064, que se vuelve a ejecutar sin cambios con la reserva activa (revisión del PR #9, N16: así el issue queda en M).
- Propiedades:
  1. Ninguna admisión **sin reserva** deja `UsedBytes + ReservedBytes` por encima de la cuota del Espacio ni de la del usuario.
  2. Con la cuota constante, `UsedBytes + ReservedBytes ≤ cuota` en todo momento; si la cuota baja, solo las partes reservadas antes la pueden superar (Q80).
  3. En reposo, `ReservedBytes` de cada contador es la suma de `RemainingBytes` de sus reservas `Active`, y ningún contador es negativo.
  4. Lo consumido de cada reserva nunca supera su `ReservedBytes`; una reserva `Released` no vuelve a cambiar.
  5. Tras un `RecomputeUsage` en reposo, la deriva de `UsedBytes` y de `ReservedBytes` es 0.
  6. Las propiedades del GC de 0064 se siguen cumpliendo (ningún Blob referenciado se borra).
  7. Ninguna operación termina en un error no mapeado por interbloqueo (`40P01`) o serialización.
  8. Con la cuota constante, si las partes de los commits que llevan una reserva suman exactamente lo reservado, ninguno de esos commits devuelve `QuotaExceeded` (revisión del PR #9, B1).
- Semilla registrada y reproducible; número de casos acotado en CI y ampliable por variable de entorno.

## Fuera de alcance
- Intercalados del protocolo HTTP (0130 y 0134) y casos de seguridad y abuso (0133). Restauración, retención, papelera y purga dentro del modelo (cubiertas por 0064).

## Criterios de aceptación
```gherkin
Escenario: propiedades con operaciones aleatorias concurrentes
  Dado el modelo con 4 tareas concurrentes y 200 secuencias generadas
  Cuando se ejecuta contra PostgreSQL y FileSystem
  Entonces se cumplen las propiedades 1 a 8 en todas las secuencias

Escenario: intercalado explícito commit frente a caducidad
  Dado una reserva que vence mientras un commit con ella espera el bloqueo de los contadores
  Cuando ambos terminan
  Entonces ReservedBytes es la suma de RemainingBytes de las reservas Active y nada se descuenta dos veces

Escenario: intercalado explícito reserva frente a commit sin reserva
  Dado un Espacio casi lleno
  Cuando una reserva y un commit sin reserva compiten por el último hueco
  Entonces solo uno de los dos lo obtiene

Escenario: error, una propiedad falla
  Dado una mutación deliberada en el harness que omite el descuento de ReservedBytes al liberar
  Cuando se ejecuta el modelo
  Entonces el test falla mostrando la semilla y la secuencia mínima

Escenario: permiso denegado, una reserva ajena nunca se consume
  Dado una reserva de "pablo" en su Espacio
  Cuando un commit de un Dispositivo de "lucia" la indica como QuotaReservationId
  Entonces se aplica la regla normal y la reserva de "pablo" no cambia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Modelo con propiedades y concurrencia contra PostgreSQL + FileSystem (`tests/Integration`) |

## Notas de diseño
- Si una propiedad falla, este issue no se cierra hasta corregir 0100–0102 (o 0055–0056 si el fallo es previo).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
