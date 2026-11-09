---
id: 0173
titulo: Probar los intercalados de concurrencia del movimiento entre Espacios
epica: E5 PWA
tipo: test
tamaño: M
adrs: [ADR-0004, ADR-0017, ADR-0023]
depende_de: [0144, 0147]
estado: pendiente
---

## Contexto
Mover entre Espacios (0143) toca dos Espacios, dos contadores y todo un subárbol en una transacción, y desde E5 el Espacio de un Nodo deja de ser inmutable. Hay que demostrar que no se pierden datos, que los contadores no derivan y que no hay interbloqueos fuera del orden global. Ver [storage.md §12.1 y §12.10](../../docs/modules/storage.md#121-mover-nodos-entre-espacios-q38).

## Alcance
Tests de integración con PostgreSQL (Testcontainers), FileSystem y ganchos de pausa en los puntos de bloqueo, para cada intercalado:
1. Mover frente a enviar a la papelera el origen, el destino o un antepasado de cualquiera de los dos.
2. Mover frente a restaurar desde la papelera un Nodo del subárbol.
3. Mover frente a una purga de un descendiente (`purge_in_progress` o purga terminada antes).
4. Mover frente a un alta de Versión dentro del subárbol (backup no aplica: no hay `DeviceRoot`; con `CommitVersionAsync` directo y con una subida interactiva de 0147): la Versión se carga al contador del Espacio en el que esté el `File` al confirmarse.
5. Mover frente a la reserva de cuota de un backup en el Espacio destino (orden de contadores; nunca se supera la cuota).
6. Mover frente a la eliminación del Espacio de origen o del destino.
7. Dos movimientos cruzados (A→B y B→A) a la vez: sin interbloqueo fuera de los reintentos de `IStorageUnitOfWork`, sin ciclos.
8. Mover frente a `SetAce` en el subárbol (doble lectura de authorization.md §7.1), también una `SetAce` que retira `delete` en el origen (con la decisión del usuario en [Q87](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), mover entre Espacios exige `move` y `delete`).
9. **Cambio de propietario entre la autorización y el bloqueo** de un movimiento con base `AdminAssignment` (revisión del PR #12, B4): la regla 3 se repite bajo el bloqueo de las filas `Space` y el movimiento responde `403 move_requires_superadmin`.
10. **`SpaceId` obsoleto en el bloqueo de árbol** (revisión del PR #12, B5, storage.md §12.11): una papelera, una restauración, una purga o un movimiento dentro del Espacio que leyeron el `SpaceId` antes de que un movimiento entre Espacios terminara revalidan bajo el bloqueo, vuelven al *savepoint* y repiten en el Espacio nuevo; sin dos operaciones sobre el mismo subárbol con bloqueos de árbol distintos.
Al final de cada caso: `RecomputeUsage` sin deriva, `NodeClosure` coherente con `ParentId` y `SpaceId` de todo el subárbol igual al del Nodo raíz.

## Fuera de alcance
- Intercalados de la subida interactiva con el resto (0174).

## Criterios de aceptación
```gherkin
Escenario: mover frente a un alta de Versión en el subárbol
  Dado "Lucía/Viajes" y un commit de 10 MB en "Viajes/a.jpg" pausado tras localizar el File
  Cuando "lucia" mueve "Viajes" a "Fotos familia" y después se reanuda el commit
  Entonces la Versión existe, sus 10 MB cuentan en "Fotos familia" y no en "Lucía", y RecomputeUsage no corrige nada

Escenario: dos movimientos cruzados
  Dado "Lucía/X" y "Fotos familia/Y"
  Cuando a la vez se mueve X a "Fotos familia" e Y a "Lucía"
  Entonces ambos terminan (con reintento si hace falta), ninguno responde 500 y los contadores cuadran

Escenario: error, el Espacio destino empieza a eliminarse
  Dado un movimiento pausado tras la autorización
  Cuando se elimina el Espacio destino y se reanuda el movimiento
  Entonces responde 409 space_deleting y nada cambia

Escenario: permiso denegado, cambio de propietario entre la autorización y el bloqueo
  Dado "marta" (admin, con "pablo" asignado) moviendo una carpeta de "Viajes Pablo" a "Pablo", pausada tras autorizar con base admin_assignment
  Cuando el superadmin cambia el propietario de "Pablo" a "marta" y se reanuda
  Entonces responde 403 move_requires_superadmin y nada cambia

Escenario: papelera con un SpaceId obsoleto
  Dado un envío a la papelera de "Lucía/Viajes/2024" pausado tras leer su SpaceId y antes de LockTreeAsync
  Cuando "lucia" mueve "Viajes" a "Fotos familia" y se reanuda la papelera
  Entonces la papelera detecta que el Nodo ya está en "Fotos familia", vuelve al savepoint, bloquea el árbol de "Fotos familia" y termina; ningún Nodo activo queda bajo un padre en la papelera

Escenario: permiso denegado, la ACL cambia durante el movimiento
  Dado un movimiento autorizado por la ACE de "pablo" en el origen y pausado antes de los bloqueos
  Cuando se quita esa ACE y se reanuda
  Entonces el resultado corresponde a la ventana aceptada de authorization.md §5.5 y queda auditado; si se repite el movimiento después, responde 404 node_not_found

Escenario: permiso denegado, se retira delete durante el movimiento
  Dado un movimiento de "Lucía/Viajes" a "Pablo" autorizado por una ACE de "pablo" con read, move y delete en el origen y pausado antes de los bloqueos
  Cuando "lucia" cambia la ACE a read y move (sin delete) y se reanuda
  Entonces el resultado corresponde a la ventana aceptada de authorization.md §5.5 (sin 500 ni deriva de contadores); si se repite el movimiento después, responde 403 node_action_denied, se audita storage.access.denied con la acción delete y nada cambia

Escenario: permiso denegado sin delete, sin tomar bloqueos
  Dado "pablo" con read, write y move (sin delete) en "Lucía/Viajes" y un envío a la papelera de "Lucía/Viajes/2024" pausado tras LockTreeAsync de "Lucía"
  Cuando "pablo" mueve "Viajes" a "Pablo"
  Entonces responde 403 node_action_denied sin esperar al bloqueo de árbol (se deniega antes de la transacción) y, al reanudarse, la papelera termina sin reintentos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los intercalados 1–10 y los escenarios, con comprobación final de uso, clausura y `SpaceId` |

## Notas de diseño
- Necesita [0178](0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md) implementado (fase B de `implementacion-local-e5.md`); no figura en `depende_de` porque tiene un número mayor (se creó en la revisión del PR #12).
- Los ganchos de pausa siguen la técnica de 0130 y 0134.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
