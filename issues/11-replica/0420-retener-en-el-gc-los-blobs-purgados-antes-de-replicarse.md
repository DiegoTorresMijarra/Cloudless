---
id: 0420
titulo: Retener en el GC, por vínculo, los Blobs purgados antes de replicarse, con caducidad de 14 días, topes y modo seguro
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0004, ADR-0015]
depende_de: [0063, 0413, 0415, 0418]
estado: pendiente
---

## Contexto
Decisión del usuario: el S3 implementa `IBlobHoldProvider` y retiene los Blobs pendientes de un Destino activo hasta 14 días; después se liberan con aviso y entrada en el panel de salud; un Destino deshabilitado no retiene nada. La revisión del PR #23 cambió la granularidad de «por Espacio» a «por vínculo» con el evento ampliado de 0415. Ver [replication-s3.md §12](../../docs/modules/replication-s3.md#12-retención-en-el-gc) y [storage.md §17.1](../../docs/modules/storage.md#171-retenciones-en-el-gc).

## Alcance
- **Storage**: el GC consulta todas las implementaciones de `IBlobHoldProvider` en el *mark* (con `FilterHeldAsync` por lote) y bajo el bloqueo del *sweep* (`IsHeldAsync`); si el proveedor falla, el hash cuenta como retenido (**modo seguro**); estadística `heldSkipped`; contador de pasadas seguidas con fallo y, a las `HoldProviderFailureAlertAfter` (3), fallo de mantenimiento `gc_holds_unavailable` (lo avisa 0433 y lo muestra 0432); se cierra con la primera pasada sin fallo.
- **Replication**: manejador de `FileVersionPurged` (con los campos de 0415) que crea `ReplicaBlobHold` por cada **vínculo** `Active` de un Destino S3 `Active` en `ReadWrite` que cubre la Versión (raíz entre `AncestorIds` o servidor completo; modo `Current` solo si `WasCurrent`, `WithVersions` siempre), si el Blob no está `Live` ni `Trashed` y el Destino está bajo sus topes; si no, episodio `HoldCapReachedSince` y `ReplicaBlobsReleased(cap)`.
- Subida de los retenidos en la siguiente Ejecución de **ese** vínculo, directamente como `Trashed` (`purged_on_server`) con su Versión y su Nodo (con `Name` y `AncestorIds` del evento si el Nodo ya no existe, bajo su antepasado más cercano en la réplica).
- `ExpireReplicaHolds` (cada hora): borra las vencidas y publica `ReplicaBlobsReleased(expired)` por pasada y Destino; liberación inmediata al deshabilitar (evento de 0413), retirar, pausar o quitar el vínculo.
- Ajustes de negocio `BlobHoldDays` (14), `MaxHeldBytesPerTarget` (20 GiB) y `MaxHeldBlobsPerTarget` (100 000).

## Fuera de alcance
- Ampliar el evento (0415). El aviso (0433) y el panel de salud (0432).

## Criterios de aceptación
```gherkin
Escenario: purgado antes de replicarse
  Dado un vínculo diario de /Familia/Fotos en modo WithVersions y una Versión nueva de /Familia/Fotos/a.jpg purgada antes de la Ejecución
  Cuando el GC hace mark y sweep pasada su gracia
  Entonces el Blob no se borra, y la siguiente Ejecución del vínculo lo sube a la papelera remota y libera la retención

Escenario: fuera del alcance del vínculo
  Dado un vínculo de /Familia/Fotos
  Cuando se purga una Versión de /Familia/Docs/b.pdf
  Entonces no se crea ninguna retención

Escenario: modo Current
  Dado un vínculo de /Familia/Fotos en modo Current
  Cuando la retención purga una Versión no actual de /Familia/Fotos/a.jpg
  Entonces no se crea ninguna retención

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
  Cuando se purga otra Versión de 1 GiB cubierta por un vínculo
  Entonces no se retiene y se publica ReplicaBlobsReleased(cap) una vez por episodio

Escenario: Destino deshabilitado
  Dado un Destino con 10 retenciones
  Cuando se deshabilita
  Entonces se liberan todas y IsHeldAsync devuelve false para esos hashes

Escenario: proveedor de retenciones caído
  Dado que la consulta de retenciones falla
  Cuando el GC hace sweep
  Entonces no borra ningún candidato en esa pasada

Escenario: modo seguro prolongado
  Dado tres pasadas seguidas del GC con la consulta de retenciones caída
  Cuando termina la tercera
  Entonces se publica el fallo de mantenimiento gc_holds_unavailable una vez
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | GC de Storage con retenciones (amplía el test de propiedades de 0064 con retenciones que aparecen y caducan entre mark y sweep); manejador por vínculo y subida con el motor local; contador del modo seguro |

## Notas de diseño
- Sin principal: manejadores y trabajos internos; ningún escenario de permisos aplica.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
