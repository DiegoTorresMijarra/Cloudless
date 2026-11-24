---
id: 0319
titulo: Publicar en Identity los eventos de revinculación necesaria y de restablecimiento de contraseña por otro
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0038]
depende_de: [0024, 0027, 0040, 0135, 0182]
estado: pendiente
---

## Contexto
E9 avisa de la revinculación necesaria y del restablecimiento de contraseña por un admin, que no tenían evento. Ver [identity.md §16](../../docs/modules/identity.md#16-ampliaciones-de-e9).

## Alcance
- `DeviceRelinkRequired(DeviceId, UserId, Reason, At)` tras el commit en: reutilización de un refresh (`reuse_detected`), `unlink` con `revoke: false` (`released_by_agent`) y `ForceDeviceRelink` (`forced_by_owner`).
- `PasswordResetIssued(UserId, IssuedByUserId?, InvitationId, At)` en `IssuePasswordReset` cuando el emisor no es el propio usuario y en `RecoverAccess` (`IssuedByUserId` nulo).
- Consulta aditiva `IIdentityQueries.GetSessionStateAsync(sessionId)` → `(Active, RevokedAt?)`, que usa Web Push para no enviar a una Sesión cerrada salvo los avisos de seguridad creados antes de cerrarla (N7, 0326). `IsSessionActiveAsync` (E5) queda para los tickets de descarga (auditoría de coherencia, 2026-11-24, hallazgo I8).

## Fuera de alcance
- El aviso (0320). El aviso de Q62 en la PWA no cambia.

## Criterios de aceptación
```gherkin
Escenario: reutilización de refresh
  Dado un Dispositivo de "ana" cuyo refresh se reutiliza fuera de la gracia
  Cuando se revoca la familia
  Entonces se publica DeviceRelinkRequired con Reason reuse_detected tras el commit

Escenario: restablecimiento por un admin
  Cuando "luis" (admin gestor) genera el enlace para "ana"
  Entonces se publica PasswordResetIssued con IssuedByUserId "luis"

Escenario: restablecimiento sobre uno mismo
  Cuando un superadmin se genera el enlace a sí mismo
  Entonces no se publica

Escenario: permiso denegado, un admin sin asignación
  Cuando "luis" intenta generar el enlace de un usuario que no tiene asignado
  Entonces responde 403 como en E3 y no se publica nada

Escenario: estado de una Sesión revocada
  Dada una Sesión Pwa de "ana" revocada a las 10:01
  Cuando Notifications llama a GetSessionStateAsync con su id
  Entonces recibe Active falso y RevokedAt 10:01; con una Sesión que no existe, Active falso y RevokedAt nulo

Escenario: error, la transacción falla
  Dado un fallo al guardar ForceDeviceRelink
  Cuando se deshace
  Entonces no se publica DeviceRelinkRequired
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Publicación en cada caso de uso, solo tras el commit |
| Integración | `GetSessionStateAsync` con Sesiones activas, revocadas e inexistentes sobre OpenIddict |
| Integración | Reutilización real de refresh con OpenIddict y `unlink` del agente |

## Notas de diseño
- Cambios aditivos en `Identity.Contracts`; ninguna respuesta de la API cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
