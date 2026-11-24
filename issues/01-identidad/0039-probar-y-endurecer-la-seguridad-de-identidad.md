---
id: 0039
titulo: Probar y endurecer la seguridad del módulo de identidad
epica: E1 Identidad
tipo: test
tamaño: M
adrs: [ADR-0008, ADR-0018, ADR-0017]
depende_de: [0011, 0012, 0027, 0029, 0031, 0032, 0033]
estado: pendiente
---

## Contexto
Cierre de E1: una batería de pruebas de seguridad que recorre todos los flujos de identidad y fija las cabeceras y la higiene de logs. ADR-0018 exige límite de peticiones y bloqueo por intentos fallidos en el modo internet. Ver [identity.md §9](../../docs/modules/identity.md#9-seguridad).

## Alcance
- Suite `tests/Integration/Security/` con el Host completo y PostgreSQL:
  - Enumeración: login, Invitaciones y Códigos responden igual para cualquier motivo; diferencia de tiempos acotada en el login.
  - Límites de peticiones en login, `/connect/token`, Invitaciones y setup.
  - Dirección de origen detrás de un proxy ([Q35](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; 0012): con `ForwardedHeaders` desactivado (por defecto) se ignora `X-Forwarded-For`; activado, solo se acepta de las direcciones de `KnownProxies`/`KnownNetworks`, y un `X-Forwarded-For` enviado por un cliente cualquiera no cambia la dirección del límite, del bloqueo ni de `SourceAddress`.
  - Política de contraseñas ([Q15](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): asistente, Invitación y cambio de contraseña rechazan una contraseña de la lista común y una que contiene el nombre de usuario.
  - OAuth: sin PKCE, `plain`, `redirect_uri` alterada, código reutilizado, `state` ausente en la PWA, grants no soportados.
  - Reutilización de refresh tokens de PWA, Dispositivo y cliente OAuth.
  - Revinculación ([Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), 0029): un código de revinculación no se puede pedir para un `Device` ajeno (404, también admin y superadmin), el canje no admite elegir otro `Device` y responde igual que un código inválido cuando el `Device` ya no está en `relink_required`. Se documenta en la suite que un código de revinculación da acceso a todo el `DeviceRoot` y que la comprobación de plataforma no es un control de seguridad ([Q65](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Con [Q69](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (0135), una sesión PWA robada puede llevar a `RelinkRequired` cualquier Dispositivo activo y revincularlo; no es una escalada respecto a lo que esa sesión ya puede hacer (emitir Tokens). Sin mitigaciones nuevas; 0135 añade su endpoint a la matriz de permisos de este issue.
  - Cookie `__Host-dc.auth`: atributos, rechazo de POST sin antiforgery, no aceptada en `/api`.
  - Cabeceras: HSTS (fuera de desarrollo), `X-Content-Type-Options`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` en respuestas con secretos, CSP de la PWA.
  - Higiene de logs y auditoría: captura de todos los logs y entradas de auditoría de la suite y búsqueda de contraseñas, tokens, códigos, enlaces de Invitación y cabeceras `Authorization` (el código de instalación solo puede aparecer en la salida estándar, nunca en los registros de `ILogger`).
  - Matriz de permisos: cada endpoint de §10 × {anónimo, user, admin, superadmin, Device, Token, cliente OAuth (Sesión `OAuthClient`)} con el código esperado; el cliente OAuth y el Token reciben `403 interactive_session_required` en toda la gestión de identidad ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) y el Device, `403 session_kind_not_allowed` (regla D2 de la auditoría de coherencia del 2026-11-24, [authorization.md §15.1](../../docs/modules/authorization.md#151-error-por-tipo-de-sesión-d2)).
- Correcciones menores que salgan de la suite; las que no sean menores se abren como issues nuevos.

## Fuera de alcance
- Pentest externo. Seguridad de E2+ (Nodos, ACL, MCP).

## Criterios de aceptación
```gherkin
Escenario: matriz de permisos
  Dado cada endpoint de identidad y cada tipo de principal
  Cuando se llama con ese principal
  Entonces el código de respuesta coincide con la matriz documentada y cada 403 genera identity.access.denied

Escenario: ningún secreto en logs
  Dado la ejecución completa de la suite de seguridad
  Cuando se analizan los logs y la auditoría capturados
  Entonces no aparece ninguna contraseña, token, código de vinculación, enlace de invitación ni cabecera Authorization usados en la suite

Escenario: PKCE degradado
  Dado una petición de autorización con code_challenge_method=plain
  Cuando se envía
  Entonces se rechaza

Escenario: reutilización en los tres tipos de Sesión
  Dado una Sesión Pwa, una Device y una OAuthClient
  Cuando se reutiliza un refresh token ya canjeado en cada una
  Entonces se revoca su familia y se audita identity.session.reuse_detected

Escenario: qué credenciales sobreviven a cada cambio
  Dado un usuario con una Sesión Pwa, una Sesión OAuthClient, un Dispositivo y un Token
  Cuando cambia su propia contraseña desde la Sesión Pwa, o un superadmin le cambia el rol
  Entonces en el cambio de contraseña sigue válida la Sesión Pwa actual, cae la OAuthClient y siguen el Dispositivo y el Token; en el cambio de rol caen la Pwa y la OAuthClient y siguen el Dispositivo y el Token con el rol nuevo

Escenario: la baja revoca también las Sesiones de clientes OAuth
  Dado un usuario con una Sesión OAuthClient
  Cuando se le desactiva
  Entonces el refresh token de esa Sesión falla con invalid_grant y su access token recibe 401

Escenario: bloqueo mantenido por un tercero con LockoutScope = Account (documenta Q32)
  Dado un nombre de usuario conocido
  Cuando un tercero envía 5 contraseñas erróneas cada LockoutDuration
  Entonces la cuenta permanece bloqueada; el test documenta la consecuencia aceptada en Q32 para los perfiles LAN y VPN (no es un fallo); el modo por cuenta y dirección de origen del perfil Internet se prueba en 0073

Escenario: límite de peticiones
  Dado el límite por defecto
  Cuando una misma dirección supera el límite en el login
  Entonces recibe 429 y una dirección distinta sigue pudiendo iniciar sesión

Escenario: X-Forwarded-For falsificado (Q35)
  Dado ForwardedHeaders activado con KnownProxies = la dirección del proxy de prueba
  Cuando un cliente que no es ese proxy envía X-Forwarded-For con otra dirección en cada intento de login
  Entonces el límite de peticiones y SourceAddress usan la dirección real del cliente y recibe 429 al superar el límite

Escenario: X-Forwarded-For falsificado a través de Caddy (Q35)
  Dado el perfil proxy con Caddy en su IP fija, declarada en KnownProxies, y ForwardLimit = 1
  Cuando un cliente envía logins a través de Caddy con X-Forwarded-For de otra dirección en cada intento
  Entonces SourceAddress y el límite de peticiones usan la IP real del cliente que añade Caddy y recibe 429 al superar el límite
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Suite de seguridad completa con Testcontainers |
| E2E (Playwright) | Cabeceras y CSP de la PWA servida por el Host |

## Notas de diseño
- La matriz de permisos se guarda como tabla de datos del test y se enlaza desde `docs/modules/identity.md` cuando exista.
- Depende de 0011 para la captura de logs estructurados.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
