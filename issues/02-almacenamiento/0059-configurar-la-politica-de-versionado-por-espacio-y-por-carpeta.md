---
id: 0059
titulo: Configurar la política de versionado por Espacio y con override por carpeta
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0021, ADR-0007]
depende_de: [0055]
estado: pendiente
---

## Contexto
Decisión del usuario: versionado configurable por Espacio (activado o desactivado, máximo de versiones, días) con override por carpeta heredado por su subárbol, con el mismo mecanismo `NodeClosure` que usará la ACL. Matiza Q7 y queda registrado en [ADR-0021](../../docs/adr/0021-politica-de-versionado-por-espacio-con-override.md) ([Q39](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Ver [storage.md §2.5](../../docs/modules/storage.md#25-política-de-versionado-retención-y-herencia).

## Alcance
- `SetSpaceVersioning` (`PUT /api/spaces/{id}/versioning`) con permiso `admin` sobre el Nodo raíz.
- `GetVersioningOverride`, `SetVersioningOverride` y `RemoveVersioningOverride` (`GET/PUT/DELETE /api/nodes/{id}/versioning`) sobre `Folder` y `DeviceRoot`; `GET` devuelve el override propio, la política efectiva y de qué Nodo se hereda.
- Confirmación: si la política resultante es más estricta (`PolicyChange` de 0042), sin `confirm` responde `409 confirmation_required` con `affectedVersions` (Versiones que la siguiente pasada de retención purgaría, `CountRetentionCandidatesAsync`).
- `400 not_a_folder` si el Nodo es un `File`; `400 invalid_policy` fuera de rango.
- `TrashDays` sigue en `PATCH /api/spaces/{id}` (0050).
- Auditoría `storage.space.versioning_changed`, `storage.versioning_override.set` y `storage.versioning_override.removed`.

## Fuera de alcance
- Aplicar la retención (0060). Override de `TrashDays` por carpeta (no existe, decisión local).

## Criterios de aceptación
```gherkin
Escenario: override en una carpeta
  Dado el Espacio "Lucía" con la política por defecto
  Cuando "lucia" pone en "Fotos" un override con 3 versiones y 30 días (más estricto) con confirm true
  Entonces responde 204 y GET /api/nodes/{id}/versioning de "Fotos/2026" devuelve como efectiva la política de "Fotos" con inheritedFromNodeId igual a "Fotos"

Escenario: endurecer sin confirmación
  Dado "doc.txt" en "Fotos" con 8 Versiones no actuales
  Cuando "lucia" pone en "Fotos" un override con 3 versiones sin confirm
  Entonces responde 409 confirmation_required con affectedVersions 5 y nada cambia

Escenario: desactivar el versionado del Espacio
  Dado el Espacio "Lucía"
  Cuando "lucia" llama a PUT /api/spaces/{id}/versioning con enabled false y confirm true
  Entonces responde 204, se audita storage.space.versioning_changed y las Versiones nuevas reemplazan a la actual

Escenario: quitar el override
  Dado el override de "Fotos"
  Cuando "lucia" llama a DELETE /api/nodes/{id}/versioning
  Entonces "Fotos" vuelve a heredar la política del Espacio

Escenario: override en un fichero
  Dado un File
  Cuando se pone un override
  Entonces responde 400 not_a_folder

Escenario: política inválida
  Dado la carpeta "Fotos"
  Cuando se envía maxVersions 0
  Entonces responde 400 invalid_policy

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "write"]
  Cuando intenta cambiar la política de "Fotos"
  Entonces responde 403 node_action_denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: herencia, confirmación, permisos, auditoría |
| Integración | Endpoints con PostgreSQL; recuento de `affectedVersions` |

## Notas de diseño
- El override sustituye la política completa (decisión local, storage.md §2.5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
