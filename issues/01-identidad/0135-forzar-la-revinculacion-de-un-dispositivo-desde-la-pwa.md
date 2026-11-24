---
id: 0135
titulo: Forzar la revinculación de un Dispositivo que no llegó a conectarse
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0007]
depende_de: [0029, 0034, 0037]
estado: pendiente
---

## Contexto
`ValidateSessionAsync` solo acepta la Sesión `Device` vigente (`SessionId == Device.CredentialId`, [Q64](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), issue 0034). Si el agente pierde la respuesta del canje de vinculación o de revinculación, el `Device` queda `Active` con una credencial que nadie tiene, y no se puede revincular porque solo se revincula un Dispositivo en `RelinkRequired` (0029). Decisión del usuario en [Q69](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta, 2026-11-06): el propietario puede **forzar `RelinkRequired`** desde la PWA y revincularlo después sobre el mismo `Device`, con su `DeviceRoot`. Ver [identity.md §6.6](../../docs/modules/identity.md#66-vinculación-de-dispositivos), punto 7.

0029 ya tiene 17 escenarios; este caso va en un issue aparte para que ninguno de los dos pase de M.

## Alcance
- Caso de uso `ForceDeviceRelink` y endpoint `POST /api/devices/{id}/force-relink` → `204`.
- Lectura del `Device` y actualización condicional `UPDATE … SET CredentialId = NULL WHERE Id = @device AND CredentialId = @leído AND RevokedAt IS NULL`. Solo si afecta a una fila, se revoca **solo la Sesión `@leído`** (`IIdentityProvider.RevokeSessionsAsync` filtrado por esa Sesión), no todas las del Dispositivo: si entre la actualización y la revocación el propietario ya revinculó, la Sesión nueva no se toca (decisión del agente, revisión del PR #10). Auditoría `identity.device.relink_forced` con `TargetId` = el Dispositivo.
- La revocación es idempotente: si falla tras la actualización, la Sesión `@leído` ya no es la vigente y `ValidateSessionAsync` la rechaza igualmente (identity.md §6.5); un reintento la revoca.
- Permisos: solo el **propietario** del Dispositivo, con sesión interactiva (`InteractiveSession`). Un `admin` gestor o el `superadmin` reciben `404 device_not_found`, como al pedir un código de revinculación (0029); para cortar un Dispositivo ajeno siguen teniendo `RevokeDevice`.
- Sin evento nuevo: las Ejecuciones abiertas del Dispositivo se cierran como en cualquier `relink_required` (reconciliación de backup.md §6.11, issue 0122), y si se revincula antes de la siguiente pasada, la Ejecución abierta antes de `RelinkedAt` se cierra al abrir la nueva o en esa pasada (0122).
- Matriz de permisos de 0039: se añade `POST /api/devices/{id}/force-relink` (propietario `204`; otro usuario, admin gestor y superadmin `404 device_not_found`; Dispositivo, Token y Sesión `OAuthClient` `403 interactive_session_required`).
- PWA (`/devices`, pantalla de 0037): acción «Este equipo no llegó a conectarse» en cada Dispositivo `active`, con confirmación que avisa de que un agente que sí tenga la credencial dejará de funcionar hasta revincularlo. Tras confirmar, la fila pasa a `relink_required` y muestra «Revincular» (0037).

## Fuera de alcance
- Revinculación y su código (0029, 0037). Cliente de revinculación en los agentes (E6, E7). Cierre de las Ejecuciones (0122).

## Criterios de aceptación
```gherkin
Escenario: forzar la revinculación de un Dispositivo que no llegó a conectarse (Q69)
  Dado el Dispositivo "Portátil" de "diego" en active cuyo agente perdió la respuesta del canje (fixture)
  Cuando "diego" llama a POST /api/devices/{id}/force-relink con su Sesión Pwa
  Entonces responde 204, GET /api/devices muestra "Portátil" con status relink_required, su Sesión queda revocada y se audita identity.device.relink_forced

Escenario: revincular después sobre el mismo Device
  Dado "Portátil" pasado a relink_required con force-relink
  Cuando "diego" pide un código de revinculación con su deviceId y un agente lo canjea con platform "linux"
  Entonces recibe el mismo device_id, "Portátil" vuelve a active con el mismo DeviceRoot y no existe ningún Device nuevo de "diego"

Escenario: la credencial anterior deja de funcionar
  Dado "Portátil" con una Sesión vigente cuyo refresh token tiene un agente de prueba
  Cuando "diego" fuerza la revinculación
  Entonces el refresh del agente responde invalid_grant y su access token recibe 401

Escenario: permiso denegado al admin gestor y al superadmin
  Dado "Portátil" de "diego" (rol user), un admin que tiene asignado a "diego" y el superadmin
  Cuando cualquiera de los dos llama a POST /api/devices/{id}/force-relink
  Entonces responde 404 device_not_found, se audita identity.access.denied y "Portátil" sigue active

Escenario: permiso denegado a otro usuario
  Dado "lucia" (rol user) y "Portátil" de "diego"
  Cuando "lucia" llama a POST /api/devices/{id}/force-relink
  Entonces responde 404 device_not_found y se audita identity.access.denied

Escenario: sin sesión interactiva
  Dado el access token de otro Dispositivo de "diego", un Token de "diego" o una Sesión OAuthClient de "diego"
  Cuando llama a POST /api/devices/{id}/force-relink sobre "Portátil"
  Entonces el Dispositivo recibe 403 session_kind_not_allowed y el Token y la Sesión OAuthClient, 403 interactive_session_required

Escenario: Dispositivo ya en relink_required o revocado
  Dado un Dispositivo de "diego" en relink_required y otro revocado
  Cuando "diego" fuerza la revinculación de cualquiera de los dos
  Entonces responde 409 device_not_active y no se audita identity.device.relink_forced

Escenario: carrera con una reutilización detectada
  Dado "Portátil" con CredentialId S1 y, entre la lectura y la actualización condicional de force-relink, una reuse_detected de S1 que anula CredentialId (fixture con barrera)
  Cuando force-relink intenta anular CredentialId
  Entonces la actualización no afecta a ninguna fila, responde 409 device_not_active, "Portátil" queda en relink_required y no se audita identity.device.relink_forced

Escenario: la PWA ofrece la acción solo en Dispositivos activos
  Dado "diego" en /devices con un Dispositivo active, otro en relink_required y otro revocado
  Cuando abre la lista
  Entonces solo el activo muestra «Este equipo no llegó a conectarse»; al confirmarla la fila pasa a relink_required con «Revincular»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos (propietario, admin gestor, superadmin, otro usuario, Dispositivo o Token), estados y auditoría con fakes |
| Integración | Endpoint con PostgreSQL y OpenIddict: revocación efectiva, actualización condicional con barrera, revinculación completa posterior con el grant de 0028 |
| E2E (Playwright) | Acción y confirmación en `/devices`, cambio de estado y botón «Revincular» |

## Notas de diseño
- Solo el propietario (decisión del agente al aplicar Q69, coherente con 0029): forzar la revinculación solo sirve para pedir después un código de revinculación, que solo puede pedir el propietario. El admin gestor y el superadmin conservan `RevokeDevice`.
- Código `409 device_not_active` y la actualización condicional sobre el `CredentialId` leído: decisión del agente, con el mismo patrón que las escrituras condicionales de Q64. Si otra operación cambió el estado entre la lectura y la escritura (una `reuse_detected` o una revocación), no se audita un forzado que no ha ocurrido.
- **Tamaño**: M, porque incluye el endpoint y la acción de la PWA; se mantiene en un solo issue porque la acción de la PWA no se puede probar sin el endpoint y ambas partes son pequeñas.
- Sin evento de dominio: Backup ya trata `RelinkRequired` con su reconciliación (0122), igual que tras una `reuse_detected`, y compara `StartedAt` con `RelinkedAt` para no dejar al agente revinculado una Ejecución anterior.
- Revocar solo la Sesión `@leído` en lugar de todas las del Dispositivo: decisión del agente (opción elegida frente a meter la revocación y la actualización condicional en la misma transacción, que dependería de que el almacén de OpenIddict comparta la transacción).
- Con Q69, una sesión PWA robada puede llevar a `RelinkRequired` cualquier Dispositivo activo de su usuario y revincularlo; no es una escalada respecto a lo que esa sesión ya puede hacer (emitir Tokens). Sin mitigaciones nuevas (identity.md §6.6, punto 6).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
