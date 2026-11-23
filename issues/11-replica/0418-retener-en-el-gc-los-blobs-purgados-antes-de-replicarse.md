---
id: 0418
titulo: Retener en el GC los Blobs purgados antes de replicarse, con caducidad de 14 días y topes por Destino
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0004, ADR-0015]
depende_de: [0063, 0416]
estado: pendiente
---

## Contexto
Decisión del usuario: el S3 implementa `IBlobHoldProvider` y retiene los Blobs pendientes de un Destino activo hasta 14 días; después se liberan con aviso y entrada en el panel de salud; un Destino deshabilitado no retiene nada. Ver [replication.md §18.12](../../docs/modules/replication.md#1812-retención-en-el-gc) y [storage.md §17](../../docs/modules/storage.md#17-ampliaciones-de-e11).

## Alcance
- **Storage**: `SpaceId` en `FileVersionPurged` (aditivo); el GC consulta todas las implementaciones de `IBlobHoldProvider` en el *mark* (con `FilterHeldAsync` por lote) y bajo el bloqueo del *sweep* (`IsHeldAsync`); si el proveedor falla, el hash cuenta como retenido; estadística `heldSkipped`.
- **Replication**: manejador de `FileVersionPurged` que crea `ReplicaBlobHold` para cada Destino S3 `Active` con un vínculo `Active` que cubre el Espacio, si el Blob no está `Live` ni `Trashed` y el Destino está bajo sus topes; si no, episodio `HoldCapReachedSince` y `ReplicaBlobsReleased(cap)`.
- Subida de los retenidos en la siguiente Ejecución de un vínculo de ese Espacio, directamente como `Trashed` (`purged_on_server`) con su Versión y su Nodo; Nodo sintético «Sin nombre» si no se conoce.
- `ExpireReplicaHolds` (cada hora): borra las vencidas y publica `ReplicaBlobsReleased(expired)` por pasada y Destino; liberación inmediata al deshabilitar, retirar, pausar o quitar el vínculo.
- Ajustes de negocio `BlobHoldDays` (14), `MaxHeldBytesPerTarget` (20 GiB) y `MaxHeldBlobsPerTarget` (100 000).

## Fuera de alcance
- El aviso (0430) y el panel de salud (0429).

## Criterios de aceptación
```gherkin
Escenario: purgado antes de replicarse
  Dado un vínculo diario del Espacio Familia y una Versión nueva purgada por retención antes de la Ejecución
  Cuando el GC hace mark y sweep pasada su gracia
  Entonces el Blob no se borra, y la siguiente Ejecución lo sube a la papelera remota y libera la retención

Escenario: ya replicado
  Dado un Blob Live en el Destino
  Cuando su Versión se purga en el servidor
  Entonces no se crea ninguna retención

Escenario: caducidad
  Dado una retención de hace 15 días sin subir (Destino sin conexión)
  Cuando se ejecuta ExpireReplicaHolds
  Entonces se borra, se publica ReplicaBlobsReleased(expired) y el GC puede recogerlo tras su gracia

Escenario: tope
  Dado un Destino con 20 GiB retenidos
  Cuando se purga otra Versión de 1 GiB del Espacio
  Entonces no se retiene y se publica ReplicaBlobsReleased(cap) una vez por episodio

Escenario: Destino deshabilitado
  Dado un Destino con 10 retenciones
  Cuando se deshabilita
  Entonces se liberan todas y IsHeldAsync devuelve false para esos hashes

Escenario: proveedor de retenciones caído
  Dado que la consulta de retenciones falla
  Cuando el GC hace sweep
  Entonces no borra ningún candidato en esa pasada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | GC de Storage con retenciones (amplía el test de propiedades de 0064 con retenciones que aparecen y caducan entre mark y sweep); manejador y subida con el motor local |

## Notas de diseño
- Granularidad por Espacio **(decisión local)**: tras una purga el Nodo puede no existir.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
