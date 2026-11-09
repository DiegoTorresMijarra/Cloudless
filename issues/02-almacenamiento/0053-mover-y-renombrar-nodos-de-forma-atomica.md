---
id: 0053
titulo: Mover y renombrar Nodos de forma atómica sin tocar Versiones ni Blobs
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0007]
depende_de: [0052]
estado: pendiente
---

## Contexto
Decisión del usuario: mover y renombrar son operaciones atómicas de metadatos (`ParentId`/`Name` y `NodeClosure`), sin tocar Blobs ni Versiones; fallan si colisiona el nombre. Mover entre Espacios queda fuera de E2 (`409 cross_space_move_not_supported`); se permitirá y se especifica en E5 ([Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Ver [storage.md §6.4](../../docs/modules/storage.md#64-crear-mover-y-renombrar-nodos).

## Alcance
- Casos de uso `RenameNode` y `MoveNode` (también ambos a la vez) en `PATCH /api/nodes/{id}`.
- Transacción con `LockTreeAsync`, validación con `TreePolicy` y reescritura de `NodeClosure` (0044).
- Permisos: `move` sobre el Nodo y, al mover, `write` sobre el destino.
- Bloqueos de storage.md §6.4: subárbol origen `FOR UPDATE`, destino `FOR SHARE` y comprobación de que sigue activo.
- Si la política de versionado efectiva del destino es más estricta que la del subárbol, sin `confirm` responde `409 confirmation_required` con `affectedVersions` (mismo criterio que 0059; usa `PolicyChange` de 0042 y `CountRetentionCandidatesAsync` de 0045).
- Eventos `NodeMoved` y `NodeRenamed`; auditoría `storage.node.moved` y `storage.node.renamed` con origen y destino.

## Fuera de alcance
- Mover entre Espacios (`409 cross_space_move_not_supported`). Renombrar el Espacio (lo hace `UpdateSpace`, 0050).

## Criterios de aceptación
```gherkin
Escenario: renombrar
  Dado la carpeta "Fotos" de "lucia"
  Cuando llama a PATCH /api/nodes/{id} con name "Fotografías"
  Entonces responde 204 y sus hijos conservan sus Versiones y Blobs

Escenario: mover un subárbol
  Dado /Fotos/2026 con 3 ficheros y la carpeta /Archivo
  Cuando se mueve "2026" a "Archivo"
  Entonces la ruta de los ficheros es /Archivo/2026/…, ningún FileVersion ni Blob cambia, y se audita storage.node.moved

Escenario: colisión de nombre en el destino
  Dado /Archivo/2026 ya existente
  Cuando se mueve /Fotos/2026 a /Archivo
  Entonces responde 409 name_conflict y nada cambia

Escenario: mover dentro de sí mismo
  Dado /A/B
  Cuando se mueve A a B
  Entonces responde 400 invalid_move

Escenario: mover a otro Espacio
  Dado una carpeta del Espacio "Lucía" y la raíz del Espacio "Familia"
  Cuando se mueve la carpeta a "Familia"
  Entonces responde 409 cross_space_move_not_supported

Escenario: mover un DeviceRoot dentro de su Espacio (Q44)
  Dado el DeviceRoot "Móvil" de un Dispositivo de "lucia" en la raíz de su Espacio personal (creado con el harness de tests) y la carpeta "Backups" del mismo Espacio
  Cuando "lucia" mueve "Móvil" a "Backups" con su sesión interactiva
  Entonces responde 204, el Nodo conserva su Kind DeviceRoot y su DeviceId, y moverlo a la raíz del Espacio "Familia" responde 409 cross_space_move_not_supported

Escenario: un Dispositivo no saca su DeviceRoot de su alcance
  Dado el mismo DeviceRoot "Móvil" y la Sesión Device de ese Dispositivo
  Cuando mueve "Móvil" a "Backups"
  Entonces responde 403 node_action_denied (no tiene write sobre "Backups", fuera de su DeviceRoot) y nada cambia

Escenario: Nodo raíz
  Dado el Nodo raíz de "Lucía"
  Cuando se intenta renombrarlo con PATCH /api/nodes/{id}
  Entonces responde 409 root_node_immutable

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "write"]
  Cuando intenta renombrar "Fotos"
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: sin permiso en el destino
  Dado un Token de "lucia" con "move" sobre /Fotos y sin "write" sobre /Archivo
  Cuando mueve /Fotos/2026 a /Archivo
  Entonces responde 403 node_action_denied

Escenario: mover a una carpeta con política más estricta
  Dado "doc.txt" en /Fotos con 8 Versiones no actuales y /Archivo con override de 3 versiones (fijado con INodeVersioningOverrideRepository desde el harness)
  Cuando se mueve /Fotos a /Archivo sin confirm
  Entonces responde 409 confirmation_required con affectedVersions 5 y nada cambia; con confirm true responde 204

Escenario: mover a una carpeta que se envía a la papelera a la vez
  Dado /Archivo y una transacción concurrente que la envía a la papelera con el protocolo completo de 0044 desde el harness (LockTreeAsync, LockSubtreeForUpdateAsync y después TrashSubtreeAsync), pausada con el gancho de 0044
  Cuando se mueve /Fotos a /Archivo
  Entonces o el movimiento termina antes y /Fotos queda también en la papelera, o responde 409 node_in_trash; nunca queda /Fotos activa bajo /Archivo en la papelera
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: validaciones, permisos de origen y destino, eventos |
| Integración | Movimientos con PostgreSQL, invariantes de `NodeClosure` tras cada operación, movimientos concurrentes en el mismo Espacio |

## Notas de diseño
- El subárbol movido hereda la política de versionado del nuevo destino; la retención la aplica en su siguiente pasada (0060). Pedir confirmación cuando es más estricta es decisión local (storage.md §6.4).

- **Nota de cambio (E6, decisión del usuario U1, 2026-11-09)**: con el issue [0217](../06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md), el escenario «un Dispositivo no saca su DeviceRoot de su alcance» pasa a responder `403 session_kind_not_allowed` (la Sesión `Device` ya no puede usar `PATCH /api/nodes/{id}`) en lugar de `403 node_action_denied`; nada cambia igualmente. Ver [storage.md §13.1](../../docs/modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
