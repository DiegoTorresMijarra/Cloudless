---
id: 0029
titulo: Gestionar, revocar y revincular Dispositivos vinculados con detección de reutilización de su credencial
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0007]
depende_de: [0024, 0028]
estado: pendiente
---

## Contexto
La credencial de un Dispositivo es un refresh token rotatorio de larga duración, revocable, con detección de reutilización que invalida toda la familia (decisión del usuario). La rotación general está en 0024; aquí se completa para Dispositivos y se añade su gestión. Decisión del usuario en [Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): un Dispositivo en `relink_required` se revincula **sobre el mismo `Device`**, conservando su `DeviceRoot`, sus Jobs y su historial. Ver [identity.md §6.5 y §6.6](../../docs/modules/identity.md#66-vinculación-de-dispositivos).

## Alcance
- `ListDevices` (`GET /api/devices`), `RenameDevice` (`PATCH /api/devices/{id}`) y `RevokeDevice` (`POST /api/devices/{id}/revoke`).
- Permisos: el propietario sobre los suyos; `superadmin` sobre todos; `admin` sobre Dispositivos de usuarios `user`.
- Revocar: `RevokedAt`, revocación de la Sesión (`IIdentityProvider.RevokeSessionsAsync` por Dispositivo), invalidación del código de revinculación vigente que lo tenga como destino, evento `DeviceRevoked`, auditoría `identity.device.revoked`.
- `ValidateSessionAsync` comprueba además que el Dispositivo no esté revocado.
- Estado derivado `status` (`active`, `relink_required`, `revoked`) en la respuesta de `GET /api/devices`.
- `Device.LastSeenAt` al refrescar (como mucho una vez por minuto).
- Reutilización de un refresh token de Dispositivo: se revoca la familia, `CredentialId` pasa a null y el Dispositivo queda en `relink_required` (decisión local). La gracia de `DeviceRefreshReuseLeeway` ([Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), la serialización de los canjes en gracia con una sola cadena superviviente y el invariante «la Sesión `Device` usada es `Device.CredentialId`» se implementan y prueban en **0034** (movidos en la revisión del PR #8 para que este issue no sea L). Mientras 0034 no esté hecho, la gracia es 0 s también para `Device` (más estricto).
- Invariante «la Sesión vigente es `Device.CredentialId`» ([Q64](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; identity.md §6.5): `OnRefreshTokenReuseDetectedAsync` anula `CredentialId` solo si coincide con la Sesión implicada; al vincular o revincular, `CredentialId` se fija con una actualización condicional (`WHERE CredentialId IS NULL AND RevokedAt IS NULL`) y, si no afecta a ninguna fila, se revoca la Sesión recién emitida y el canje responde `invalid_grant`.
- **Revinculación** ([Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), identity.md §6.6): `POST /api/devices/link-codes` con `{deviceId}` emite un código de revinculación (`DeviceLinkCode.TargetDeviceId`) solo para el propietario y solo si el Dispositivo está en `relink_required` (`404 device_not_found` si no existe o es de otro usuario, también para `admin` y `superadmin`; `409 device_not_relink_required` si está activo o revocado). Al canjearlo con el grant de 0028, `RedeemDeviceLinkCode` comprueba que el `Device` sigue en `relink_required`, es del usuario del código y tiene la misma plataforma (si no, `invalid_grant` sin consumir el código), asigna la credencial nueva al **mismo** `Device` (`CredentialId`, `RelinkedAt`), conserva nombre y plataforma, devuelve el mismo `device_id`, audita `identity.device.relinked` y **no** publica `DeviceLinked`.
- Puertos: `IDeviceLinkCodeRepository.FindActiveAsync` e `InvalidateActiveForDeviceAsync`; columnas `DeviceLinkCode.TargetDeviceId` y `Device.RelinkedAt` (migración).

## Fuera de alcance
- Revocación en cascada al desactivar el usuario (0033; invalida también los códigos de revinculación). Pantalla (0037). Cliente de revinculación en los agentes (E6, E7). Forzar `RelinkRequired` cuando el agente pierde la respuesta del canje ([Q69](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: issue 0135).

## Criterios de aceptación
```gherkin
Escenario: listar los propios Dispositivos
  Dado "diego" con dos Dispositivos, uno revocado
  Cuando llama a GET /api/devices
  Entonces obtiene el activo; con includeRevoked=true obtiene ambos

Escenario: revocar un Dispositivo
  Dado el Dispositivo "Portátil" de "diego" con Sesión activa
  Cuando "diego" llama a POST /api/devices/{id}/revoke
  Entonces su refresh token falla con invalid_grant, su access token recibe 401 y se audita identity.device.revoked

Escenario: refresh rotatorio de un Dispositivo
  Dado un Dispositivo con refresh token R1
  Cuando lo canjea
  Entonces recibe R2 con caducidad DeviceRefreshLifetime desde ahora y LastSeenAt se actualiza

Escenario: reutilización de la credencial
  Dado un Dispositivo cuyo R1 ya se canjeó por R2
  Cuando alguien presenta R1
  Entonces R2 deja de funcionar, se audita identity.session.reuse_detected y el Dispositivo aparece con status relink_required en GET /api/devices

Escenario: un token de la familia antigua no afecta al Dispositivo revinculado (Q64)
  Dado el Dispositivo "Portátil" revinculado con la Sesión S2 tras una reutilización en la Sesión S1
  Cuando alguien presenta un refresh token ya canjeado de S1
  Entonces responde invalid_grant, se audita identity.session.reuse_detected, CredentialId sigue siendo S2 y "Portátil" sigue active

Escenario: dos canjes de revinculación a la vez (Q64)
  Dado "Portátil" en relink_required
  Cuando el CredentialId se fija para una Sesión y, antes del commit de la otra, llega un segundo canje para el mismo Device (fixture con barrera)
  Entonces solo una Sesión queda en CredentialId, la otra se revoca y su canje responde invalid_grant

Escenario: la Sesión de un Dispositivo no depende del SecurityStamp
  Dado un Dispositivo vinculado con Sesión activa
  Cuando se regenera el SecurityStamp de su usuario (fixture)
  Entonces el refresh del Dispositivo sigue funcionando; y si el usuario pasa a Deactivated (fixture), falla con invalid_grant

Escenario: revocar un Dispositivo ajeno sin permiso
  Dado "lucia" (rol user) y un Dispositivo de "diego"
  Cuando "lucia" llama a POST /api/devices/{id}/revoke
  Entonces responde 404 device_not_found (no revela su existencia) y se audita identity.access.denied

Escenario: un admin revoca el Dispositivo de un user
  Dado un admin y un Dispositivo de un usuario user
  Cuando lo revoca
  Entonces responde 204

Escenario: revocar dos veces
  Dado un Dispositivo revocado
  Cuando se revoca de nuevo
  Entonces responde 409 device_already_revoked

Escenario: revincular reutiliza el mismo Device (Q34)
  Dado el Dispositivo "Portátil" (linux) de "diego" en relink_required tras una reutilización
  Cuando "diego" llama a POST /api/devices/link-codes con su deviceId y un agente canjea ese código con el grant de vinculación, "Otro nombre" y "linux"
  Entonces recibe tokens y el mismo device_id, GET /api/devices muestra un único "Portátil" con status active y RelinkedAt, no existe ningún Device nuevo de "diego", se audita identity.device.relinked y no se publica DeviceLinked

Escenario: código de revinculación para un Device inexistente
  Dado "diego" con Sesión interactiva
  Cuando llama a POST /api/devices/link-codes con un deviceId que no existe
  Entonces responde 404 device_not_found y no se genera ningún código

Escenario: código de revinculación para un Device que no está en relink_required
  Dado un Dispositivo de "diego" activo y otro revocado
  Cuando "diego" pide un código de revinculación para cualquiera de los dos
  Entonces responde 409 device_not_relink_required y no se genera ningún código

Escenario: código de revinculación para un Device de otro usuario
  Dado un Dispositivo de "diego" en relink_required
  Cuando "lucia" (user), un admin o el superadmin piden un código de revinculación con su deviceId
  Entonces responden 404 device_not_found, se audita identity.access.denied y el Dispositivo sigue en relink_required

Escenario: el Device cambia de estado antes del canje
  Dado un código de revinculación vigente para el Dispositivo "Portátil" de "diego"
  Cuando "diego" revoca "Portátil" y después un agente canjea el código
  Entonces el canje responde invalid_grant, igual que un código inventado, y "Portátil" sigue revocado

Escenario: revinculación con otra plataforma
  Dado un código de revinculación vigente para el Dispositivo "Portátil" (linux)
  Cuando un agente lo canjea con platform "windows"
  Entonces responde invalid_grant, no se asigna credencial y el código sigue vigente

Escenario: revincular un Device sin Sesión interactiva
  Dado el access token de otro Dispositivo vinculado de "diego"
  Cuando llama a POST /api/devices/link-codes con el deviceId de "Portátil"
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos por rol, evento y auditoría con fakes; `IssueDeviceLinkCode` con `deviceId` (propietario, estados, ajeno) y `RedeemDeviceLinkCode` con `TargetDeviceId` (estado, usuario, plataforma) |
| Integración | Revocación efectiva, reutilización (sin gracia; la gracia está en 0034), revinculación completa con el grant de 0028, actualizaciones condicionales de `CredentialId` con concurrencia y `LastSeenAt` con PostgreSQL y `TimeProvider` falso |

## Notas de diseño
- Para un `user` sin permiso se devuelve 404 en lugar de 403 para no revelar Dispositivos ajenos (decisión local); para un admin sobre un admin, 403 `user_not_manageable`.
- Revinculación (decisiones del agente al aplicar Q34): el código lo emite solo el propietario y fija el Dispositivo (el agente no envía ningún `device_id`, así que nadie reclama un `Device` por su identificador); un admin o el superadmin reciben 404 aunque puedan listar y revocar ese Dispositivo, porque la credencial resultante actúa como el usuario; la plataforma debe coincidir; `device_name` se ignora; no se publica `DeviceLinked` (el `DeviceRoot` ya existe, 0054). Coherente con la ACL de E3, que no tiene ACEs de Dispositivo: el alcance sale del `DeviceRoot`, que sigue siendo el mismo porque el `DeviceId` no cambia.
- Revocar la Sesión recién emitida cuando la actualización condicional de `CredentialId` no afecta a ninguna fila (Q64): decisión local; evita dejar una Sesión viva fuera de `CredentialId`.
- **Tamaño** (revisión del PR #8): con 17 escenarios sigue siendo grande, pero la mayoría son variantes cortas de permisos y estados de la misma API. No se divide en un issue nuevo porque su número sería mayor que el de los issues que ya dependen de 0029 (0033, 0034, 0037, 0039, 0054…); la parte de la credencial ya se ha movido a 0034. Queda en M.
- Un código de revinculación da acceso a todo el `DeviceRoot` y la comprobación de plataforma no es un control de seguridad ([Q65](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; identity.md §6.6). La pantalla avisa de revocar en lugar de revincular si se sospecha un robo (0037).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
