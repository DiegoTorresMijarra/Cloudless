---
id: 0329
titulo: Dar de alta webhooks con destino validado, URL protegida y secreto HMAC mostrado una vez, y rotarlo con solape
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0025]
depende_de: [0314, 0325]
estado: pendiente
---

## Contexto
Decisión del usuario: webhooks ntfy y JSON genérico firmado con HMAC, configurables por usuario. El secreto lo genera el servidor, se muestra una vez y se puede rotar. Ver [notifications.md §8.5](../../docs/modules/notifications.md#85-webhooks).

## Alcance
- `POST /api/notifications/channels/webhooks` (`format` ntfy o json, `url`, `ntfyAccessToken?`, `enabledTypes?`) con `CheckUrl` y la resolución actual (`CheckResolution`) al guardar.
- URL, token y secreto protegidos; `DestinationHost`, `DestinationPort` y `DisplayUrl` en claro.
- Secreto `dc_whs_` de 32 bytes en la respuesta del alta (`json`) con `Cache-Control: no-store`.
- `POST …/{id}/secret`: rotación con `WebhookSecretOverlap` (24 h); `PUT …/{id}/destination`.
- Límite `MaxWebhookChannels` (5).
- **Cambio de la revisión del PR #20 (decisión del usuario U2, 2026-11-14)**: «Ocultar nombres» (`HideNames`) se activa por defecto si el destino es público y se desactiva si está en la lista permitida; se recalcula al cambiar el destino de clase. Después el usuario lo cambia por canal.

## Fuera de alcance
- Envío y firma (0330).

## Criterios de aceptación
```gherkin
Escenario: alta de un JSON firmado
  Cuando "ana" da de alta https://ha.ejemplo.org/api/webhook/abc
  Entonces responde 201 con el secreto una vez y no-store; GET /channels muestra displayUrl "https://ha.ejemplo.org/…" sin el secreto
  Y se audita notifications.channel.created con host "ha.ejemplo.org" y sin la ruta

Escenario: error, http o credenciales
  Cuando da de alta http://ha.ejemplo.org/x o https://u:p@ha.ejemplo.org/x
  Entonces responde 400 invalid_webhook_url con reason not_https o userinfo_not_allowed

Escenario: permiso denegado, red privada sin lista permitida
  Cuando da de alta https://192.168.1.20/api/webhook/x
  Entonces responde 400 webhook_destination_not_allowed con reason private_address_not_allowlisted y sin las direcciones resueltas

Escenario: permiso denegado fuera de Pwa
  Dado un Token de "ana"
  Cuando da de alta un webhook
  Entonces responde 403 interactive_session_required

Escenario: rotación con solape
  Cuando rota el secreto
  Entonces recibe el nuevo una vez y previousValidUntil a 24 h; se audita notifications.webhook.secret_rotated

Escenario: ocultar nombres por defecto (U2)
  Cuando "ana" da de alta un webhook a https://ntfy.sh/tema y otro a https://192.168.1.20:8443/ permitido
  Entonces el primero nace con hideNames true y el segundo con hideNames false; ella puede cambiarlo con PATCH

Escenario: rotar en ntfy
  Cuando rota el secreto de un canal ntfy
  Entonces responde 409 webhook_not_signed

Escenario: límite
  Dado "ana" con 5 webhooks
  Cuando da de alta otro
  Entonces responde 409 channel_limit_reached
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación, protección, permisos, rotación |
| Integración | El secreto no aparece en logs, auditoría ni en `GET` (búsqueda en la salida capturada) |

## Notas de diseño
- El nombre del canal (≤ 40 caracteres) se sanea al mostrarlo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
