---
id: 0425
titulo: Explorar el estado de réplica de un Destino S3 desde la API
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0045, ADR-0025]
depende_de: [0415, 0422]
estado: pendiente
---

## Contexto
Para restaurar Nodos sueltos, el superadmin explora lo que hay en la réplica, también lo que ya no existe en el servidor. Ver [replication.md §18.16](../../docs/modules/replication.md#1816-restauración).

## Alcance
- `BrowseReplica` (`GET …/browse?spaceId&parentNodeId&cursor`): Espacios de la réplica y, dentro, hijos de un Nodo con `{nodeId, name, kind, size?, state: present | trashed_on_server | missing_on_server, remoteTrash?: {purgeAfter}, bindingId, detached}`; páginas de 200 con cursor opaco; sin peticiones al proveedor.
- `ListReplicaVersions` (`…/browse/{nodeId}/versions`): Versiones del fichero en la réplica con tamaño, fechas, `isCurrent` y papelera remota.
- Estado frente al servidor con `IStorageQueries` por lotes.
- Solo superadmin en Sesión `Pwa` ([Q132](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), provisional); sin auditoría por lectura (como el resto de lecturas del superadmin en E10, se registra `storage.superadmin.access` agregado).

## Fuera de alcance
- Restaurar (0426).

## Criterios de aceptación
```gherkin
Escenario: fichero borrado en el servidor
  Dado un fichero replicado y después purgado en el servidor
  Cuando el superadmin explora su carpeta en la réplica
  Entonces aparece con state missing_on_server y la fecha de purga remota

Escenario: vínculo separado
  Dado una réplica conectada desde otro servidor
  Cuando se exploran sus Espacios
  Entonces aparecen con detached = true

Escenario: permiso denegado
  Dado un usuario con read sobre la carpeta original
  Cuando pide explorar la réplica
  Entonces 403 superadmin_required

Escenario: Nodo inexistente
  Cuando se pide un parentNodeId que no está en la réplica
  Entonces 404 replica_node_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Consultas y paginación con PostgreSQL; permisos |

## Notas de diseño
- Los nombres de la réplica se devuelven como datos (la PWA no interpreta HTML).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
