---
id: 0337
titulo: Activar Web Push en el navegador con SwPush, renovar la suscripción y darla de baja al cerrar sesión
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0038, ADR-0020]
depende_de: [0152, 0332, 0336]
estado: pendiente
---

## Contexto
Web Push para la PWA en navegador y escritorio. El *service worker* de Angular recibe el *push* y muestra la notificación sin cachear datos (ADR-0038 complementa a ADR-0027). Ver [pwa.md §17.3](../../docs/modules/pwa.md#173-web-push-en-el-navegador-service-worker).

## Alcance
- «Avisos en este navegador» en `/account/notifications`: permiso con gesto del usuario, `GET …/web-push/key`, `SwPush.requestSubscription`, `PUT …/channels/web-push`.
- Al arrancar con sesión: reenviar la suscripción con `renewOnly: true` y, ante `409 subscription_not_owned`, `SwPush.unsubscribe()` y ofrecer «Avisos en este navegador» (N13, revisión del PR #20); si su clave difiere de la del servidor, darse de baja y suscribirse otra vez; atender `pushSubscriptionChanges`.
- Cerrar sesión: `unregister` y `SwPush.unsubscribe()` antes de revocar la Sesión.
- `notificationClicks` con la PWA abierta: navegar a `/notifications/{noticeId}` (0336, N6).
- `ngsw-config.json` sigue sin `dataGroups` (la prueba de 0152 no cambia).

## Fuera de alcance
- Resto de la pantalla de canales (0338).

## Criterios de aceptación
```gherkin
Escenario: activar
  Dado el permiso concedido en el navegador de pruebas
  Cuando "ana" activa «Avisos en este navegador»
  Entonces la PWA envía la suscripción y la lista muestra el canal como «este navegador»

Escenario: rotación de la clave
  Dado una suscripción con la clave antigua
  Cuando el servidor devuelve otra clave al arrancar
  Entonces la PWA se da de baja y se vuelve a suscribir con la nueva

Escenario: permiso denegado, navegador compartido al iniciar sesión (N13)
  Dado un navegador con la suscripción de "ana"
  Cuando "pedro" inicia sesión en él y la PWA arranca
  Entonces el servidor responde 409 subscription_not_owned, la PWA se da de baja en el navegador y muestra «Avisos en este navegador» desactivado para "pedro"

Escenario: cerrar sesión
  Cuando "ana" cierra sesión
  Entonces se llama a unregister y a unsubscribe antes de revocar la Sesión

Escenario: permiso denegado por el navegador
  Dado el permiso de notificaciones denegado
  Cuando "ana" abre la pantalla
  Entonces la opción aparece desactivada con la explicación y no se llama a la API

Escenario: en el APK
  Dado la PWA dentro del APK (sin service worker)
  Cuando abre la pantalla
  Entonces no ofrece Web Push y ofrece «Avisos en este móvil» (0341)

Escenario: error, el servidor rechaza la suscripción
  Cuando responde 400 invalid_push_subscription
  Entonces la PWA se da de baja en el navegador y muestra «Este navegador no se puede suscribir a los avisos»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Servicio de suscripción con `SwPush` simulado: alta, renovación, rotación, baja |
| E2E | Activación con un `SwPush` simulado en Playwright y comprobación de las llamadas a la API |

## Notas de diseño
- La entrega real del *push* se prueba en el servidor con el servicio falso (0333); Playwright no recibe *push* reales.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
