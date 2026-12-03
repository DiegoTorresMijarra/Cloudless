---
id: 0428
titulo: Encontrar y explorar copias en la réplica con los permisos de quien restaura
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0007, ADR-0023, ADR-0025]
depende_de: [0094, 0417, 0424]
estado: pendiente
---

## Contexto
Para restaurar Nodos sueltos hay que explorar lo que hay en la réplica, también lo que ya no existe en el servidor. Decisión del usuario U3 (revisión del PR #23, resuelve Q132): restaura quien tenga `restore` + `read` sobre el Nodo; el superadmin explora con la auditoría `storage.superadmin.access`. Ver [replication-s3.md §16](../../docs/modules/replication-s3.md#16-restauración).

## Alcance
- **Regla de autorización** compartida con 0429 (`IReplicaRestoreAuthorizer`):
  - Nodo que existe en el servidor (activo o en su papelera): `restore` y `read` efectivos (Sesión `Pwa`, E3), con la regla del `404`.
  - Nodo purgado: los permisos efectivos de su antepasado más cercano que sigue existiendo, solo si en la cadena purgada (según `ReplicaAcl` del manifiesto) no había ACE propias; si las había, o no queda antepasado, solo el superadmin.
  - Superadmin en Sesión `Pwa`: todo, con `storage.superadmin.access` agregado por petición.
  - Descendientes de una carpeta que existen en el servidor, filtrados como los listados de E5 (sin `read`, se corta el subárbol), con `AuthorizeManyAsUserAsync` por lotes.
- `ListReplicaCopies` (`GET /api/replication/nodes/{nodeId}/copies`): Destinos S3 (también `ReadOnly`) con copia del Nodo y sus Versiones; solo el nombre del Destino.
- `BrowseReplica` (`GET …/browse?spaceId&parentNodeId&cursor`): hijos con `{nodeId, name, kind, size?, state: present | trashed_on_server | missing_on_server, remoteTrash?: {purgeAfter}, bindingId, detached}`, solo los que quien llama podría restaurar; páginas de 200 con cursor opaco; sin peticiones al proveedor.
- `ListReplicaVersions` (`…/browse/{nodeId}/versions`): Versiones del fichero en la réplica; las no actuales exigen además `history`.

## Fuera de alcance
- Restaurar (0429). PWA (0440).

## Criterios de aceptación
```gherkin
Escenario: fichero borrado en el servidor, usuario con permisos
  Dado ana con restore y read heredados sobre /Familia/Fotos y un fichero de esa carpeta purgado, sin ACE propia en el manifiesto
  Cuando ana explora la carpeta en la réplica
  Entonces el fichero aparece con state missing_on_server y la fecha de purga remota

Escenario: Nodo purgado con ACE propia
  Dado un fichero purgado que tenía una ACE propia según el manifiesto
  Cuando ana explora su carpeta
  Entonces el fichero no aparece, y el superadmin sí lo ve

Escenario: permiso denegado
  Dado luis sin read sobre /Familia/Fotos
  Cuando pide explorar esa carpeta en la réplica o sus copias
  Entonces 404 replica_node_not_found (o node_not_found), sin nombres

Escenario: sin restore
  Dado marta con read pero sin restore sobre /Familia/Fotos
  Cuando pide las copias de un fichero de esa carpeta
  Entonces 404 node_not_found

Escenario: superadmin auditado
  Cuando el superadmin explora una carpeta ajena en la réplica
  Entonces la ve entera y se audita storage.superadmin.access

Escenario: vínculo separado
  Dado una réplica conectada en solo lectura desde otro servidor
  Cuando el superadmin explora sus Espacios
  Entonces aparecen con detached = true
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Regla de autorización (existente, purgado sin ACE, purgado con ACE, sin antepasado, superadmin) |
| Integración | Consultas, paginación y filtrado con PostgreSQL |

## Notas de diseño
- Los nombres de la réplica se devuelven como datos (la PWA no interpreta HTML).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
