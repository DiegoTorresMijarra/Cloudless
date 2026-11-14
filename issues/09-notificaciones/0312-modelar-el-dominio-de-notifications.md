---
id: 0312
titulo: Modelar el dominio de Notifications: catálogo de tipos, avisos, canales, entregas y preferencias
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0020, ADR-0022, ADR-0038]
depende_de: []
estado: pendiente
---

## Contexto
Decisiones del usuario (2026-11-11): canales configurables por usuario y por tipo de evento, catálogo completo con «Ejecución completada» desactivada por defecto, avisos del sistema solo para superadmins. Ver [notifications.md §2 y §3](../../docs/modules/notifications.md#2-catálogo-de-tipos-de-aviso).

## Alcance
- `NotificationType` con el catálogo de §2.1: clave, audiencia (`Personal`/`System`), gravedad, valor por defecto, obligatorio, ruta del enlace y regla de agregación (§7.4).
- Agregados `Notice` (con `SourceKey`, `GroupKey`, `Count`, `ReadAt`, `ExpiresAt`), `NotificationChannel` (`Kind`, `State`, `EnabledTypes`, `ConsecutiveFailedDeliveries`, `HideNames`) y `Delivery` con la máquina de estados de §3.2.
- Preferencias en dos niveles (§2.3): `TypePreference` por usuario y `EnabledTypes` por canal; reglas de obligatorios y de tipos `system.*`.
- `NoticeLink` con la lista cerrada de rutas de §7.3 y parámetros UUID.
- Regla de desactivación automática tras `ChannelDisableAfterFailures` entregas fallidas seguidas.

## Fuera de alcance
- Persistencia (0313), política de destinos (0314), plantillas y registro (0316).

## Criterios de aceptación
```gherkin
Escenario: tipo desactivado por defecto
  Dado un usuario sin preferencias guardadas
  Cuando se consulta si backup.run_completed está activado
  Entonces no lo está, y backup.run_failed sí

Escenario: obligatorio
  Cuando un usuario intenta desactivar security.password_reset
  Entonces el dominio lo rechaza con notification_type_mandatory

Escenario: permiso denegado, tipo del sistema para un usuario normal
  Dado un usuario con rol user
  Cuando intenta activar system.disk_low en sus preferencias o en un canal
  Entonces el dominio lo rechaza con notification_type_not_allowed

Escenario: transiciones de entrega
  Dada una entrega Delivered
  Cuando se intenta pasarla a Pending
  Entonces la transición se rechaza; las de §3.2 se aceptan y las demás no

Escenario: desactivación tras fallos
  Dado un canal con 4 entregas fallidas seguidas
  Cuando la quinta acaba Expired
  Entonces el canal pasa a Disabled(too_many_failures); y una Delivered intermedia habría puesto el contador a 0

Escenario: error, enlace con parámetro no UUID
  Cuando se construye un NoticeLink approval con "../admin"
  Entonces se rechaza
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de transiciones de la entrega; catálogo (cada tipo con destinatario, gravedad y ruta); preferencias de dos niveles; contador de fallos; propiedades de `NoticeLink` (ningún parámetro no UUID se acepta) |

## Notas de diseño
- Sin dependencias: el dominio no conoce Identity ni los demás módulos; los tipos de origen se mapean en 0316.
- `notifications.test` y `notifications.digest` son tipos internos sin preferencia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
