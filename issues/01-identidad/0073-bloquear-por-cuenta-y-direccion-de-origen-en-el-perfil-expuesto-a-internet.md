---
id: 0073
titulo: Bloquear los intentos fallidos por cuenta y dirección de origen en el perfil expuesto a Internet
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0018, ADR-0008]
depende_de: [0012, 0019, 0023, 0027, 0036, 0060]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q32](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta). La política de bloqueo no cambia: 5 fallos consecutivos y `LockoutDuration` configurable. En el perfil expuesto a Internet (perfil 3 de [ADR-0018](../../docs/adr/0018-exposicion-red.md)), los fallos se cuentan **por cuenta y dirección de origen, además de por cuenta**:
- El bloqueo por par (cuenta, dirección) con umbral 5 evita que un tercero bloquee al usuario legítimo desde una sola dirección.
- El bloqueo por cuenta se mantiene como **capa adicional**, con un umbral más alto. Así un atacante con muchas direcciones no consigue intentos ilimitados.

La otra mitad de Q32 es la recuperación fuera de banda del superadmin (issue 0040). Ver [identity.md §2.3, §8 y §9](../../docs/modules/identity.md#9-seguridad).

**Precondición cumplida: [Q35](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta.** La dirección de origen detrás del proxy sale de `ForwardedHeaders`, que el issue 0012 deja **desactivado por defecto** y, con el perfil `proxy` (Caddy), activado **solo** para los proxies declarados en configuración (`KnownProxies`/`KnownNetworks`). Si el Host confiara en un `X-Forwarded-For` que el cliente puede falsificar, el bloqueo por par no protegería nada y solo quedaría la capa por cuenta, con su umbral alto. Por eso el Host no arranca con `AccountAndSourceAddress` salvo que `Network:ForwardedHeaders:Enabled = true` y la lista de proxies de confianza (`KnownProxies` y `KnownNetworks`) no esté vacía (misma regla en identity.md §9 y en 0012).

## Alcance
- Ajustes en `IIdentitySettings` (0019):
  - `LockoutScope`: `Account` (por defecto, perfiles LAN y VPN) o `AccountAndSourceAddress` (perfil Internet). ADR-0018 dice que la aplicación no depende del perfil, así que el modo se elige por configuración. `deploy/README.md` indica que el perfil Internet debe fijar `Identity__LockoutScope=AccountAndSourceAddress`.
  - `AccountLockoutThresholdInternet`: umbral de la capa por cuenta en ese modo. **50 por defecto, configurable (valor confirmado por el usuario); rango 20–500 (decisión local).**
- **Dirección de origen normalizada**:
  - IPv4 completa.
  - IPv6 recortada a su prefijo **/64**, para que una sola máquina con un /64 no disponga de 2^64 pares.
  - IPv4 mapeada en IPv6 (`::ffff:a.b.c.d`) se trata como IPv4.
- Agregado `LoginLockout(UserId, SourceAddress, FailedCount, LockoutEndsAt?, LastFailureAt)` con clave `(UserId, SourceAddress)` (dirección ya normalizada), en el esquema `identity` con su migración, y puerto `ILoginLockoutStore` (identity.md §3.1).
- `AuthenticatePassword` (0023) con `AccountAndSourceAddress`:
  - **Orden de comprobaciones** (revisión del PR #4, N3):
    1. Normalizar la dirección de origen.
    2. Buscar el usuario. Si no existe: verificación contra el hash ficticio, `401 invalid_credentials` y **ninguna fila**.
    3. Si la **cuenta** está bloqueada: verificación contra el hash ficticio, `401` y **no se crea ni se actualiza ninguna fila** de par ni contador.
    4. Si el **par** está bloqueado: verificación contra el hash ficticio, `401` y sin contar el intento.
    5. Verificar la contraseña (y después el estado del usuario, como en 0023). Fallo → capas por par y por cuenta; acierto → contadores a 0.
  - En los caminos bloqueados (pasos 3 y 4) se hace **siempre** la verificación contra el hash ficticio, igual que con un usuario inexistente, para que el tiempo de respuesta no revele si la cuenta o el par están bloqueados (N2).
  - **Capa por par**: 5 fallos consecutivos desde el mismo par bloquean el par durante `LockoutDuration`. Mientras dure, no se comprueba la contraseña desde esa dirección ni se cuentan intentos. **Al bloquearse el par, su `FailedCount` vuelve a 0** (N1).
  - **Capa por cuenta**: cada fallo con la contraseña comprobada suma también a `User.FailedLoginCount`. Al llegar a `AccountLockoutThresholdInternet`, `User.LockoutEndsAt = ahora + LockoutDuration`, **`User.FailedLoginCount` vuelve a 0** (N1) y la cuenta queda bloqueada desde cualquier dirección, igual que en el modo `Account`. Así, al vencer el bloqueo hacen falta otros `AccountLockoutThresholdInternet` fallos para volver a bloquearla.
  - **Incrementos atómicos** (N4): el par con `ILoginLockoutStore.RegisterFailureAsync` (`INSERT … ON CONFLICT … DO UPDATE SET FailedCount = FailedCount + 1 … RETURNING FailedCount`) y la cuenta con `UPDATE … SET FailedLoginCount = FailedLoginCount + 1 … RETURNING`; el bloqueo con un `UPDATE` condicional (`TryLockAsync`, `WHERE FailedCount >= umbral`) que pone el contador a 0. Sin lectura-modificación-escritura: dos fallos simultáneos nunca se pierden y solo una petición bloquea y audita.
  - Un login correcto pone a 0 el contador de su par y el de la cuenta.
  - Un nombre de usuario inexistente no crea filas.
- **Límite de peticiones** (N4): la partición del *rate limiter* de login, token, invitaciones y setup es la misma dirección normalizada (IPv4 completa, IPv6 /64) en cualquier `LockoutScope`.
- `ChangeOwnPassword` (0027): un fallo de la contraseña actual cuenta en las dos capas (el par de la dirección de la petición y la cuenta).
- **Desbloqueo**: la operación de desbloqueo de `Identity.Application` (la de `UnlockUser`, 0027) pasa a borrar también todos los pares del usuario. La usan:
  - `UnlockUser`.
  - La aceptación de un restablecimiento (`AcceptInvitation` con `PasswordReset`).
  - `RecoverAccess` (0040). El issue 0040 está obligado a usar esa misma operación, así que también limpia los pares, se implemente antes o después que este.
- **Detalle de usuario**: `GET /api/admin/users/{id}` añade `lockedSourceCount` (pares con bloqueo vigente) a `UserDetail`, junto al bloqueo por cuenta. La pantalla de detalle de 0036 muestra "Bloqueado desde N direcciones" y habilita "Desbloquear" si `lockedSourceCount > 0` o la cuenta está bloqueada.
- Limpieza: en cada login correcto se borran las filas de ese usuario sin bloqueo vigente cuyo último fallo tenga más de 30 días **(decisión local)**. Además, un **barrido periódico** (trabajo diario en `DeviceCloud.Jobs`, `ILoginLockoutStore.SweepAsync` por lotes; **usa la infraestructura de `DeviceCloud.Jobs` e `IMaintenanceLock` que crea 0060**, por eso 0073 depende de 0060: auditoría de coherencia, 2026-11-24) aplica el mismo criterio a todos los usuarios, para que no se acumulen filas de pares de usuarios que nunca vuelven a entrar (N3).
- Auditoría: `identity.user.locked` con `SourceAddress` y `Details.scope` (`account` o `account_and_source`); `identity.user.unlocked` sin cambios.

## Fuera de alcance
- Cambiar el umbral de 5 o la duración. La política de contraseñas ya sigue NIST SP 800-63B ([Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; issue 0018) y no cambia el bloqueo.
- Configurar `ForwardedHeaders` y los proxies de confianza: lo hace el issue 0012 (Q35, resuelta).
- Retardo creciente entre intentos (alternativa no elegida).
- Comando de recuperación (0040).

## Criterios de aceptación
```gherkin
Escenario: un tercero no bloquea al usuario legítimo desde una dirección
  Dado LockoutScope = AccountAndSourceAddress y el usuario Active "diego"
  Cuando desde la dirección 203.0.113.7 se envían 5 contraseñas incorrectas para "diego"
  Entonces se audita identity.user.locked con esa dirección y Details.scope = account_and_source, y "diego" inicia sesión correctamente desde 198.51.100.20

Escenario: el par bloqueado no comprueba la contraseña
  Dado el par ("diego", 203.0.113.7) bloqueado
  Cuando desde 203.0.113.7 se envía la contraseña correcta antes de LockoutDuration
  Entonces responde 401 invalid_credentials, igual que cualquier otro fallo

Escenario: la capa por cuenta frena un ataque desde muchas direcciones
  Dado LockoutScope = AccountAndSourceAddress y AccountLockoutThresholdInternet = 50
  Cuando se envían 50 contraseñas incorrectas para "diego" desde 10 direcciones distintas (5 por dirección)
  Entonces se audita identity.user.locked con Details.scope = account y "diego" no puede iniciar sesión desde ninguna dirección hasta LockoutDuration o un desbloqueo

Escenario: al vencer el bloqueo los contadores empiezan de cero
  Dado LockoutScope = AccountAndSourceAddress, AccountLockoutThresholdInternet = 50 y la cuenta de "diego" bloqueada por la capa por cuenta
  Cuando pasa LockoutDuration y se envía una contraseña incorrecta para "diego" desde una dirección nueva
  Entonces la cuenta no se vuelve a bloquear (FailedLoginCount = 1 y el par nuevo con FailedCount = 1), y hacen falta otros 49 fallos para bloquearla de nuevo

Escenario: con la cuenta bloqueada no se crean pares y el tiempo no lo revela
  Dado la cuenta de "diego" bloqueada
  Cuando se envía una contraseña desde una dirección sin fila LoginLockout
  Entonces responde 401 invalid_credentials tras una verificación contra el hash ficticio y no se crea ninguna fila LoginLockout

Escenario: fallos simultáneos no se pierden
  Dado LockoutScope = AccountAndSourceAddress y el par ("diego", 203.0.113.7) sin fallos
  Cuando llegan a la vez 5 contraseñas incorrectas desde esa dirección
  Entonces el par queda bloqueado y se audita una sola vez identity.user.locked con Details.scope = account_and_source

Escenario: IPv6 se agrupa por /64
  Dado LockoutScope = AccountAndSourceAddress
  Cuando se envían 5 contraseñas incorrectas para "diego" desde 2001:db8:1:1::a, ::b, ::c, ::d y ::e
  Entonces el par ("diego", 2001:db8:1:1::/64) queda bloqueado y una sexta petición desde 2001:db8:1:1::f recibe 401 sin comprobar la contraseña

Escenario: modo por defecto sin cambios
  Dado LockoutScope sin configurar
  Cuando desde una dirección se envían 5 contraseñas incorrectas para "diego"
  Entonces la cuenta queda bloqueada desde cualquier dirección (comportamiento de 0023) y no se escribe ninguna fila LoginLockout

Escenario: el desbloqueo limpia los pares y la cuenta
  Dado "diego" con pares bloqueados desde dos direcciones
  Cuando un admin consulta GET /api/admin/users/{id} y después llama a POST /api/admin/users/{id}/unlock
  Entonces la consulta devuelve lockedSourceCount = 2, tras el desbloqueo "diego" inicia sesión desde ambas direcciones y se audita identity.user.unlocked

Escenario: aceptar un restablecimiento limpia los pares
  Dado "diego" con un par bloqueado y un enlace de restablecimiento vigente
  Cuando acepta el restablecimiento con una contraseña nueva
  Entonces puede iniciar sesión desde la dirección que estaba bloqueada

Escenario: permiso denegado al desbloquear
  Dado "lucia" con rol user y "diego" con un par bloqueado
  Cuando "lucia" llama a POST /api/admin/users/{id}/unlock sobre "diego"
  Entonces responde 403, se audita identity.access.denied y el par sigue bloqueado

Escenario: usuario inexistente
  Dado LockoutScope = AccountAndSourceAddress
  Cuando se envían 20 intentos para un nombre que no existe desde una dirección
  Entonces las respuestas son idénticas a las de contraseña incorrecta, no se crea ninguna fila LoginLockout y el límite de peticiones responde 429 al superarse

Escenario: configuración no válida
  Dado Identity__LockoutScope = "PerIp", o AccountLockoutThresholdInternet = 5
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste

Escenario: modo Internet sin proxies de confianza (Q35)
  Dado LockoutScope = AccountAndSourceAddress y, o bien ForwardedHeaders desactivado, o bien activado con KnownProxies y KnownNetworks vacías
  Cuando arranca el Host
  Entonces no arranca y el mensaje indica que ese modo exige ForwardedHeaders activado con proxies de confianza
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | `LoginLockout` y las dos capas: umbrales, duración, reinicio con un login correcto, contador a 0 al bloquearse, sin comprobación ni conteo durante el bloqueo; normalización de direcciones (IPv4, IPv6 /64, IPv4 mapeada) |
| Aplicación | `AuthenticatePassword` y `ChangeOwnPassword` en ambos modos con fakes; orden de comprobaciones y verificación contra el hash ficticio en los caminos bloqueados (un fake de `IPasswordHasher` cuenta las llamadas); la operación de desbloqueo limpia pares y cuenta para todos sus llamantes (`UnlockUser`, `AcceptInvitation`; `RecoverAccess` si 0040 ya existe); auditoría con dirección y `scope` |
| Integración | PostgreSQL (Testcontainers) y `WebApplicationFactory` simulando direcciones IPv4 e IPv6; migración; incrementos atómicos con peticiones concurrentes; barrido periódico; partición del límite de peticiones por /64; `lockedSourceCount`; validación de ajustes al arrancar, incluido el modo Internet sin proxies de confianza |
| E2E (Playwright) | Detalle de usuario con "Bloqueado desde N direcciones" y desbloqueo |

## Notas de diseño
- **Orden**: depende de 0060 (E2, crea `DeviceCloud.Jobs` e `IMaintenanceLock` para el barrido diario), así que se implementa después de E2 (excepción de orden de épica, auditoría de coherencia del 2026-11-24; ver `issues/README.md`).
- La dirección de origen es la que da ASP.NET Core (`HttpContext.Connection.RemoteIpAddress`) tras `ForwardedHeaders` (0012). Por qué importa la configuración de Q35:
  - Si todas las peticiones llegan con la IP del proxy, la capa por par se reduce a un único cubo: un tercero vuelve a bloquear al usuario desde "una" dirección, como en el modo `Account`.
  - Si se confía en un `X-Forwarded-For` falsificable, la capa por par y el límite de peticiones por dirección quedan anulados y solo protege la capa por cuenta, con su umbral alto. Es **peor** que el modo `Account`; de ahí la precondición.
- **Por qué hace falta la capa por cuenta**: el límite de peticiones es también por dirección (identity.md §8), así que **no** frena a un atacante con muchas direcciones. Lo que lo acota es el umbral por cuenta: como mucho `AccountLockoutThresholdInternet` fallos **seguidos** (sin un login correcto ni un desbloqueo de por medio), sea cual sea el número de direcciones; al alcanzarlo, la cuenta se bloquea durante `LockoutDuration` y el contador vuelve a 0. **No es un límite por unidad de tiempo** (corrección de la revisión del PR #4, N6): cada login correcto del usuario legítimo pone el contador a 0, así que un atacante paciente puede repartir sus intentos entre los logins del usuario. Sin logins correctos, el ritmo máximo es `AccountLockoutThresholdInternet` intentos por ciclo de bloqueo (lo que tarde en enviarlos más `LockoutDuration`).
- **Coste aceptado**: quien disponga de `AccountLockoutThresholdInternet / 5` direcciones (o /64) distintas puede volver a bloquear la cuenta. Recuperación: desbloqueo por un admin (0027) o comando fuera de banda (0040). La política de contraseñas sigue NIST (Q15, resuelta).
- El valor 50 lo confirmó el usuario (configurable). El rango 20–500 y elegir el modo por un ajuste (coherente con "la app no depende del perfil" de ADR-0018) son decisiones locales.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
