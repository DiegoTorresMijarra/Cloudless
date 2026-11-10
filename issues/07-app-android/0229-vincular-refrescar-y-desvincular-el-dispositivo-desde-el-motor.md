---
id: 0229
titulo: Vincular, refrescar con gracia y desvincular el Dispositivo desde el motor
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0010, ADR-0033]
depende_de: [0028, 0034, 0182, 0222, 0226, 0228]
estado: pendiente
---

## Contexto
La credencial del Dispositivo es el refresh token rotatorio de su Sesión `Device`. Reglas de [identity.md §6.5](../../docs/modules/identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización) y de E6 ([agente-pc.md §7.2](../../docs/modules/agente-pc.md#72-refresco-rotatorio-gracia-y-persistencia-atómica)), aplicadas en Android ([app-android.md §8](../../docs/modules/app-android.md#8-credencial-y-sesión-del-dispositivo)).

## Alcance
- `DeviceSession` en `:engine`: `link(code, deviceName)` con el grant de vinculación (`client_id=devicecloud-agent`, `platform=android`), guardando la credencial **antes** de devolver, en el estado `LinkPendingConfirmation` (sin leer Jobs ni copiar) y devolviendo la cuenta dueña (`dc_owner_user_name`, `dc_owner_display_name`, 0222); `confirmLink()` pasa a `Active` y `rejectLink()` desvincula con `revoke` y borra la credencial (revisión del PR #16, N11); `accessToken()` con refresco cuando queda menos de un tercio de `expires_in` (medido con `elapsedRealtime`); `unlink(mode)` con `POST /api/devices/me/unlink` (`relink`/`revoke`) o solo local.
- Refresco: `Mutex` único; conectividad comprobada antes de presentar el refresh; un fallo antes de enviar no abre la gracia; `TokenRequestTimeout` 4 s con la respuesta tardía **descartada** y hasta 2 reintentos con el mismo R1 dentro de la gracia; **persistir antes de usar** en un contexto no cancelable; si el guardado falla, R2 en memoria, ninguna otra petición y reintentos del guardado.
- Estados: `None`, `LinkPendingConfirmation`, `Active`, `RelinkRequired`, `LinkOutcomeUnknown` (respuesta del canje perdida), `CredentialUnreadable`, `ProtocolUnsupported`, `CredentialNotPersisted`.
- `invalid_grant` o `401` tras refrescar → `RelinkRequired` y ninguna petición más hasta otra vinculación. Credencial ilegible (0228) → se borra y `RelinkRequired`.
- Revinculación con otro `deviceId` → el motor borra el índice y empieza sin línea base.

## Fuera de alcance
- Confirmación nativa y pantallas (0246, 0247).

## Criterios de aceptación
```gherkin
Escenario: vincular
  Dado un código de vinculación válido de "lucia"
  Cuando el motor llama a link con el nombre "Pixel de Lucía"
  Entonces la credencial queda guardada, el estado es LinkPendingConfirmation con la cuenta dueña "lucia" y no se lee ningún Job hasta confirmLink, que pasa a Active

Escenario: permiso denegado por el usuario a la cuenta dueña
  Dado un móvil en LinkPendingConfirmation con la cuenta dueña "pablo"
  Cuando se llama a rejectLink
  Entonces el motor llama a POST /api/devices/me/unlink con revoke true, borra la credencial y el estado vuelve a None

Escenario: respuesta perdida del refresco dentro de la gracia
  Dado R1 vigente y un servidor que rota a R2 pero cuya respuesta tarda 6 s
  Cuando vence el timeout de 4 s y el motor reintenta con R1
  Entonces la respuesta tardía se descarta, el reintento obtiene R2' y la Sesión no se revoca

Escenario: error, el proceso muere entre recibir y guardar R2
  Dado un refresco que obtiene R2 y un guardado que se interrumpe
  Cuando el motor arranca de nuevo más tarde que la gracia y presenta R1
  Entonces el servidor responde invalid_grant y el estado pasa a RelinkRequired sin más peticiones

Escenario: error, el guardado de R2 falla
  Dado un CredentialStore que falla al guardar
  Cuando se rota el refresh
  Entonces el motor conserva R2 en memoria, no hace ninguna otra petición y reintenta el guardado con espera exponencial

Escenario: permiso denegado, Dispositivo revocado
  Dado el Dispositivo revocado desde la PWA
  Cuando el motor refresca
  Entonces recibe invalid_grant, pasa a RelinkRequired y no vuelve a llamar a /connect/token en bucle

Escenario: código caducado
  Dado un código ya usado
  Cuando el motor llama a link
  Entonces devuelve invalid_grant y no guarda nada

Escenario: respuesta perdida del canje
  Dado un canje que llega al servidor y cuya respuesta se pierde
  Cuando vence el tiempo
  Entonces el estado es LinkOutcomeUnknown y no se reintenta con el mismo código

Escenario: desvincular con respuesta perdida
  Dado unlink relink cuya respuesta se pierde
  Cuando se repite y el servidor responde 401 o 409 device_not_active
  Entonces cuenta como éxito y se borran la credencial y el estado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Máquina de estados con `mockwebserver` y los dobles de 0227: gracia, respuesta tardía, fallo de guardado, contexto no cancelable ante una `StopSignal`, `invalid_grant`, respuesta perdida del canje y de `unlink` |
| Integración | Contra el servidor en proceso de .NET en la CI del motor (vinculación, refresco con respuesta perdida contra la gracia real de 0034, `unlink`) |

## Notas de diseño
- Si el refresco con respuesta perdida no funciona contra el servidor real, el fallo es de 0034 y se corrige allí, diciéndolo en el PR.
- El código de vinculación no se guarda en ningún sitio.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
