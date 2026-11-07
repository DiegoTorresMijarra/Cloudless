---
id: 0144
titulo: Mantener la ACL coherente al mover Nodos entre Espacios
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0023]
depende_de: [0091, 0143]
estado: pendiente
---

## Contexto
Las ACEs viajan con el subárbol porque están ligadas al `NodeId`, pero `NodeAcl.SpaceId` está desnormalizado (0076) y lo usa la limpieza al eliminar un Espacio (0091). Hasta E5 un Nodo no cambiaba de Espacio; ahora sí (0143). Si el `SpaceId` queda desfasado, eliminar el Espacio de origen podría borrar ACEs, también `deny`, de un subárbol que ya no está en él. Ver [authorization.md §14.2](../../docs/modules/authorization.md#142-movimiento-entre-espacios-q38).

## Alcance
- `IStorageQueries.ListSubtreeNodeIdsAsync(rootId, cursor, limit)` (aditivo en Storage).
- Manejador de `NodeMoved` con `OldSpaceId ≠ NewSpaceId` en Authorization: actualiza `NodeAcl.SpaceId` del subárbol por páginas; idempotente.
- `ReconcileAcl` (§7.9 de authorization.md) corrige `NodeAcl.SpaceId` comparándolo con `GetNodeLocationAsync`.
- La limpieza por `SpaceDeleted` de 0091 borra solo las filas cuyo Nodo ya no existe o sigue en ese Espacio (comprobación por lotes con `GetNodeLocationAsync`).

## Fuera de alcance
- El movimiento en sí (0143). Intercalados completos (0173).

## Criterios de aceptación
```gherkin
Escenario: el SpaceId de la ACL sigue al subárbol
  Dado "Lucía/Viajes" con una ACE de "pablo" en "Viajes/2024"
  Cuando "lucia" mueve "Viajes" a "Fotos familia"
  Entonces la fila NodeAcl de "2024" tiene SpaceId de "Fotos familia" y "pablo" sigue teniendo los mismos permisos efectivos (salvo lo heredado)

Escenario: evento perdido reparado por la reconciliación
  Dado un movimiento entre Espacios cuyo NodeMoved no se entregó (manejador desactivado en el test)
  Cuando corre ReconcileAcl
  Entonces NodeAcl.SpaceId queda corregido y se registra la corrección

Escenario: error, eliminar el Espacio de origen antes de que llegue el evento
  Dado un subárbol con una ACE Deny = read de "pablo" movido de "Lucía" a "Fotos familia" sin que el manejador haya corrido
  Cuando se elimina "Lucía" y corre su limpieza
  Entonces la ACE con deny sigue existiendo en el Nodo, que está en "Fotos familia", y "pablo" sigue sin read

Escenario: permiso denegado tras el movimiento por la ACL heredada
  Dado "pablo" con read heredado de "Lucía" en "Viajes" y sin ninguna ACE en "Fotos familia"
  Cuando "lucia" mueve "Viajes" a "Fotos familia"
  Entonces "pablo" recibe 404 node_not_found al abrir "Viajes"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejador idempotente y por páginas; limpieza por ubicación real |
| Integración | Los escenarios con PostgreSQL, el bus de eventos en proceso y la reconciliación |

## Notas de diseño
- Authorization sigue sin tomar bloqueos de Storage (authorization.md §7.10); la ventana entre el commit del movimiento y el manejador la cubre la limpieza por ubicación real (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
