---
id: 0073
titulo: Bloquear los intentos fallidos por cuenta y dirección de origen en el perfil expuesto a Internet
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0018, ADR-0008]
depende_de: [0019, 0023, 0027]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q32](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta). La política de bloqueo no cambia: 5 fallos consecutivos y `LockoutDuration` configurable. Pero en el perfil expuesto a Internet (perfil 3 de [ADR-0018](../../docs/adr/0018-exposicion-red.md)) el bloqueo se aplica por **cuenta y dirección de origen**. Así, un tercero que conozca un nombre de usuario solo bloquea su propia dirección y no al usuario legítimo. La otra mitad de Q32 es la recuperación fuera de banda del superadmin (issue 0040). Ver [identity.md §2.3, §8 y §9](../../docs/modules/identity.md#9-seguridad).

## Alcance
- Ajuste `LockoutScope` en `IIdentitySettings` (0019): `Account` (por defecto, perfiles LAN y VPN) o `AccountAndSourceAddress` (perfil Internet). ADR-0018 dice que la aplicación no depende del perfil, así que el modo se elige por configuración. `deploy/README.md` indica que el perfil Internet debe fijar `Identity__LockoutScope=AccountAndSourceAddress`.
- Agregado `LoginLockout(UserId, SourceAddress, FailedCount, LockoutEndsAt?, LastFailureAt)` con clave `(UserId, SourceAddress)`, en el esquema `identity` con su migración, y puerto `ILoginLockoutStore` (identity.md §3.1).
- `AuthenticatePassword` (0023) con `AccountAndSourceAddress`:
  - Cuenta los fallos y aplica el bloqueo sobre el par (usuario, dirección de origen) con el mismo umbral (5) y la misma duración.
  - Durante el bloqueo del par no se comprueba la contraseña desde esa dirección.
  - Un login correcto pone a 0 el contador de ese par.
  - En este modo no se usan `User.FailedLoginCount` ni `User.LockoutEndsAt`.
  - Un nombre de usuario inexistente no crea filas: lo frena el límite de peticiones por dirección.
- `ChangeOwnPassword` (0027): con `AccountAndSourceAddress`, un fallo de la contraseña actual cuenta para el par de la dirección de la petición.
- El desbloqueo borra todos los pares del usuario: `UnlockUser` (0027), la aceptación de un restablecimiento (`AcceptInvitation` con `PasswordReset`) y `RecoverAccess` (0040, cuando exista), que usan la misma operación de desbloqueo.
- Limpieza: en cada login correcto se borran las filas de ese usuario sin bloqueo vigente cuyo último fallo tenga más de 30 días **(decisión local)**.
- Auditoría: `identity.user.locked` con `SourceAddress` y `Details.scope = account_and_source`; `identity.user.unlocked` sin cambios.

## Fuera de alcance
- Cambiar el umbral o la política de contraseñas ([Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
- Configurar `ForwardedHeaders` y los proxies de confianza ([Q35](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), sigue abierta).
- Comando de recuperación (0040).
- Mostrar los pares bloqueados en la PWA (el detalle de usuario de 0036 refleja el bloqueo por cuenta).

## Criterios de aceptación
```gherkin
Escenario: un tercero no bloquea al usuario legítimo
  Dado LockoutScope = AccountAndSourceAddress y el usuario Active "diego"
  Cuando desde la dirección 203.0.113.7 se envían 5 contraseñas incorrectas para "diego"
  Entonces se audita identity.user.locked con esa dirección, y "diego" inicia sesión correctamente desde 198.51.100.20

Escenario: el par bloqueado no comprueba la contraseña
  Dado el par ("diego", 203.0.113.7) bloqueado
  Cuando desde 203.0.113.7 se envía la contraseña correcta antes de LockoutDuration
  Entonces responde 401 invalid_credentials, igual que cualquier otro fallo

Escenario: modo por defecto sin cambios
  Dado LockoutScope sin configurar
  Cuando desde una dirección se envían 5 contraseñas incorrectas para "diego"
  Entonces la cuenta queda bloqueada desde cualquier dirección (comportamiento de 0023) y no se escribe ninguna fila LoginLockout

Escenario: el desbloqueo limpia todos los pares
  Dado "diego" con pares bloqueados desde dos direcciones
  Cuando un admin llama a POST /api/admin/users/{id}/unlock
  Entonces "diego" puede iniciar sesión desde ambas direcciones y se audita identity.user.unlocked

Escenario: permiso denegado al desbloquear
  Dado "lucia" con rol user y "diego" con un par bloqueado
  Cuando "lucia" llama a POST /api/admin/users/{id}/unlock sobre "diego"
  Entonces responde 403, se audita identity.access.denied y el par sigue bloqueado

Escenario: usuario inexistente
  Dado LockoutScope = AccountAndSourceAddress
  Cuando se envían 20 intentos para un nombre que no existe desde una dirección
  Entonces las respuestas son idénticas a las de contraseña incorrecta, no se crea ninguna fila LoginLockout y el límite de peticiones responde 429 al superarse

Escenario: valor de configuración no válido
  Dado Identity__LockoutScope = "PerIp"
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste LockoutScope
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | `LoginLockout`: umbral, duración, reinicio con un login correcto, sin comprobación durante el bloqueo |
| Aplicación | `AuthenticatePassword` y `ChangeOwnPassword` en ambos modos con fakes; desbloqueo que limpia los pares; auditoría con la dirección |
| Integración | PostgreSQL (Testcontainers) y `WebApplicationFactory` simulando dos direcciones de origen; migración; validación del ajuste al arrancar |

## Notas de diseño
- La dirección de origen es la que da ASP.NET Core (`HttpContext.Connection.RemoteIpAddress`). Detrás de un proxy depende de `ForwardedHeaders` (Q35). Si está mal configurado y todas las peticiones llegan con la IP del proxy, el modo por par se comporta como el bloqueo por cuenta: no empeora la situación de partida.
- **Riesgo residual**: un atacante con muchas direcciones obtiene 5 intentos por dirección y por `LockoutDuration`. Lo mitigan el límite de peticiones por dirección y la política de contraseñas (Q15, abierta). Se registra en el PR.
- Elegir el modo por un ajuste (y no detectando el perfil) es una decisión local, coherente con "la app no depende del perfil" de ADR-0018.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
