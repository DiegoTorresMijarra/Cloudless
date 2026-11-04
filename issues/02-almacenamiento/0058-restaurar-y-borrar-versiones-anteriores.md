---
id: 0058
titulo: Restaurar una Versión anterior y borrar Versiones anteriores concretas con confirmación
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0007, ADR-0009]
depende_de: [0056, 0057]
estado: pendiente
---

## Contexto
Decisión del usuario: la Versión actual nunca se purga por retención; el usuario puede borrar versiones anteriores concretas a mano, con confirmación y auditoría. Restaurar una Versión anterior la convierte en actual. Ver [storage.md §2.4](../../docs/modules/storage.md#24-versiones-y-versión-actual).

## Alcance
- `RestoreVersion` (`POST /api/nodes/{id}/versions/{versionId}/restore`): Versión nueva con el mismo Blob, `SourceMTime = ahora`, `RestoredFromVersionId`; pasa a ser la actual; cuenta para la cuota. Permiso `restore`.
- `DeleteVersion` (`DELETE /api/nodes/{id}/versions/{versionId}` con `{confirm: true}`): solo Versiones no actuales; descuenta la cuota y deja el Blob al GC. Permisos `delete` y `history`.
- Errores: `version_not_found`, `version_already_current`, `cannot_delete_current_version`, `confirmation_required` (sin `confirm`), `quota_exceeded`.
- Eventos `FileVersionCreated` / `FileVersionPurged` (motivo `Manual`); auditoría `storage.version.restored` y `storage.version.deleted`.

## Fuera de alcance
- Confirmación por MRTR en MCP (E8). Restaurar un Nodo de la papelera (0061).

## Criterios de aceptación
```gherkin
Escenario: restaurar una Versión anterior
  Dado "doc.txt" con la Versión actual V2 y la anterior V1
  Cuando "lucia" restaura V1
  Entonces responde 201, existe V3 con el Blob de V1 como actual, V1 y V2 se conservan y se audita storage.version.restored

Escenario: restaurar la que ya es actual
  Dado V2 actual
  Cuando se restaura V2
  Entonces responde 409 version_already_current

Escenario: restaurar sin cuota
  Dado un Espacio lleno al 100 %
  Cuando se restaura V1
  Entonces responde 507 quota_exceeded

Escenario: borrar una Versión anterior
  Dado V1 no actual
  Cuando "lucia" llama a DELETE con confirm true
  Entonces responde 204, V1 desaparece, el uso descuenta su tamaño y se audita storage.version.deleted

Escenario: sin confirmación
  Dado V1 no actual
  Cuando se llama a DELETE sin confirm
  Entonces responde 409 confirmation_required y nada cambia

Escenario: borrar la Versión actual
  Dado V2 actual
  Cuando se llama a DELETE con confirm true
  Entonces responde 409 cannot_delete_current_version

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "history"]
  Cuando intenta borrar V1 o restaurarla
  Entonces responde 403 node_action_denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: reglas, cuota, permisos, auditoría |
| Integración | Restauración y borrado con PostgreSQL + FileSystem; contadores tras cada operación |

## Notas de diseño
- Restaurar crea una Versión nueva con `SourceMTime = ahora` (decisión local, storage.md §2.4).
- Permisos `delete` + `history` para borrar una Versión: decisión local.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
