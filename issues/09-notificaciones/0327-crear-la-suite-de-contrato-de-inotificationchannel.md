---
id: 0327
titulo: Crear la suite de contrato de INotificationChannel con un receptor de webhooks y un servicio push falsos
epica: E9 Notificaciones
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0038]
depende_de: [0001, 0326]
estado: pendiente
---

## Contexto
ADR-0017: toda integración externa es un adaptador con su suite de contrato. Los adaptadores de Web Push y webhooks (0330, 0333) heredan esta suite. Ver [notifications.md §15](../../docs/modules/notifications.md#15-estrategia-de-tests-adr-0017).

## Alcance
- Suite abstracta en `tests/Contracts`: entrega, `2xx` → `Delivered`; `5xx`, `429` con `Retry-After`, `408` y tiempo agotado → `Retry`; `4xx` → `Failed`; `3xx` → `Failed(redirect_not_allowed)` sin seguir la redirección; cuerpo grande descartado; `SubscriptionGone` para `404`/`410` en Web Push.
- Receptor de pruebas en contenedor (imagen ligera con un servidor HTTP propio de los tests, sin dependencia nueva de producción) que registra peticiones y responde según un guion, con TLS de una CA de pruebas.
- Servicio push falso que acepta `aes128gcm` y comprueba el JWT VAPID.
- El canal falso de 0326 pasa la suite.

## Fuera de alcance
- Los adaptadores reales.

## Criterios de aceptación
```gherkin
Escenario: el canal falso pasa la suite
  Cuando se ejecuta la suite contra el canal falso
  Entonces todos los casos pasan

Escenario: redirección
  Dado un receptor que responde 302 hacia otra URL
  Cuando un adaptador envía
  Entonces el resultado es Failed(redirect_not_allowed) y el receptor de destino no recibe nada

Escenario: tiempo agotado
  Dado un receptor que no responde en 15 s
  Cuando un adaptador envía
  Entonces el resultado es Retry(timeout) antes de 11 s

Escenario: error, respuesta enorme
  Dado un receptor que responde 50 MiB
  Cuando un adaptador envía
  Entonces solo se leen 4 KiB y el resultado no incluye el cuerpo

Escenario: permiso denegado, destino fuera de la política
  Dado un receptor en una dirección privada sin lista permitida
  Cuando un adaptador real envía
  Entonces el resultado es Failed(destination_not_allowed) y el receptor no recibe conexión
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | La suite contra el canal falso; los adaptadores reales la heredan en 0330 y 0333 |

## Notas de diseño
- El receptor de pruebas también sirve a 0342 y 0343.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
