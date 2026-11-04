---
id: 0051
titulo: Crear automáticamente el Espacio personal de cada usuario
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0002]
depende_de: [0050]
estado: pendiente
---

## Contexto
Decisión del usuario: cada usuario tiene un Espacio personal por defecto al crearse, con la cuota heredada de `UserQuota`. Ver [storage.md §6.2](../../docs/modules/storage.md#62-espacio-personal-automático).

## Alcance
- Caso de uso `EnsurePersonalSpace(userId)`, idempotente: crea el Espacio `Personal` (nombre = `UserName`; si está ocupado, `UserName-personal` y después sufijos `-2`, `-3`…), `QuotaBytes = null`, política y papelera por defecto, y `UserQuota` con `DefaultUserQuotaBytes` si no existe.
- Manejador de `UserCreated` (`IIdentityEventHandler<UserCreated>`) que lo llama.
- Caso de uso `ReconcileWithIdentity` (parte de Espacios personales): recorre `IIdentityQueries.ListUsersAsync` y crea los que falten **solo para usuarios `Active` o `PendingActivation`**; nunca para `Deactivated` (su Espacio personal puede haberse reasignado o eliminado a propósito, 0068 y 0069). Antes de crear cada Espacio vuelve a leer el estado del usuario con `GetUserSummaryAsync`, para no trabajar con una lista desfasada. Se ejecuta al arrancar el Host (la programación periódica llega con 0060).
- Reglas: el Espacio personal no cambia de propietario (`409 personal_space_owner_fixed` en `PUT /api/spaces/{id}/owner`).
- Auditoría `storage.personal_space.created` (principal Sistema).

## Fuera de alcance
- Reasignación del Espacio personal de un usuario desactivado (0069). `DeviceRoot` (0054).

## Criterios de aceptación
```gherkin
Escenario: alta de usuario
  Dado el superadmin
  Cuando crea el usuario "lucia"
  Entonces existe un Espacio Personal "lucia" con propietaria "lucia", QuotaBytes nulo, y una UserQuota con DefaultUserQuotaBytes, y se audita storage.personal_space.created

Escenario: primer arranque
  Dado una instalación nueva
  Cuando se completa el asistente con el superadmin "admin"
  Entonces el superadmin tiene su Espacio personal "admin"

Escenario: nombre ocupado
  Dado un Espacio compartido llamado "lucia"
  Cuando se crea el usuario "lucia"
  Entonces su Espacio personal se llama "lucia-personal"

Escenario: evento duplicado
  Dado que UserCreated de "lucia" se entrega dos veces
  Cuando se procesan
  Entonces solo existe un Espacio personal de "lucia"

Escenario: evento perdido
  Dado un usuario sin Espacio personal (el manejador falló)
  Cuando se reinicia el Host
  Entonces la reconciliación crea su Espacio personal

Escenario: cambiar el propietario de un Espacio personal
  Dado el Espacio personal de "lucia" activa
  Cuando el superadmin llama a PUT /api/spaces/{id}/owner con otro usuario
  Entonces responde 409 personal_space_owner_fixed

Escenario: permiso denegado sobre el Espacio personal ajeno
  Dado "pablo" con rol user
  Cuando llama a GET /api/spaces/{id} del Espacio personal de "lucia"
  Entonces responde 403 node_action_denied

Escenario: la reconciliación no recrea el Espacio de un usuario desactivado
  Dado "lucia" Deactivated sin Espacio personal (el harness lo borra con ISpaceRepository, simulando la reasignación o eliminación de 0068/0069)
  Cuando se ejecuta la reconciliación
  Entonces no se crea ningún Espacio personal para "lucia"

Escenario: reactivación
  Dado "lucia" Deactivated sin Espacio personal (borrado con el harness como en el escenario anterior)
  Cuando se reactiva y se ejecuta la reconciliación
  Entonces se crea un Espacio personal nuevo para "lucia"

Escenario: el usuario se desactiva durante la reconciliación
  Dado una reconciliación que ya ha listado a "lucia" como Active
  Cuando "lucia" se desactiva antes de que se procese
  Entonces la relectura de su estado evita crearle un Espacio personal
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Idempotencia, colisiones de nombre, reconciliación con fakes de `IIdentityQueries` |
| Integración | Alta real por Invitación y por el asistente; reinicio del Host con un Espacio personal ausente |

## Notas de diseño
- Nombre del Espacio personal y sufijos: decisión local (storage.md §6.2).
- Interpretación de "cuota heredada de `UserQuota`" (decisión del usuario en [Q47](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): el Espacio personal nace sin cuota propia (`QuotaBytes = null`) y lo limita la cuota del usuario; `DefaultUserQuotaBytes` es null salvo que se configure.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
