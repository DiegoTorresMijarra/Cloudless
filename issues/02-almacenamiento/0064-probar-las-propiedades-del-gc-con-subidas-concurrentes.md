---
id: 0064
titulo: Probar con tests de propiedades que el GC nunca borra un Blob referenciado, también con subidas concurrentes
epica: E2 Almacenamiento
tipo: test
tamaño: M
adrs: [ADR-0004, ADR-0017]
depende_de: [0058, 0062, 0063]
estado: pendiente
---

## Contexto
ADR-0004 y ADR-0017 exigen un test de propiedades del GC: nunca borra un Blob referenciado. El usuario pide que se cumpla también con subidas concurrentes. Ver [storage.md §6.9 y §10](../../docs/modules/storage.md#10-estrategia-de-tests-adr-0017).

## Alcance
- Test basado en modelo (CsCheck o FsCheck) que genera secuencias e intercalados concurrentes de: `StoreBlob`, `CommitVersion` (con Blobs nuevos y deduplicados), borrado manual de Versión, retención, envío a papelera y purga, `MarkAsync`, sweep, sueltos (PUT sin registro) y avance del reloj por encima y por debajo de la gracia.
- Ejecución contra la implementación real (PostgreSQL con Testcontainers + FileSystem) con varias tareas concurrentes.
- Intercalados explícitos además de los aleatorios: (a) el sweep pone `Deleting` → un escritor termina el PUT del mismo hash → el sweep borra el objeto y la fila → el escritor confirma (debe recibir `Unavailable` y no crear fila); (b) `TryClaimStrayAsync` contra una reserva `Pending` cuyo PUT ya terminó; (c) lo mismo con Blobs de miniaturas cuando 0066 los añada.
- Caídas simuladas entre la transición a `Deleting` y `CompleteDeleteAsync` en las tres vías, y transacciones abortadas por `40P01` (reintentadas por 0044).
- Propiedades: (1) ningún Blob referenciado por una `FileVersion` confirmada se borra del motor; (2) toda Versión confirmada se puede leer íntegra (hash correcto) al final; (3) todo Blob sin referencias más de la gracia acaba borrado tras dos pasadas; (4) `RefCount` coincide con las referencias reales tras un mark; (5) ninguna fila queda en `Deleting` más de `BlobGcResumeAfter` más una pasada del GC; (6) ninguna operación termina en un error no mapeado por interbloqueo.
- Semilla registrada en cada fallo y reproducible; número de casos acotado en CI y ampliable por variable de entorno.
- Si una propiedad falla, el issue no se cierra hasta corregir el GC (0063) o el alta (0055).

## Fuera de alcance
- Miniaturas (0066 amplía el modelo con sus referencias).

## Criterios de aceptación
```gherkin
Escenario: nunca se borra un Blob referenciado
  Dado 500 secuencias generadas con operaciones concurrentes
  Cuando se ejecutan contra PostgreSQL y FileSystem
  Entonces ninguna Versión confirmada apunta a un Blob ausente del motor

Escenario: las Versiones confirmadas son legibles
  Dado el estado final de cada secuencia
  Cuando se descarga cada Versión confirmada
  Entonces su SHA-256 coincide con su BlobHash

Escenario: los huérfanos acaban borrados
  Dado el estado final y el reloj avanzado dos veces la gracia
  Cuando se ejecuta CollectGarbage dos veces
  Entonces no queda ningún Blob sin referencias en el motor ni en el índice

Escenario: fallo reproducible
  Dado una secuencia que viola una propiedad
  Cuando el test falla
  Entonces informa la semilla y la secuencia mínima, y se puede reejecutar con esa semilla

Escenario: carrera commit contra sweep
  Dado un Blob huérfano pasada la gracia
  Cuando un CommitVersion que lo deduplica y un sweep se ejecutan a la vez
  Entonces o el commit gana y el Blob se conserva, o el sweep gana y el commit devuelve BlobUnavailable; nunca una Versión apunta a un Blob borrado

Escenario: intercalado sweep contra PUT
  Dado un Blob H huérfano pasada la gracia que el sweep pone en Deleting
  Cuando un escritor intenta ReserveAsync de H (recibe Unavailable) y, además, el harness fuerza un PUT de H como el de un escritor rezagado cuya reserva antigua se recogió, y después el sweep borra el objeto y la fila y el harness llama a ConfirmAsync de H
  Entonces la confirmación devuelve Unavailable, no existe fila Present de H sin objeto y ningún CommitVersion posterior referencia H hasta que se vuelva a subir

Escenario: objeto suelto contra reserva
  Dado una reserva Pending de H cuyo PUT ha terminado y una entrada de H en StrayObject más antigua que la gracia
  Cuando se ejecuta TryClaimStrayAsync
  Entonces devuelve false y el objeto no se borra

Escenario: caída a mitad de borrado en las tres vías
  Dado secuencias que interrumpen el proceso entre la marca Deleting y CompleteDeleteAsync en el sweep, en una reserva abandonada y en un objeto suelto
  Cuando se reanuda el GC pasado BlobGcResumeAfter
  Entonces no queda ninguna fila Deleting y todo hash afectado se puede volver a reservar

# Sin principal: el caso de permiso denegado no aplica a este issue (test).
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Propiedades | Modelo concurrente contra PostgreSQL + FileSystem (`tests/Integration`) |
| Dominio | Variante rápida del modelo contra fakes en memoria (`tests/Unit`) para cada commit |

## Notas de diseño
- El test es una puerta de calidad: no se marca como "flaky" ni se excluye de la CI.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
