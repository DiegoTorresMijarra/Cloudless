---
id: 0418
titulo: Marcar lo borrado en la papelera remota y purgarlo al vencer respetando el volcado y Object Lock
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0015]
depende_de: [0409, 0417]
estado: pendiente
---

## Contexto
Decisión del usuario: papelera remota de 30 días configurable por Destino; lo borrado o purgado en el servidor se marca en el manifiesto y los objetos se borran al vencer. Object Lock, con la misma retención. Ver [replication-s3.md §11](../../docs/modules/replication-s3.md#11-papelera-remota-y-object-lock).

## Alcance
- Marcado en la confirmación: Nodos y Versiones del vínculo que faltan en el inventario con su motivo (`deleted`, `replaced`, `out_of_scope`, `purged_on_server`, `moved`) y `PurgeAfter`; objetos `Trashed` cuando ninguna Versión viva de ningún vínculo los referencia y no están en `ReplicaDumpBlob`; revivir lo que vuelve.
- Mantenimiento del Destino para vínculos quitados (`out_of_scope` de todo lo suyo); nunca en un Destino `ReadOnly`.
- `PurgeReplicaTrash` (diario y al final de cada Ejecución confirmada): `Purging`, `DeleteObjects` por lotes (con el checksum que exige la API), registro `purge` en el manifiesto y borrado de filas; los rechazos por retención se reintentan al día siguiente. Con **versionado** en el contenedor (con o sin Object Lock), se borra **por versión**, para no dejar versiones antiguas cobrándose.
- Con Object Lock (modo `Governance` o `Compliance` del Destino, U1): `PurgeAfter` = máximo de papelera y retención; `RenewObjectLock` (diario) renueva todo lo necesario para recuperar la réplica: CAS vivo, marcador y `keycheck`, las dos últimas instantáneas `s/`, las confirmaciones `c/` y los segmentos `m/` **desde la última instantánea** y el **último volcado** `d/`; `ReplicaStaleVersion` borradas al vencer.

## Fuera de alcance
- Retenciones del GC (0420). Baja con borrado remoto (0427).

## Criterios de aceptación
```gherkin
Escenario: borrado en el servidor
  Dado un fichero replicado que se envía a la papelera del servidor
  Cuando se ejecuta su vínculo
  Entonces su Versión se marca trashed con PurgeAfter a 30 días y el objeto sigue en el proveedor

Escenario: purga al vencer
  Dado un objeto Trashed con PurgeAfter vencido
  Cuando se ejecuta PurgeReplicaTrash
  Entonces el objeto se borra del proveedor y el manifiesto registra purge

Escenario: protegido por el volcado
  Dado un objeto Trashed vencido que está en ReplicaDumpBlob
  Cuando se purga la papelera
  Entonces no se borra

Escenario: compartido entre vínculos
  Dado un Blob que deja de estar en el vínculo A pero sigue vivo en el vínculo B
  Cuando se ejecuta A
  Entonces el objeto sigue Live

Escenario: sustituido con modo Current
  Dado un fichero con modo Current cuya Versión actual cambia
  Cuando se ejecuta el vínculo
  Entonces el objeto de la Versión anterior pasa a la papelera remota

Escenario: Object Lock vigente
  Dado un objeto con RetainUntil dentro de 5 días y papelera vencida
  Cuando se purga
  Entonces no se borra hasta que venza la retención

Escenario: renovación
  Dado un objeto vivo con retención que vence en 3 días
  Cuando se ejecuta RenewObjectLock
  Entonces su retención se alarga y se cuenta la petición

Escenario: renovación del manifiesto y del volcado
  Dado un segmento m/ posterior a la última instantánea y el último d/ con retención que vence en 2 días
  Cuando se ejecuta RenewObjectLock
  Entonces se renuevan los dos, y un segmento anterior a la penúltima instantánea no se renueva

Escenario: purga con versionado sin Object Lock
  Dado un contenedor con versionado y sin Object Lock
  Cuando se purga un objeto vencido
  Entonces se borra por su ProviderVersionId y no queda ninguna versión

Escenario: modo Governance
  Dado un Destino en Governance
  Cuando se sube y se renueva un objeto
  Entonces la retención lleva el modo GOVERNANCE
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas de marcado y de `PurgeAfter` |
| Integración | Purga con el motor local; Object Lock con el motor si lo admite o con un manejador de prueba |

## Notas de diseño
- `RemoteTrashDays` no admite 0: siempre hay papelera remota.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
