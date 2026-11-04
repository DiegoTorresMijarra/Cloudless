---
id: 0050
titulo: Crear y administrar Espacios con propietario, cuota y política
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0006]
depende_de: [0043, 0045, 0049]
estado: pendiente
---

## Contexto
Decisión del usuario: los Espacios los crea el admin o el superadmin y les asigna propietario. El Espacio es la unidad de cuota, política de versionado, papelera y permisos base (glosario). Ver [storage.md §6.1](../../docs/modules/storage.md#61-alta-de-un-espacio) y §9.1.

## Alcance
- Casos de uso `CreateSpace`, `ListSpaces`, `GetSpace`, `UpdateSpace` (nombre y días de papelera) y `ChangeSpaceOwner`, con los errores de §5.2: `invalid_name`, `space_name_taken`, `owner_not_found`, `owner_not_active`, `invalid_policy`, `invalid_quota`, `invalid_trash_days`, `space_not_manageable`, `personal_space_owner_fixed` (este último lo usa 0051).
- `SetSpaceQuota` (`PUT /api/spaces/{id}/quota`).
- Endpoints `GET/POST /api/spaces`, `GET/PATCH /api/spaces/{id}`, `PUT /api/spaces/{id}/quota`, `PUT /api/spaces/{id}/owner`.
- Comprobación del propietario con `IIdentityQueries` (existe y está `Active`).
- `UsageCounter(Space)` creado a 0 con el Espacio; `GetSpace` devuelve uso, cuota y porcentaje.
- Evento `SpaceCreated` y `SpaceOwnerChanged`; auditoría `storage.space.created`, `storage.space.updated`, `storage.space.owner_changed`, `storage.quota.changed`.

## Fuera de alcance
- Política de versionado del Espacio por API (0059). Eliminación (0068). Espacio personal (0051). Pantallas (E5).

## Criterios de aceptación
```gherkin
Escenario: el superadmin crea un Espacio
  Dado el superadmin con sesión interactiva y "lucia" Active
  Cuando llama a POST /api/spaces con nombre "Familia" y propietaria "lucia"
  Entonces responde 201, el Espacio tiene Nodo raíz "Familia", política por defecto (10 versiones, 90 días), papelera de 30 días, y se audita storage.space.created

Escenario: un admin crea un Espacio para un user
  Dado un admin y "lucia" con rol user
  Cuando crea un Espacio con propietaria "lucia"
  Entonces responde 201

Escenario: un admin intenta crear un Espacio para otro admin
  Dado un admin y otro usuario admin
  Cuando crea un Espacio con ese propietario
  Entonces responde 403 space_not_manageable y se audita storage.access.denied

Escenario: un user intenta crear un Espacio
  Dado "lucia" con rol user
  Cuando llama a POST /api/spaces
  Entonces responde 403 y se audita storage.access.denied

Escenario: un Token intenta crear un Espacio
  Dado un Token del superadmin
  Cuando llama a POST /api/spaces
  Entonces responde 403 interactive_session_required

Escenario: nombre ocupado
  Dado un Espacio "Familia"
  Cuando se crea otro "FAMILIA"
  Entonces responde 409 space_name_taken

Escenario: propietario desactivado o inexistente
  Dado un usuario Deactivated y un id inexistente
  Cuando se usan como propietario
  Entonces responde 409 owner_not_active y 404 owner_not_found

Escenario: lectura del Espacio por su propietaria
  Dado "lucia" propietaria de "Familia"
  Cuando llama a GET /api/spaces/{id}
  Entonces recibe uso 0, cuota y política

Escenario: lectura por un usuario ajeno
  Dado "pablo" sin relación con "Familia"
  Cuando llama a GET /api/spaces/{id}
  Entonces responde 403 node_action_denied

Escenario: cuota inválida
  Dado el superadmin
  Cuando fija una cuota negativa
  Entonces responde 400 invalid_quota
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: reglas de `StorageAdministrationPolicy`, validaciones, eventos y auditoría |
| Integración | Endpoints con `WebApplicationFactory` + PostgreSQL y principales reales de E1 |

## Notas de diseño
- Nombres de Espacio únicos en la instancia (decisión local, storage.md §2.3).
- El cambio de propietario no mueve uso: la cuota de usuario cuenta lo que cada uno sube (§2.6).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
