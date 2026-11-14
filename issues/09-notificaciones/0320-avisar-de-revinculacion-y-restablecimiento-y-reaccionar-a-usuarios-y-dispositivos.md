---
id: 0320
titulo: Avisar de la revinculación y del restablecimiento, y reaccionar a la desactivación, el cambio de rol y la revocación
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0025, ADR-0007]
depende_de: [0033, 0316, 0319]
estado: pendiente
---

## Contexto
Decisión del usuario: avisar de la revinculación necesaria y del restablecimiento de contraseña por un admin; cada usuario solo recibe lo suyo y los avisos del sistema son solo de los superadmins. Ver [notifications.md §2.1 y §7.1](../../docs/modules/notifications.md#71-suscripción-a-los-eventos).

## Alcance
- `DeviceRelinkRequired` → `device.relink_required` al propietario, salvo `forced_by_owner`.
- `PasswordResetIssued` → `security.password_reset` (obligatorio, `Critical`, sin el nombre del admin en el mensaje).
- `UserDeactivated` → canales `Disabled(user_deactivated)` y entregas pendientes `Dropped`; `UserReactivated` no los reactiva.
- `UserRoleChanged` saliendo de superadmin → se quitan los `system.*` de sus canales y preferencias y sus entregas `system.*` pendientes pasan a `Dropped` (N14, revisión del PR #20).
- `DeviceRevoked` → se borra el canal Android del Dispositivo.

## Fuera de alcance
- Publicación de los eventos (0319).

## Criterios de aceptación
```gherkin
Escenario: revinculación por reutilización
  Cuando se publica DeviceRelinkRequired(reuse_detected) del "Móvil" de "ana"
  Entonces "ana" recibe «Móvil necesita volver a vincularse» con enlace a /devices

Escenario: forzada por el dueño
  Cuando se publica con Reason forced_by_owner
  Entonces no se crea aviso

Escenario: restablecimiento por un admin
  Cuando se publica PasswordResetIssued para "ana" emitido por "luis"
  Entonces "ana" recibe security.password_reset por todos sus canales con el tipo activado y en su centro de avisos, sin el nombre de "luis"

Escenario: permiso denegado, desactivar el aviso de seguridad
  Cuando "ana" pide desactivar security.password_reset
  Entonces responde 400 notification_type_mandatory

Escenario: degradación de un superadmin
  Dado un superadmin con un webhook con system.disk_low
  Cuando pasa a admin
  Entonces su canal pierde system.disk_low y el siguiente BlobStoreCapacityLow no le llega

Escenario: entregas del sistema pendientes al degradar (N14)
  Dado un superadmin con dos entregas system.disk_low Pending por un destino caído
  Cuando pasa a admin
  Entonces las dos entregas pasan a Dropped y no se envían

Escenario: usuario desactivado
  Cuando se publica UserDeactivated de "ana"
  Entonces sus canales quedan Disabled(user_deactivated) y sus entregas Pending pasan a Dropped

Escenario: error, evento repetido
  Cuando llega dos veces el mismo PasswordResetIssued
  Entonces hay un solo aviso
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada manejador con fakes; idempotencia |
| Integración | Desactivación y cambio de rol con PostgreSQL |

## Notas de diseño
- El aviso sale al emitir el enlace, antes de que nadie lo use (riesgo de Q62).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
