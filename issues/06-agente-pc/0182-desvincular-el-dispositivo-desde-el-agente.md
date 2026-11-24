---
id: 0182
titulo: Desvincular el Dispositivo desde el propio agente
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0031]
depende_de: [0029, 0108, 0135]
estado: pendiente
---

## Contexto
El CLI del agente tiene `unlink` (decisión del usuario para E6). Revocar solo la propia Sesión dejaría el `Device` activo con una credencial muerta (el caso de Q69). Propuesta aplicada en [Q101](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) y confirmada por el usuario el 2026-11-09: `unlink` deja el Dispositivo en `relink_required` (revinculable sobre el mismo `Device`, Q34) y `--revoke` lo revoca. Ver [identity.md §13](../../docs/modules/identity.md#13-ampliaciones-de-e6).

## Alcance
- `POST /api/devices/me/unlink {revoke}` con la política `DeviceSession`.
- `ReleaseOwnDeviceCredential` (`revoke: false`): actualización condicional de `CredentialId` a null con la Sesión actual, revocación de esa Sesión, `409 device_not_active` si no afecta a ninguna fila; sin evento.
- `revoke: true`: `RevokeDevice` con el principal del Dispositivo (`RevokedByUserId = null`), invalidación del código de revinculación vigente y `DeviceRevoked`.
- Auditoría `identity.device.unlinked` con `Details.revoke`.

## Fuera de alcance
- La orden `unlink` del CLI (0220). Pantallas (la PWA ya muestra `relink_required` y revocado, 0037).

## Criterios de aceptación
```gherkin
Escenario: desvincular conservando el Dispositivo
  Dado el "Portátil" de "lucia" activo con su Sesión Device S1
  Cuando el agente llama a POST /api/devices/me/unlink con revoke false
  Entonces responde 204, el "Portátil" queda en relink_required, S1 está revocada y se audita identity.device.unlinked con revoke false
  Y "lucia" puede pedir un código de revinculación para el "Portátil" y canjearlo sobre el mismo deviceId

Escenario: desvincular revocando
  Dado el "Portátil" activo
  Cuando el agente llama con revoke true
  Entonces responde 204, el "Portátil" queda revocado, se publica DeviceRevoked y Backup cancela su Ejecución activa con device_revoked

Escenario: error, la Sesión ya no es la vigente
  Dado que "lucia" forzó la revinculación del "Portátil" (CredentialId null) mientras S1 seguía en memoria del agente
  Cuando el agente llama con S1
  Entonces responde 401 (la Sesión ya no es válida) y nada cambia

Escenario: permiso denegado a una Sesión Pwa
  Dado "lucia" en Sesión Pwa
  Cuando llama a POST /api/devices/me/unlink
  Entonces responde 403 device_session_required

Escenario: error, segunda llamada tras una respuesta perdida (N6)
  Dado que el agente llamó a unlink con revoke false, el servidor lo aplicó y la respuesta se perdió
  Cuando el agente repite la llamada con la misma Sesión
  Entonces responde 401 (la Sesión ya está revocada), el Dispositivo sigue en relink_required y no se audita una segunda desvinculación

Escenario: solo su propio Dispositivo
  Dado el "Móvil" y el "Portátil" de "lucia"
  Cuando el agente del "Móvil" llama a unlink
  Entonces solo el "Móvil" cambia de estado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Ambos modos con fakes, actualización condicional que no afecta a filas, auditoría |
| Integración | Con OpenIddict y PostgreSQL: Sesión revocada, revinculación posterior sobre el mismo `Device`, evento `DeviceRevoked` y cierre de Ejecuciones (0122) |

## Notas de diseño
- El `Device` se toma del claim `dc_device` de la Sesión; el cuerpo no lleva identificador.
- Riesgo aceptado (identity.md §13.1): una credencial robada puede desvincular o revocar su Dispositivo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
