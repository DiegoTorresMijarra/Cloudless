---
id: 0061
titulo: Enviar Nodos a la papelera, listarla y restaurar sus elementos
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0013]
depende_de: [0053, 0055]
estado: pendiente
---

## Contexto
La papelera es el estado de un Nodo borrado lógicamente (glosario); las Versiones de Nodos en la papelera no se purgan por retención y siguen contando para la cuota. E4 la usará con `DeleteMode = propagate` (ADR-0013). Ver [storage.md §6.7](../../docs/modules/storage.md#67-papelera-y-restauración).

## Alcance
- `TrashNode` (`DELETE /api/nodes/{id}`): raíz de papelera y subárbol activo con el mismo `TrashRootId`; permiso `delete`.
- `ListTrash` (`GET /api/spaces/{id}/trash`): raíces con ruta original, autor, fecha, tamaño y caducidad; filtrado por `read` de cada entrada.
- `RestoreFromTrash` (`POST /api/trash/{nodeId}/restore`, `newName` opcional): permisos `restore` sobre el Nodo y `write` sobre el padre original.
- Errores: `device_root_conflict`, `node_in_trash`, `root_node_immutable`, `not_in_trash`, `not_a_trash_root`, `parent_in_trash`, `name_conflict`, `invalid_name`.
- Protocolo de bloqueo y orden global de storage.md §6.4 en `TrashNode` y `RestoreFromTrash` (`LockTreeAsync`, `LockSubtreeForUpdateAsync` y marcado con una sentencia posterior a los bloqueos; padre de la restauración con `FOR SHARE`).
- `DeviceRoot` restaurado cuando su Dispositivo ya tiene otro activo en el Espacio: `409 device_root_conflict`.
- Fachada `IStorageIngestion.TrashAsync`.
- Eventos `NodeTrashed` y `NodeRestored`; auditoría `storage.node.trashed` y `storage.node.restored`.

## Fuera de alcance
- Vaciar, purgar y caducar (0062). Restaurar a otro destino distinto del padre original (no en E2).

## Criterios de aceptación
```gherkin
Escenario: enviar una carpeta a la papelera
  Dado /Fotos/2026 con 3 ficheros
  Cuando "lucia" llama a DELETE /api/nodes/{Fotos}
  Entonces responde 200 con nodeCount 5, la papelera del Espacio lista solo "Fotos" con su caducidad y el uso no cambia

Escenario: el nombre queda libre
  Dado "Fotos" en la papelera
  Cuando se crea otra carpeta "Fotos" en el mismo padre
  Entonces responde 201

Escenario: restaurar
  Dado "Fotos" en la papelera y su padre activo
  Cuando "lucia" llama a POST /api/trash/{Fotos}/restore
  Entonces "Fotos" y sus descendientes vuelven a estar activos con sus Versiones y se audita storage.node.restored

Escenario: restaurar con el nombre ocupado
  Dado "Fotos" en la papelera y otra "Fotos" activa
  Cuando se restaura sin newName
  Entonces responde 409 name_conflict, y con newName "Fotos (restaurada)" responde 204

Escenario: padre en la papelera
  Dado /A/B, con B enviada a la papelera y después A
  Cuando se restaura B
  Entonces responde 409 parent_in_trash

Escenario: restaurar un elemento que no es raíz de papelera
  Dado un fichero que fue a la papelera con su carpeta
  Cuando se restaura ese fichero
  Entonces responde 409 not_a_trash_root

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "write"]
  Cuando envía "Fotos" a la papelera
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: Nodo raíz
  Dado el Nodo raíz del Espacio
  Cuando se llama a DELETE /api/nodes/{id}
  Entonces responde 409 root_node_immutable

Escenario: subida concurrente al enviar a la papelera
  Dado una Ejecución que confirma Versiones nuevas en "Fotos/2026" con IStorageIngestion, intercalada con el gancho de pausa de 0044
  Cuando "lucia" envía "Fotos" a la papelera a la vez
  Entonces, al terminar ambas, ningún Nodo activo tiene un ancestro en la papelera: cada Versión confirmada queda en la papelera con "Fotos" o su commit devolvió node_in_trash

Escenario: crear una carpeta mientras se envía el padre a la papelera
  Dado dos peticiones POST /api/nodes/{Fotos}/folders y DELETE /api/nodes/{Fotos} cuyo intercalado fuerza el gancho de pausa del harness de 0044 (en los dos órdenes)
  Cuando ambas terminan
  Entonces o la carpeta nueva está en la papelera con "Fotos" o la creación respondió 409 node_in_trash

Escenario: restaurar un DeviceRoot duplicado
  Dado un DeviceRoot en la papelera y otro DeviceRoot activo del mismo Dispositivo en el Espacio (creado con el harness)
  Cuando se restaura el primero
  Entonces responde 409 device_root_conflict y nada cambia

Escenario: papelera contra alta de Versión sin interbloqueo
  Dado un File F bajo "Fotos" con Id(F) < Id("Fotos")
  Cuando DELETE /api/nodes/{Fotos} y un alta de Versión de F se cruzan (gancho de 0044)
  Entonces ninguna responde 500; la papelera responde 200 y el alta se crea antes (y queda en la papelera) o devuelve node_in_trash

# Pendiente de diseño (storage.md §6.14, N1): claves foráneas y orden de bloqueo (FOR KEY SHARE implícito frente a FOR UPDATE por Id). Antes de cerrar el issue, un test reproduce el escenario de fallo y pasa con la solución elegida.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: subárbol, conflictos, permisos y auditoría |
| Integración | Papelera con PostgreSQL: raíces anidadas, restauración y unicidad de nombres |

## Notas de diseño
- `newName` en la restauración: decisión local (storage.md §6.7).
- **Pendiente de diseño**: N1 de [storage.md §6.14](../../docs/modules/storage.md#614-riesgos-de-concurrencia-detectados-en-revisión-pendientes-de-resolver-en-la-implementación); resolver al implementar, sin cambiar el contrato.
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: «permiso denegado» no cambia mientras el Token tenga `read`; si el principal no tiene `read` sobre el Nodo, pasa a `404 node_not_found`. Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
