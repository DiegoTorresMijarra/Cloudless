---
id: 0334
titulo: Crear el canal Android de un Dispositivo propio y su feed con la Sesión Device y acuse
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0039, ADR-0033, ADR-0038]
depende_de: [0108, 0217, 0326]
estado: pendiente
---

## Contexto
Decisión del usuario: sin UnifiedPush, el plugin consulta periódicamente. Decisión del agente (ADR-0039, [Q120](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): la Sesión `Device` lee solo las entregas del canal Android de su Dispositivo. Ver [notifications.md §9](../../docs/modules/notifications.md#9-canal-android).

## Alcance
- `POST /api/notifications/channels/android {deviceId, enabledTypes?}` con Sesión `Pwa`: Dispositivo propio, `Android`, `Active`, uno por Dispositivo.
- Entregas `Available` para el canal, sin los `backup.*` ni `device.relink_required` del propio Dispositivo.
- `GET /api/notifications/device-feed?after=` y `POST …/ack` con la política `DeviceSession`; 20 por página, ruta del plugin y parámetros UUID; `no-store`; 12 peticiones por hora.
- Caducidad a los 3 días sin contar como fallo; `DeviceRevoked` borra el canal.
- **Cambio de la revisión del PR #20 (decisión del usuario U3, 2026-11-14, resuelve Q120; ADR-0039 `Aceptado`)**:
  - Las dos rutas del *feed* **amplían la lista de rutas de U1 de E6**. La prueba de tabla de rutas de 0217 se amplía aquí con `GET /api/notifications/device-feed` y `POST /api/notifications/device-feed/ack` (nota de cambio en 0217).
  - Las demás rutas de `/api/notifications/*` responden a una Sesión `Device` con `403 session_kind_not_allowed`, el código de E6.

## Fuera de alcance
- Plugin (0340) y PWA del APK (0341).

## Criterios de aceptación
```gherkin
Escenario: feed y acuse
  Dado el canal Android del "Móvil" de "ana" con dos entregas Available
  Cuando el plugin pide el feed con la Sesión Device del "Móvil"
  Entonces recibe las dos con route y params, y tras el ack quedan Delivered y no vuelven

Escenario: sin los avisos propios del motor
  Cuando falla un backup del propio "Móvil"
  Entonces el canal del "Móvil" no recibe la entrega; el de otro móvil de "ana" sí

Escenario: permiso denegado, otra credencial
  Dado la Sesión Pwa de "ana", una API key o la Sesión Device de su "Portátil"
  Cuando piden el feed del "Móvil"
  Entonces la Pwa y la API key reciben 403 device_session_required y el "Portátil" recibe solo su propio feed (vacío)

Escenario: permiso denegado, acuse de entregas ajenas
  Cuando el "Portátil" acusa ids del canal del "Móvil"
  Entonces se ignoran y siguen Available

Escenario: error, Dispositivo no Android o ajeno
  Cuando "ana" crea el canal para su "Portátil" Windows o para un Dispositivo de "pedro"
  Entonces responde 400 device_not_android o 404 device_not_found

Escenario: tabla de rutas de una Sesión Device ampliada (U3)
  Dado la prueba de 0217 que recorre todas las rutas registradas con una Sesión Device
  Cuando se ejecuta con E9
  Entonces solo responden algo distinto de 401/403 las rutas de la lista de U1 más las dos del feed, y GET /api/notifications/channels y /preferences responden 403 session_kind_not_allowed

Escenario: límite
  Cuando el plugin pide el feed 13 veces en una hora
  Entonces la 13 responde 429 con Retry-After

Escenario: caducidad sin desactivar
  Dado el móvil apagado 4 días
  Cuando caducan sus entregas
  Entonces quedan Expired y el canal sigue Active
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Alta y reglas; exclusión de los avisos propios |
| Integración | *Feed* con una Sesión `Device` real, revocación del Dispositivo |

## Notas de diseño
- Sin cabecera `DeviceCloud-Protocol`: no forma parte del protocolo de backup.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
