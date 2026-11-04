---
id: 0040
titulo: Recuperar el acceso de un superadmin con un comando fuera de banda en el contenedor
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0018, ADR-0002]
depende_de: [0012, 0027]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q32](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): se aprueba este comando fuera de banda, solo para superadmins y auditado.

El bloqueo por cuenta (5 fallos, duración configurable) es decisión del usuario. Tiene una consecuencia: quien conozca un nombre de usuario puede mantener la cuenta bloqueada indefinidamente. Además, un superadmin solo puede desbloquearlo otro superadmin. Con un único superadmin bloqueado, o que ha olvidado su contraseña, no hay vía de recuperación dentro de la aplicación (no hay correo). Este issue propone una vía fuera de banda que solo puede usar quien administra el host. Ver [identity.md §9](../../docs/modules/identity.md#9-seguridad).

## Alcance
- Modo de línea de órdenes del Host: `docker compose exec devicecloud-server dotnet DeviceCloud.Host.dll identity recover --user <nombre>`. Arranca solo la composición necesaria (sin servidor HTTP), ejecuta y termina. El servicio `devicecloud-server` del compose llega con el issue 0012 (de ahí la dependencia); antes, el comando solo se puede probar con el Host lanzado directamente.
- URL del enlace: si `PublicUrls` tiene varias entradas, se usa la primera (la canónica); la opción `--public-url <url>` permite elegir otra, siempre que esté entre las configuradas (si no, termina con código distinto de 0).
- Caso de uso `RecoverAccess` en `Identity.Application`:
  - Solo para usuarios `superadmin` (al resto los atiende un admin desde la PWA).
  - Desbloquea la cuenta con **la misma operación de desbloqueo de `Identity.Application` que usa `UnlockUser` (0027)**, de modo que, si 0073 ya existe, también borra los bloqueos por dirección de origen. Invalida las Invitaciones vigentes.
  - Emite una Invitación `PasswordReset` y escribe el enlace en la salida estándar, no en los logs.
  - Al aceptar la Invitación se aplica lo de 0027: se regenera `SecurityStamp` y se revocan las Sesiones `Pwa` y `OAuthClient`.
- Auditoría `identity.recovery.used` (principal `System`, con el usuario afectado).
- Documentación en `deploy/README.md`.

## Fuera de alcance
- Bloqueo por cuenta y dirección de origen en el perfil expuesto a Internet (también decidido en Q32): issue 0073.
- Recuperación de usuarios que no son superadmin.

## Criterios de aceptación
```gherkin
Escenario: recuperar al superadmin bloqueado
  Dado el único superadmin "admin" bloqueado
  Cuando el operador ejecuta el comando de recuperación con --user admin
  Entonces la salida muestra un enlace de restablecimiento, "admin" ya no está bloqueado y se audita identity.recovery.used

Escenario: la recuperación usa la operación común de desbloqueo
  Dado el único superadmin "admin" bloqueado (y, si 0073 ya está implementado, con un par bloqueado)
  Cuando el operador ejecuta el comando de recuperación con --user admin
  Entonces se invoca la misma operación de desbloqueo que UnlockUser y "admin" puede iniciar sesión desde cualquier dirección tras restablecer la contraseña

Escenario: usuario que no es superadmin
  Dado el usuario "lucia" con rol user
  Cuando se ejecuta el comando con --user lucia
  Entonces termina con código distinto de 0, el mensaje "solo para superadmin" y ningún cambio

Escenario: usuario inexistente o desactivado
  Dado un nombre que no existe o un superadmin Deactivated (fixture en BD)
  Cuando se ejecuta el comando
  Entonces termina con código distinto de 0 y ningún cambio

Escenario: URL pública no configurada
  Dado PublicUrls con "https://nas.lan" y "https://nube.ejemplo.org"
  Cuando el operador ejecuta el comando con --user admin --public-url https://otra.ejemplo.org
  Entonces termina con código distinto de 0, el mensaje public_url_not_configured y ningún cambio, y sin --public-url el enlace usa "https://nas.lan"

Escenario: el enlace no aparece en los logs
  Dado una ejecución correcta del comando
  Cuando se revisan los logs estructurados del proceso
  Entonces el enlace y el token no aparecen

Escenario: sin acceso al host no hay recuperación
  Dado un cliente HTTP cualquiera
  Cuando busca una ruta equivalente en la API
  Entonces no existe ningún endpoint que ejecute RecoverAccess
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `RecoverAccess` con fakes: solo superadmin, desbloqueo, Invitación, auditoría |
| Integración | Ejecución del modo de línea de órdenes del Host contra PostgreSQL (Testcontainers); salida, código de retorno y logs |

## Notas de diseño
- El modo de línea de órdenes vive en el Host porque es la raíz de composición. Solo llama al caso de uso, como cualquier adaptador de entrada (ADR-0002).
- No añade servicios ni dependencias.
- La salida estándar de un proceso lanzado con `docker exec` / `docker compose exec` va al cliente que lo ejecuta y **no** la captura el driver de logs del contenedor: el enlace no aparece en `docker logs` ni en los logs estructurados. Por eso se escribe en la salida estándar y nunca con `ILogger`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
