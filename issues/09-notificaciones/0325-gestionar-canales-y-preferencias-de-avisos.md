---
id: 0325
titulo: Gestionar canales y preferencias de avisos desde la API, solo en Sesión Pwa y solo los propios
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0025, ADR-0007]
depende_de: [0316]
estado: pendiente
---

## Contexto
Decisión del usuario: canales configurables por usuario y por tipo de evento. El superadmin y el admin fuera de `Pwa` no configuran nada (ADR-0025). Ver [notifications.md §6 y §11](../../docs/modules/notifications.md#11-api-rest).

## Alcance
- `GET/PUT /api/notifications/preferences` con `If-Match`.
- `GET /api/notifications/channels`, `PATCH /api/notifications/channels/{id}` (nombre, tipos, `hideNames`, `enabled`), `DELETE` y `POST …/{id}/test` (5 por hora y canal).
- Reactivar un canal `Disabled` pone `ConsecutiveFailedDeliveries` a 0.
- Política común: solo Sesión `Pwa`; recursos de otro usuario → `404` auditado `notifications.access.denied`; límite de 30 peticiones por minuto y usuario.

## Fuera de alcance
- Alta de cada tipo de canal (0329, 0332, 0334).

## Criterios de aceptación
```gherkin
Escenario: cambiar los tipos de un canal
  Dado un webhook de "ana" en la versión 3
  Cuando hace PATCH con enabledTypes [backup.run_failed] e If-Match "3"
  Entonces responde 200 con la versión 4 y se audita notifications.channel.updated

Escenario: permiso denegado, canal de otro usuario
  Cuando "pedro" hace PATCH o DELETE sobre el canal de "ana"
  Entonces responde 404 channel_not_found y se audita notifications.access.denied

Escenario: permiso denegado, el superadmin sobre canales ajenos
  Cuando el superadmin hace DELETE del canal de "ana" desde su Sesión Pwa
  Entonces responde 404 channel_not_found

Escenario: permiso denegado fuera de Pwa
  Dado una API key o una Sesión OAuthClient de "ana"
  Cuando llama a GET /api/notifications/channels
  Entonces responde 403 interactive_session_required

Escenario: permiso denegado a una Sesión Device (U3)
  Dado la Sesión Device del "Móvil" de "ana"
  Cuando llama a GET /api/notifications/channels o a PATCH sobre un canal suyo
  Entonces responde 403 session_kind_not_allowed, el código de E6, y se audita notifications.access.denied

Escenario: tipo del sistema para un usuario
  Cuando "ana" (user) activa system.disk_low en un canal
  Entonces responde 400 notification_type_not_allowed

Escenario: error, versión antigua
  Cuando envía If-Match "2" con la versión 4
  Entonces responde 412 channel_version_mismatch; sin If-Match, 428

Escenario: probar un canal
  Cuando pide POST /test cinco veces en una hora
  Entonces se crean cinco entregas notifications.test y la sexta responde 429 channel_test_rate_limited
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (dueño, otro usuario, admin, superadmin, Token, `OAuthClient`, `Device`) × caso de uso |
| Integración | Endpoints con PostgreSQL, `If-Match` y límite de peticiones |

## Notas de diseño
- `ListChannels` nunca devuelve secretos ni URLs completas (`displayUrl`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
