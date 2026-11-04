---
id: 0070
titulo: Añadir en Identity el borrado definitivo de usuarios con lápida
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0007]
depende_de: [0033, 0048]
estado: pendiente
---

## Contexto
**Propuesta pendiente de decisión ([Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); no se implementa hasta que el usuario la apruebe.**

E1 desactiva sin borrar y deja a E2 el borrado definitivo. Este issue es la parte de Identity: una fachada que Storage invoca cuando sus requisitos se cumplen (la orquestación y el endpoint son de 0072). Propuesta por defecto: el usuario no se borra físicamente; queda una **lápida** que libera el nombre y conserva la autoría. Ver [storage.md §6.11](../../docs/modules/storage.md#611-usuarios-desactivados-reacción-reasignación-y-borrado-definitivo) e [identity.md §3.4](../../docs/modules/identity.md#34-contratos-públicos-devicecloudidentitycontracts).

## Alcance
- Estado de usuario `Purged` en `Identity.Domain`: solo desde `Deactivated`; irreversible; un usuario `Purged` no se puede reactivar, gestionar ni autenticar.
- Fachada `IIdentityUserLifecycle.PurgeUserAsync(userId)` en `Identity.Contracts`, implementada en `Identity.Application`. Hace lo siguiente:
  - Exige el estado `Deactivated` (`user_not_deactivated`); sobre un usuario ya `Purged` no hace nada (idempotente).
  - Revoca las Sesiones que queden con `IIdentityProvider.RevokeSessionsAsync`.
  - Borra credenciales, Invitaciones, Códigos de vinculación, Dispositivos y Tokens.
  - Deja la lápida: `Status = Purged`, `UserName = deleted-<id>` (libera el nombre) y `DisplayName` conservado.
- Evento `UserPurged`; auditoría `identity.user.purged` (con el principal que lo pide, recibido como parámetro).
- `IIdentityQueries` devuelve las lápidas como "usuario eliminado" (con su `DisplayName`) y `ListUsersAsync` las excluye salvo que se pidan.

## Fuera de alcance
- Endpoint, requisitos de Storage y borrado de `UserQuota` y contadores (0072). Retención de la auditoría (E3).

## Criterios de aceptación
```gherkin
Escenario: lápida
  Dado "lucia" Deactivated con Dispositivos y Tokens revocados
  Cuando Storage llama a PurgeUserAsync de "lucia"
  Entonces "lucia" queda Purged con UserName deleted-<id>, sin credenciales, Dispositivos ni Tokens, se publica UserPurged y se audita identity.user.purged

Escenario: el nombre se puede reutilizar
  Dado "lucia" Purged
  Cuando el superadmin crea un usuario "lucia"
  Entonces responde 201

Escenario: usuario activo
  Dado "lucia" Active
  Cuando se llama a PurgeUserAsync
  Entonces falla con user_not_deactivated y nada cambia

Escenario: idempotencia
  Dado "lucia" ya Purged
  Cuando se vuelve a llamar a PurgeUserAsync
  Entonces termina sin error y sin cambios

Escenario: una lápida no se reactiva ni se gestiona
  Dado "lucia" Purged
  Cuando el superadmin llama a POST /api/admin/users/{id}/reactivate
  Entonces responde 409 user_not_deactivated

# La fachada no es accesible por HTTP: el permiso denegado del endpoint se cubre en 0072.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Transiciones a `Purged` |
| Aplicación | `PurgeUserAsync` con fakes: orden, idempotencia, evento y auditoría |
| Integración | Lápida con PostgreSQL y el adaptador OpenIddict: Sesiones revocadas, filas borradas, nombre reutilizable |

## Notas de diseño
- Toca el dominio de Identity (E1) por una necesidad de E2; se registra en identity.md §3.4 y en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
