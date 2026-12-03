---
id: 0424
titulo: Reconciliar el estado de réplica con el proveedor de forma periódica y bajo demanda
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0040]
depende_de: [0418, 0422]
estado: pendiente
---

## Contexto
El estado de réplica vive en el servidor (ADR-0044); hay que mantenerlo coherente con lo que hay de verdad en el proveedor. Ver [replication-s3.md §15](../../docs/modules/replication-s3.md#15-reconciliación-conexión-relevo-y-baja).

## Alcance
- Ejecución `Reconcile` con arrendamiento: cada `ReconcileEveryDays` (30), bajo demanda (`POST …/reconcile`), al habilitar tras más de ese tiempo y como paso de conectar y reconectar (0425).
- `LIST` paginado de `b/`: `ReplicaObject` ausentes → `Missing` (la siguiente Ejecución los vuelve a subir si hacen falta; si no, se borran del estado); objetos desconocidos → `ReplicaStrayObject`, borrados si siguen desconocidos pasados `RemoteTrashDays`.
- Lectura de la última instantánea y de los segmentos confirmados (`ApplyManifest` de 0417) y corrección de `ReplicaNode`, `ReplicaVersion`, `ReplicaSpace`, `ReplicaAcl`, `ReplicaCommit` y `ReplicaDumpBlob`.
- Segmentos sin confirmación anteriores a la última confirmación, y confirmaciones de registros no aceptados (relevo, 0417), → papelera remota.
- Solo confirmaciones aceptadas (regla de 0417); `LIST` con `start-after` cuando se reconcilia de forma incremental.
- En un Destino `ReadOnly`, la reconciliación solo **lee**: no manda nada a la papelera remota ni borra objetos sueltos.
- También la dispara `ReconcileRequired` (proveedor por detrás, 404 en la verificación rotatoria) antes de la siguiente Ejecución; al terminar limpia `ProviderBehindSince`.
- Informe con recuentos y peticiones; `LastReconciledAt`.

## Fuera de alcance
- Conectar, reconectar y relevo (0425).

## Criterios de aceptación
```gherkin
Escenario: objeto borrado a mano
  Dado un objeto Live que alguien borró en el proveedor
  Cuando se reconcilia
  Entonces pasa a Missing y la siguiente Ejecución del vínculo lo vuelve a subir

Escenario: objeto desconocido
  Dado un objeto bajo b/ que no está en el estado de réplica
  Cuando se reconcilia
  Entonces se anota como suelto y se borra si sigue desconocido pasados los días de papelera

Escenario: estado perdido
  Dado el estado de réplica borrado de la base de datos
  Cuando se reconcilia
  Entonces se reconstruye igual desde el manifiesto remoto

Escenario: segmento sin confirmar
  Dado un segmento m/ de una Ejecución interrumpida
  Cuando se reconcilia
  Entonces pasa a la papelera remota

Escenario: permiso denegado
  Dado un admin
  Cuando pide reconciliar
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Con el motor local, alterando el proveedor y la base de datos por fuera |

## Notas de diseño
- Coste: un `LIST` por cada 1000 objetos más la descarga del manifiesto.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
