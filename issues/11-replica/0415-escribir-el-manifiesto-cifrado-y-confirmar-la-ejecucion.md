---
id: 0415
titulo: Escribir el manifiesto cifrado en segmentos, confirmar la Ejecución y compactarlo en instantáneas
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0040]
depende_de: [0414]
estado: pendiente
---

## Contexto
Decisiones del usuario: CAS más un manifiesto (árbol, Versiones, ACL) cifrado, incluidos nombres y rutas. Formato en [replication.md §18.7](../../docs/modules/replication.md#187-formato-remoto-versión-1); pasos 5–7 de [§18.10](../../docs/modules/replication.md#1810-ejecución-de-réplica).

## Alcance
- Cálculo de cambios contra `ReplicaSpace`, `ReplicaNode`, `ReplicaVersion` y `ReplicaAcl` del vínculo (altas, cambios, bajas, movidos dentro del vínculo sin subir nada).
- Segmentos `m/<seq>-<runId>`: JSON por línea, gzip, cifrados (tipo `meta`), de como mucho `MetadataSegmentMaxRecords`.
- Confirmación `c/<seq>-<runId>` cifrada tras releer el marcador; después, en una transacción, el estado de réplica, `ReplicaCommit` y el estado de la Ejecución.
- Al abrir la sesión, `LIST` de `c/` y aplicación de una confirmación remota de este registro que falte en la base de datos.
- Instantáneas `s/` cada `SnapshotEveryCommits` (20) o cuando el diario supera a la instantánea; segmentos e instantáneas anteriores a la penúltima instantánea, a la papelera remota.
- `ApplyManifest`: aplicar en orden la última instantánea y los segmentos confirmados reconstruye el estado (lo usan 0422 y 0423).

## Fuera de alcance
- Marcar y purgar la papelera remota (0416), volcado (0417).

## Criterios de aceptación
```gherkin
Escenario: manifiesto ilegible para el proveedor
  Dado una Ejecución confirmada con ficheros "nómina 2026.pdf"
  Cuando se leen los objetos m/ y c/ sin la clave
  Entonces no contienen ese nombre ni ningún hash del contenido

Escenario: reconstruir el estado
  Dado 25 Ejecuciones confirmadas con cambios, movidos y bajas
  Cuando se borra el estado de réplica y se aplica el manifiesto remoto
  Entonces el estado obtenido es igual al que había

Escenario: corte entre c/ y la base de datos
  Dado una confirmación subida a c/ sin registrar en la base de datos
  Cuando la siguiente Ejecución abre sesión
  Entonces aplica esa confirmación antes de seguir y no la duplica

Escenario: relevo antes de confirmar
  Dado que otro servidor reescribió el marcador durante la Ejecución
  Cuando se va a confirmar
  Entonces no se sube c/ y la Ejecución acaba Failed(remote_taken_over)

Escenario: instantánea
  Cuando se confirma la Ejecución número 20 del Destino
  Entonces se escribe una instantánea s/ y los segmentos anteriores a la penúltima pasan a la papelera remota
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Diferencias, aplicación idempotente de segmentos (aplicar dos veces da lo mismo) |
| Integración | Ida y vuelta con el motor local; corte simulado entre los dos pasos |

## Notas de diseño
- El formato de los registros se versiona con `manifestFormat` dentro de la confirmación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
