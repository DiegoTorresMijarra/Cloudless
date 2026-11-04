---
id: 0029
titulo: Gestionar y revocar Dispositivos vinculados con detección de reutilización de su credencial
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0007]
depende_de: [0024, 0028]
estado: pendiente
---

## Contexto
La credencial de un Dispositivo es un refresh token rotatorio de larga duración, revocable, con detección de reutilización que invalida toda la familia (decisión del usuario). La rotación general está en 0024; aquí se completa para Dispositivos y se añade su gestión. Ver [identity.md §6.5 y §6.6](../../docs/modules/identity.md#66-vinculación-de-dispositivos).

## Alcance
- `ListDevices` (`GET /api/devices`), `RenameDevice` (`PATCH /api/devices/{id}`) y `RevokeDevice` (`POST /api/devices/{id}/revoke`).
- Permisos: el propietario sobre los suyos; `superadmin` sobre todos; `admin` sobre Dispositivos de usuarios `user`.
- Revocar: `RevokedAt`, revocación de la Sesión (`IIdentityProvider.RevokeSessionsAsync` por Dispositivo), evento `DeviceRevoked`, auditoría `identity.device.revoked`.
- `ValidateSessionAsync` comprueba además que el Dispositivo no esté revocado.
- Estado derivado `status` (`active`, `relink_required`, `revoked`) en la respuesta de `GET /api/devices`.
- `Device.LastSeenAt` al refrescar (como mucho una vez por minuto).
- Reutilización de un refresh token de Dispositivo: se revoca la familia, `CredentialId` pasa a null y el Dispositivo queda en `relink_required` (decisión local). Qué hace una nueva vinculación con ese Dispositivo (mismo `DeviceId` o uno nuevo) queda pendiente de [Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); hasta entonces se crea otro `Device`.

## Fuera de alcance
- Revocación en cascada al desactivar el usuario (0033). Pantalla (0037).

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
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos por rol, evento y auditoría con fakes |
| Integración | Revocación efectiva, reutilización y `LastSeenAt` con PostgreSQL y `TimeProvider` falso |

## Notas de diseño
- Para un `user` sin permiso se devuelve 404 en lugar de 403 para no revelar Dispositivos ajenos (decisión local); para un admin sobre un admin, 403 `user_not_manageable`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
