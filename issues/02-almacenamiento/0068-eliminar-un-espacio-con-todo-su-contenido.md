---
id: 0068
titulo: Eliminar un Espacio con todo su contenido mediante una purga en segundo plano
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0009]
depende_de: [0051, 0062]
estado: pendiente
---

## Contexto
El superadmin controla los Espacios (requisito 11) y el borrado definitivo de un usuario exige antes reasignar o eliminar sus Espacios. Eliminar un Espacio es destructivo: exige confirmación con su nombre y se procesa en segundo plano. Ver [storage.md §6.12](../../docs/modules/storage.md#612-eliminación-de-un-espacio) y [Q48](../../docs/research/04-handoff-especificador.md#preguntas-abiertas).

## Alcance
- `DeleteSpace` (`DELETE /api/spaces/{id}` con `confirmName`): reglas de `StorageAdministrationPolicy`; el Espacio personal solo si su dueño está desactivado (`personal_space_in_use`); estado `Deleting` y `202`; `400 confirmation_mismatch` si el nombre no coincide.
- Un Espacio `Deleting` rechaza todas las operaciones salvo la consulta (`409 space_deleting`) y no aparece en listados.
- `ProcessSpaceDeletion`: trabajo de la infraestructura de 0060 que purga por lotes (como 0062), descuenta cuotas, publica `FileVersionPurged` (motivo `SpaceDeleted`) y al final borra el Espacio, su raíz y su contador; evento `SpaceDeleted`.
- Auditoría `storage.space.deleted` y `storage.space.deletion_completed`.

## Fuera de alcance
- Confirmación por MRTR y aprobación fuera de banda (E8). Borrar los Blobs (GC, 0063).

## Criterios de aceptación
```gherkin
Escenario: eliminar un Espacio compartido
  Dado el Espacio "Viajes" con 2 GB de Versiones
  Cuando el superadmin llama a DELETE /api/spaces/{id} con confirmName "Viajes"
  Entonces responde 202, el Espacio deja de listarse, y tras ProcessSpaceDeletion no quedan Nodos ni Versiones, el uso de los usuarios baja y se audita storage.space.deletion_completed

Escenario: confirmación incorrecta
  Dado el Espacio "Viajes"
  Cuando se envía confirmName "viajes 2"
  Entonces responde 400 confirmation_mismatch y nada cambia

Escenario: Espacio personal de un usuario activo
  Dado el Espacio personal de "lucia" activa
  Cuando el superadmin intenta eliminarlo
  Entonces responde 409 personal_space_in_use

Escenario: operaciones durante la eliminación
  Dado "Viajes" en estado Deleting
  Cuando alguien crea una carpeta o confirma una Versión en él
  Entonces responde 409 space_deleting

Escenario: permiso denegado
  Dado "lucia" propietaria de "Viajes" con rol user
  Cuando llama a DELETE /api/spaces/{id}
  Entonces responde 403 space_not_manageable y se audita storage.access.denied

Escenario: interrupción
  Dado una eliminación a medias por un reinicio
  Cuando vuelve a ejecutarse ProcessSpaceDeletion
  Entonces termina la purga y los contadores cuadran
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Reglas, confirmación, permisos, auditoría |
| Integración | Purga en segundo plano con PostgreSQL + FileSystem, reanudación, contadores |

## Notas de diseño
- La propietaria de un Espacio no puede eliminarlo por sí misma en E2 (operación global): propuesta de Q48.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
