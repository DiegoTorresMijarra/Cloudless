---
id: 0332
titulo: Registrar suscripciones Web Push con endpoint validado, ligadas a la Sesión Pwa, con traspaso y baja
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0025]
depende_de: [0141, 0314, 0325, 0331]
estado: pendiente
---

## Contexto
Una suscripción Web Push la crea el navegador y la envía la PWA; el *endpoint* es una URL a la que el servidor hará peticiones, así que es una vía de SSRF y de suplantación. Ver [notifications.md §8.4](../../docs/modules/notifications.md#84-web-push).

## Alcance
- `PUT /api/notifications/channels/web-push` idempotente por *endpoint*: `https`, puerto 443, host en `AllowedEndpointHosts` ([Q122](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), política con propósito `WebPush`, claves válidas.
- Vínculo con el usuario y la Sesión `Pwa` (Q124); traspaso del *endpoint* a la Sesión actual y borrado del de otro usuario.
- `POST …/web-push/unregister {endpoint}`: solo las del propio usuario, idempotente.
- Comprobación de la Sesión (`GetSessionStateAsync`, aditiva en Identity) antes de cada envío (en 0326 y 0333) y `PurgeStaleWebPush`.
- **Cambio de la revisión del PR #20 (N13)**: `renewOnly: true` para la renovación al arrancar. Solo renueva si el *endpoint* ya es del usuario actual; si no, `409 subscription_not_owned` sin cambios. El traspaso entre usuarios solo ocurre al activar de forma explícita.
- Límite `MaxWebPushChannels` (10).

## Fuera de alcance
- Envío cifrado (0333). PWA (0337).

## Criterios de aceptación
```gherkin
Escenario: alta
  Cuando "ana" envía una suscripción de fcm.googleapis.com con claves válidas
  Entonces responde 201 y queda ligada a su Sesión

Escenario: permiso denegado, endpoint falso
  Cuando envía https://192.168.1.1/admin, https://evil.example/push o http://fcm.googleapis.com/x
  Entonces responde 400 invalid_push_subscription con reason endpoint_not_allowed y el servidor no hace ninguna petición

Escenario: error, claves inválidas
  Cuando p256dh no es un punto P-256 o auth no mide 16 bytes
  Entonces responde 400 invalid_push_subscription con reason invalid_keys

Escenario: navegador compartido
  Dado el endpoint E registrado por "ana"
  Cuando "pedro" inicia sesión en ese navegador y activa «Avisos en este navegador» (registro explícito, sin renewOnly)
  Entonces la suscripción pasa a "pedro" y "ana" deja de recibir por E

Escenario: permiso denegado, renovación de una suscripción de otro (N13)
  Dado el endpoint E registrado por "ana"
  Cuando "pedro" inicia sesión en ese navegador y la PWA envía E con renewOnly true
  Entonces responde 409 subscription_not_owned y E sigue siendo de "ana"

Escenario: permiso denegado, baja de la suscripción de otro
  Cuando "pedro" pide unregister de un endpoint de "ana" que no es el suyo
  Entonces responde 204 sin tocar la de "ana"

Escenario: sesión cerrada
  Dado la Sesión de "ana" revocada
  Cuando se va a enviar por su suscripción
  Entonces la suscripción se borra y la entrega queda Dropped
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación del *endpoint* y de las claves (tabla), traspaso, permisos |
| Integración | Endpoints con PostgreSQL; sesión revocada |

## Notas de diseño
- `Label` (≤ 40, p. ej. «Chrome en Windows») lo envía la PWA y se sanea.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
