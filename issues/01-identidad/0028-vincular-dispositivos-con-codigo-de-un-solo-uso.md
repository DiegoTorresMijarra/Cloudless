---
id: 0028
titulo: Vincular Dispositivos con un código de un solo uso generado en la PWA
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0010, ADR-0011, ADR-0031, ADR-0018]
depende_de: [0023, 0025]
estado: pendiente
---

## Contexto
Decisión del usuario: un usuario autenticado genera en la PWA un código corto de un solo uso que caduca en pocos minutos; el Dispositivo lo canjea una vez por una credencial con refresh token rotatorio y hereda al usuario que lo vinculó. ADR-0010 y ADR-0011 (sustituido por ADR-0031, que lo mantiene) prevén este código para la app Android y el agente PC. Ver [identity.md §6.6](../../docs/modules/identity.md#66-vinculación-de-dispositivos).

## Alcance
- `IssueDeviceLinkCode` y `POST /api/devices/link-codes` (solo Sesión interactiva): código de 8 símbolos Crockford base32 (`XXXX-XXXX`), `DeviceLinkCodeLifetime`, solo hash guardado, uno vigente por usuario.
- `RedeemDeviceLinkCode` (implementa `IIdentityGrantService.RedeemDeviceLinkCodeAsync`): canje atómico, creación del `Device` del usuario del código, validación de `device_name` (1–64 caracteres) y `platform` (`android`, `windows`, `linux`).
- Grant `urn:devicecloud:params:oauth:grant-type:device_link_code` en `/connect/token` para el cliente `devicecloud-agent`; respuesta con tokens OAuth y `device_id`; Sesión `Device` con `DeviceRefreshLifetime`; `Device.CredentialId` = id de la Sesión.
- Normalización del código introducido (mayúsculas, sin guion, `O`→`0`, `I`/`L`→`1`).
- Límite de peticiones por dirección en el grant.
- Publicación de `DeviceLinked`; auditoría `identity.device.link_code_issued` e `identity.device.linked`.

## Fuera de alcance
- Listado, renombrado, revocación y reutilización de la credencial de Dispositivo (0029). Revinculación de un Dispositivo en `relink_required` sobre el mismo `Device` con un código de revinculación (0029, [Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): 0029 amplía este caso de uso y este grant sin cambiar su comportamiento para los códigos sin `deviceId`.
- Cliente de vinculación en el agente PC (E6) y en Android (E7). Creación del `DeviceRoot` (E2/E4).
- Pantalla (0037).

## Criterios de aceptación
```gherkin
Escenario: vinculación correcta
  Dado "diego" con Sesión interactiva que genera el código "K7QD-2M9X"
  Cuando un agente envía el grant de vinculación con ese código, "Portátil" y "linux"
  Entonces recibe access token, refresh token y device_id; existe un Device "Portátil" de "diego" y se audita identity.device.linked

Escenario: código usado dos veces
  Dado un código ya canjeado
  Cuando otro agente lo envía
  Entonces responde invalid_grant y no se crea ningún Device

Escenario: código caducado o sustituido
  Dado un código con más de DeviceLinkCodeLifetime o sustituido por otro más reciente
  Cuando se canjea
  Entonces responde invalid_grant, igual que para un código inventado

Escenario: canje concurrente
  Dado un código vigente
  Cuando dos agentes lo canjean a la vez
  Entonces solo uno obtiene credencial y existe un único Device

Escenario: generar código sin Sesión interactiva
  Dado el access token de un Device vinculado
  Cuando llama a POST /api/devices/link-codes
  Entonces responde 403 session_kind_not_allowed y se audita identity.access.denied

Escenario: un Dispositivo no puede gestionar usuarios
  Dado el access token de un Device vinculado por un superadmin
  Cuando llama a POST /api/admin/users
  Entonces responde 403 session_kind_not_allowed

Escenario: plataforma o nombre inválidos
  Dado un código vigente
  Cuando se canjea con platform "ios" o un nombre vacío
  Entonces responde invalid_request y el código sigue vigente

Escenario: fuerza bruta
  Dado más peticiones de canje de las permitidas por minuto desde la misma dirección
  Cuando se envía otra
  Entonces responde 429
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Normalización del código; caducidad y consumo único |
| Aplicación | `RedeemDeviceLinkCode` con fakes: usuario no `Active` en el momento del canje → `invalid_grant` |
| Integración | Grant completo con PostgreSQL; concurrencia; 403 de principales no interactivos; 429 |

## Notas de diseño
- Nombre del grant, formato del código y validación de `invalid_request` antes de consumir el código: decisiones locales.
- Responsabilidad de Dispositivos entre Identity y Backup ([Q18](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): credencial y estado en Identity; Jobs, `DeviceRoot` y última conexión operativa en Backup; comunicación por `Contracts`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
