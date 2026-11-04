---
id: 0074
titulo: Modelar el dominio de la ACL, los grupos y las asignaciones de admin
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0002, ADR-0017]
depende_de: [0049]
estado: pendiente
---

## Contexto
ADR-0007 define la ACL heredable con ACEs de usuario o grupo, grupos de usuarios en el MVP y el admin delegado. El usuario ha fijado además: permisos explícitos sin implicaciones, grupos planos, marca «sin herencia» por carpeta, `AdminAssignment(admin, Espacio | usuario)` gestionada solo por el `superadmin` y plantillas Lector/Editor/Gestor en la PWA. Este issue crea el dominio puro en `DeviceCloud.Authorization.Domain`, sin persistencia ni evaluación. Ver [authorization.md §2](../../docs/modules/authorization.md#2-modelo-de-datos).

## Alcance
- `NodeActions` (`[Flags]`, bits fijos de §2.3) con conversión desde y hacia los nombres del catálogo de ADR-0007 (`read`, `write`, `delete`, `restore`, `move`, `history`, `share`, `admin`, `backup.manage`, `token.issue`); un nombre desconocido produce el error de dominio `invalid_action`. Conjunto `SensitiveActions` = `share`, `admin`, `token.issue`.
- `Ace` (principal `User` o `Group`, `Allow`, `Deny`): errores `empty_ace` (sin acciones) y `conflicting_flags` (misma acción en `Allow` y `Deny`).
- Agregado `NodeAcl` (`NodeId`, `SpaceId`, `InheritanceCut`, `Version`, ACEs): poner, sustituir y quitar ACEs (`ace_not_found`), como mucho una por principal y `MaxAcesPerNode` en total (`acl_too_large`, límite recibido como parámetro); marcar o quitar la marca «sin herencia» solo en `Folder`/`DeviceRoot` (`not_a_folder`) y nunca en el Nodo raíz (`inheritance_not_applicable`); `Version` sube en cada cambio; `IsEmpty` cuando no tiene ACEs ni marca.
- `UserGroup` (nombre de 1–64 caracteres tras NFC, sin caracteres de control: `invalid_group_name`; `NormalizedName` en mayúsculas invariantes) con `ManagedByAdminUserId?`; `GroupMember`.
- `AdminAssignment` (`AdminUserId`, `TargetType{Space|User}`, `TargetId`, `Origin{Manual|CreatedByAdmin}`) y la política `AdminAssignmentPolicy`: el admin debe tener rol `admin` (`not_an_admin`) y el usuario objetivo rol `user` (`target_not_assignable`); recibe los roles como parámetros.
- Plantillas `AclTemplates`: Lector (`read`, `history`), Editor (Lector + `write`, `delete`, `restore`, `move`), Gestor (todas).

## Fuera de alcance
- Evaluación de permisos (0075). Persistencia (0076). Reglas que necesitan el estado de otros módulos (Nodo en la papelera, principal desactivado): casos de uso de 0079, 0083 y 0084.

## Criterios de aceptación
```gherkin
Escenario: ACE válida con permisos explícitos
  Dado una ACE para el grupo "Familia" con Allow = write
  Cuando se consulta si concede read
  Entonces no lo concede: write no implica read

Escenario: ACE vacía o contradictoria
  Dado una ACE sin acciones, u otra con read en Allow y en Deny
  Cuando se crea
  Entonces se rechaza con empty_ace o conflicting_flags

Escenario: acción desconocida
  Dado el nombre de acción "purge"
  Cuando se convierte a NodeActions
  Entonces se rechaza con invalid_action

Escenario: una ACE por principal y límite por Nodo
  Dado un NodeAcl con una ACE de "pablo" y MaxAcesPerNode = 2 ya alcanzado
  Cuando se pone otra ACE de "pablo" y después una de un tercer principal
  Entonces la de "pablo" sustituye a la anterior (Version sube) y la del tercero se rechaza con acl_too_large

Escenario: marca sin herencia en un fichero o en la raíz
  Dado un Nodo File y el Nodo raíz de un Espacio
  Cuando se intenta marcar «sin herencia»
  Entonces se rechaza con not_a_folder y con inheritance_not_applicable

Escenario: asignación a quien no es admin
  Dado un usuario con rol user como admin de la asignación, u otro admin como usuario objetivo
  Cuando se crea la AdminAssignment
  Entonces se rechaza con not_an_admin o con target_not_assignable

Escenario: nombre de grupo no válido
  Dado un nombre vacío, de 65 caracteres o con un carácter de control
  Cuando se crea el grupo
  Entonces se rechaza con invalid_group_name
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de casos de cada regla; conversión ida y vuelta de todas las acciones del catálogo; plantillas; propiedades: `Version` es estrictamente creciente y `IsEmpty` coincide con «sin ACEs ni marca» tras cualquier secuencia de operaciones |
| Arquitectura | `Authorization.Domain` no referencia EF Core, ASP.NET Core ni otros módulos |

## Notas de diseño
- Los bits de `NodeActions` forman parte del esquema de 0076: no se reordenan nunca.
- El catálogo de acciones como cadenas ya existe en `Authorization.Contracts` (0049); el dominio lo refleja con la enumeración y un test comprueba que coinciden.
- El contenido de las plantillas es una decisión local (authorization.md §2.3).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
