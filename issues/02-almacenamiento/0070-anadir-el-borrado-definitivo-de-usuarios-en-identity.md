---
id: 0070
titulo: Borrar definitivamente un usuario desactivado sin Espacios propios
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008, ADR-0004]
depende_de: [0068, 0069]
estado: pendiente
---

## Contexto
E1 desactiva sin borrar y deja a E2 el borrado definitivo. Propuesta por defecto de [Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): solo el superadmin, solo usuarios desactivados sin Espacios propios, y una lápida en Identity que conserva la autoría. Ver [storage.md §6.11](../../docs/modules/storage.md#611-usuarios-desactivados-reacción-reasignación-y-borrado-definitivo).

## Alcance
- Caso de uso `PurgeUser` en Storage (`DELETE /api/admin/users/{id}` con `confirmUserName`), solo `superadmin` con sesión interactiva.
- Requisitos: usuario `Deactivated` (`409 user_not_deactivated`), sin Espacios propios activos ni en eliminación (`409 user_owns_spaces`).
- Storage borra `UserQuota` y `UsageCounter(User)`; las Versiones conservan `UploadedByUserId`.
- Fachada `IIdentityUserLifecycle.PurgeUserAsync` en `Identity.Contracts`, implementada en `Identity.Application`: revoca las Sesiones que queden, borra credenciales, Invitaciones, Códigos de vinculación, Dispositivos y Tokens, y deja la lápida (`UserStatus.Purged`, `UserName` = `deleted-<id>`, `DisplayName` conservado); evento `UserPurged`; auditoría `identity.user.purged`.
- Idempotente: repetir la petición completa un borrado a medias.
- `IIdentityQueries` devuelve las lápidas como "usuario eliminado" para mostrar la autoría.
- Auditoría `storage.user.purged`.

## Fuera de alcance
- Borrado de las entradas de auditoría del usuario (retención de auditoría, E3). Exportar los datos del usuario antes de borrarlo (no en los requisitos).

## Criterios de aceptación
```gherkin
Escenario: borrado definitivo
  Dado "lucia" desactivada, sin Espacios propios tras reasignarlos, con Dispositivos y Tokens revocados
  Cuando el superadmin llama a DELETE /api/admin/users/{id} con confirmUserName "lucia"
  Entonces responde 204, Identity conserva solo la lápida, el nombre "lucia" se puede volver a usar, su UserQuota desaparece y se audita storage.user.purged e identity.user.purged

Escenario: la autoría sobrevive
  Dado Versiones subidas por "lucia" en un Espacio de "pablo"
  Cuando se borra a "lucia"
  Entonces las Versiones siguen existiendo y el historial muestra su DisplayName como usuario eliminado

Escenario: usuario con Espacios
  Dado "lucia" desactivada que aún es propietaria de "Viajes"
  Cuando se intenta borrarla
  Entonces responde 409 user_owns_spaces y nada cambia

Escenario: usuario activo
  Dado "lucia" activa
  Cuando se intenta borrarla
  Entonces responde 409 user_not_deactivated

Escenario: confirmación incorrecta
  Dado "lucia" desactivada sin Espacios
  Cuando se envía confirmUserName "lucía"
  Entonces responde 400 confirmation_mismatch

Escenario: permiso denegado
  Dado un admin
  Cuando llama a DELETE /api/admin/users/{id} de un user desactivado
  Entonces responde 403 y se audita storage.access.denied

Escenario: fallo a mitad
  Dado un IIdentityUserLifecycle que falla tras el paso de Storage
  Cuando se repite la petición
  Entonces el borrado se completa sin errores
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Orquestación con fakes: orden, idempotencia, permisos, auditoría en ambos módulos |
| Integración | Borrado real con PostgreSQL (esquemas `identity` y `storage`); reutilización del nombre; autoría en el historial |
| Arquitectura | Storage solo usa `Identity.Contracts` para el borrado |

## Notas de diseño
- Toca el dominio de Identity (nuevo estado `Purged`): necesidad de E2 recogida en Q42 y en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
