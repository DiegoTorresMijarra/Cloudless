---
id: 0333
titulo: Enviar Web Push cifrado (RFC 8291) con VAPID (RFC 8292), TTL, urgencia y tema
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0020, ADR-0017]
depende_de: [0328, 0332]
estado: pendiente
---

## Contexto
Web Push para la PWA en navegador y escritorio. La implementación usa primitivas de .NET sin biblioteca nueva ([Q119](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), aplicada de forma provisional). Ver [notifications.md §8.4](../../docs/modules/notifications.md#84-web-push).

## Alcance
- `INotificationChannel` `WebPush` en `DeviceCloud.Adapters.Notifications.Http`: `aes128gcm` con `ECDiffieHellman` P-256, HKDF y `AesGcm`; JWT ES256 con `aud`, `exp` ≤ 12 h y `sub`; cabeceras `TTL`, `Urgency` y `Topic`.
- Carga útil ≤ 2 KiB con el formato del *service worker* de Angular (`notification`, `tag`, `data.noticeId`, `data.onActionClick.default` con `navigateLastFocusedOrOpen` y ruta relativa); sin `actions` ni `sendRequest`.
- Respuestas: `404`/`410` → `SubscriptionGone`; `413` → `Failed(payload_too_large)`.
- **Cambio de la revisión del PR #20 (N6)**: el enlace de la carga es siempre `/notifications/{noticeId}`, que en la PWA marca el aviso como leído y redirige (0336). Cada envío con conexión nueva (B1, 0328).
- Hereda la suite de 0327.

## Fuera de alcance
- La PWA (0337).

## Criterios de aceptación
```gherkin
Escenario: vectores del RFC
  Cuando se cifra el mensaje del apéndice A de RFC 8291 con sus claves
  Entonces el resultado coincide byte a byte

Escenario: entrega al servicio push falso
  Dado una suscripción de pruebas
  Cuando se entrega approval.pending
  Entonces el servicio falso descifra la carga, verifica el JWT y recibe Urgency high, Topic de ≤ 32 caracteres y TTL hasta la caducidad de la solicitud

Escenario: suscripción caducada
  Cuando el servicio responde 410
  Entonces la suscripción se borra sin contar como fallo

Escenario: permiso denegado, el endpoint cambió a una dirección privada
  Dado un host permitido que ahora resuelve a 10.0.0.1
  Cuando se entrega
  Entonces Failed(destination_not_allowed) sin conexión

Escenario: error, carga demasiado grande
  Cuando la carga pasaría de 2 KiB
  Entonces se recorta el resumen antes de cifrar y nunca se envía más de 2 KiB

Escenario: el enlace no es una URL externa
  Cuando se inspecciona la carga
  Entonces onActionClick.default.url es /notifications/{noticeId} (N6) y no hay sendRequest ni actions
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Vectores de RFC 8291; JWT VAPID verificable |
| Contrato | Suite de 0327 con el servicio push falso |

## Notas de diseño
- Si el usuario aprueba una biblioteca en Q119, sustituye al cifrado propio detrás del mismo puerto y la suite no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
