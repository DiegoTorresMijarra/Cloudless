---
id: 0034
titulo: Crear la suite de contrato de IIdentityProvider y hacer que el adaptador OpenIddict la pase
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0017, ADR-0008]
depende_de: [0001, 0024, 0029]
estado: pendiente
---

## Contexto
Además de la suite, desde la revisión del PR #8 este issue **implementa** en el adaptador y en `ValidateSessionAsync` la parte de la credencial de Dispositivo que se movió desde 0029 (gracia de Q33, cadena única y Sesión vigente), porque se prueba sobre todo con esta suite. Ver [identity.md §6.5](../../docs/modules/identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización).

ADR-0017 exige una suite de contrato abstracta por puerto, incluido `IIdentityProvider`, que todo adaptador (OpenIddict hoy; Keycloak o Authentik en el futuro, ADR-0008) debe pasar. El proyecto `tests/Contracts` lo convierte en xUnit el issue 0001. Ver [identity.md §3.2](../../docs/modules/identity.md#32-iidentityprovider-puerto-hacia-el-servidor-de-autorización).

## Alcance
- `IdentityProviderContractTests` abstracta en `tests/Contracts`, con un harness `IIdentityProviderTestHarness` que cada adaptador implementa (arrancar el servidor de autorización, cliente HTTP, `IIdentityGrantService` falso configurable, reloj controlable).
- Casos de la cara de salida: listar, revocar una Sesión, revocar por usuario, tipo, Dispositivo y con exclusión de una Sesión.
- **Casos condicionales de clientes** (registrar, modificar, deshabilitar, listar y revocar por cliente): se escriben en este issue marcados como omitidos con referencia a 0032 y se activan al cerrar 0032, que depende del spike S2. Así esta suite no queda bloqueada por S2.
- Casos de la cara de flujo: PKCE `S256` obligatorio, `redirect_uri` exacta, código de un solo uso, rotación de refresh, detección de reutilización que revoca la familia e informa a `OnRefreshTokenReuseDetectedAsync` de la Sesión implicada (la de la familia del token presentado, no la vigente del Dispositivo: [Q64](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), ventana de gracia por tipo de Sesión (0 s para `Pwa`, `DeviceRefreshReuseLeeway` para `Device`: [Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) con una sola cadena superviviente tras cualquier número de canjes en gracia, también concurrentes, revocación con efecto inmediato en el access token, duraciones de `IIdentitySettings`, grant de vinculación delegando en `IIdentityGrantService`, `ValidateSessionAsync` denegado → `invalid_grant`.
- `OpenIddictIdentityProviderContractTests` que hereda la suite con PostgreSQL de Testcontainers.
- **Credencial de Dispositivo** (movida desde 0029):
  - Gracia `DeviceRefreshReuseLeeway` (10 s por defecto, [Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) solo para Sesiones `Device`.
  - Canjes de un R1 ya canjeado dentro de la gracia **serializados por familia** (bloqueo de la fila de R1 o compare-and-swap sobre su «sucesor vigente»). Cada uno marca como canjeados (no revocados) **todos** los refresh emitidos antes desde R1. Si alguno ya se había canjeado de verdad, es reutilización: se revoca la familia y se llama a `OnRefreshTokenReuseDetectedAsync`, con lo que el Dispositivo pasa a `RelinkRequired`. Solo sobrevive la cadena más reciente (mecanismo: decisión del agente en la revisión del PR #8).
  - `ValidateSessionAsync` de una Sesión `Device` exige `SessionId == Device.CredentialId` en el grant `refresh_token` y en la API, no en los grants de vinculación ni de revinculación. Si el agente pierde la respuesta del canje, el propietario fuerza `RelinkRequired` desde la PWA y lo revincula ([Q69](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; issue 0135).

## Fuera de alcance
- Adaptadores alternativos. Casos de uso de negocio (cubiertos por los tests de aplicación de cada issue).

## Criterios de aceptación
```gherkin
Escenario: el adaptador OpenIddict pasa la suite
  Dado el adaptador OpenIddict con PostgreSQL en contenedor
  Cuando se ejecuta la suite de contrato de IIdentityProvider
  Entonces todos los casos pasan

Escenario: reutilización revoca la familia
  Dado una Sesión con R1 canjeado y R2 vigente
  Cuando la suite presenta R1
  Entonces R2 y el access token vigente quedan inutilizables y el harness observa una llamada a OnRefreshTokenReuseDetectedAsync con el SessionId de esa Sesión

Escenario: gracia solo para Sesiones Device (Q33)
  Dado una Sesión Device y una Sesión Pwa, cada una con su R1 canjeado hace 3 s
  Cuando la suite vuelve a presentar cada R1 con DeviceRefreshReuseLeeway = 10 s y RefreshReuseLeeway = 0 s
  Entonces la Sesión Device recibe tokens sin revocarse y la Sesión Pwa se revoca como reutilización

Escenario: presentar R2 tras un reintento en gracia es reutilización (Q33)
  Dado una Sesión Device que canjeó R1 por R2 y, dentro de la gracia, volvió a canjear R1 por R2'
  Cuando la suite presenta R2
  Entonces el adaptador responde invalid_grant, revoca la familia (R2' deja de valer) y el harness observa OnRefreshTokenReuseDetectedAsync con el SessionId de esa Sesión

Escenario: reintento fuera de la gracia de un Dispositivo
  Dado una Sesión Device que canjeó R1 por R2 hace 11 s
  Cuando la suite vuelve a presentar R1 con DeviceRefreshReuseLeeway = 10 s
  Entonces es reutilización: se revoca la familia y el harness observa OnRefreshTokenReuseDetectedAsync

Escenario: tres canjes de R1 dentro de la gracia
  Dado una Sesión Device que canjeó R1 por R2
  Cuando la suite vuelve a presentar R1 a los 3 s (obtiene R2') y a los 5 s (obtiene R2'')
  Entonces R2 y R2' quedan marcados como canjeados y solo R2'' sirve; si después se presenta R2', se revoca la familia y el harness observa OnRefreshTokenReuseDetectedAsync

Escenario: dos canjes concurrentes de R1 dentro de la gracia
  Dado una Sesión Device con R1 ya canjeado por R2
  Cuando dos peticiones presentan R1 a la vez (barrera en el test)
  Entonces se serializan: las dos reciben refresh distintos, el de la primera queda marcado como canjeado y solo sobrevive el más reciente

Escenario: canje en gracia cuando un hermano ya se usó
  Dado una Sesión Device que canjeó R1 por R2 y R2 por R3
  Cuando la suite vuelve a presentar R1 dentro de la gracia
  Entonces es reutilización: se revoca la familia (R3 deja de valer) y el harness observa OnRefreshTokenReuseDetectedAsync

Escenario: una Sesión que no es la vigente del Dispositivo no sirve
  Dado un Dispositivo cuyo CredentialId es S2 y una Sesión S3 de ese Dispositivo no revocada (fixture, con el IIdentityGrantService real)
  Cuando se usa el access token o el refresh token de S3
  Entonces responde 401 / invalid_grant porque SessionId ≠ CredentialId; el canje de un código de vinculación no aplica esa comprobación

Escenario: decisión denegada por la aplicación
  Dado un IIdentityGrantService falso que deniega ValidateSessionAsync
  Cuando la suite refresca una Sesión
  Entonces el adaptador responde invalid_grant y la Sesión queda revocada

Escenario: un adaptador que no cumple
  Dado un adaptador de prueba que no rota los refresh tokens
  Cuando se ejecuta la suite
  Entonces falla el caso de rotación con un mensaje que lo identifica
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite abstracta + herencia OpenIddict |
| Integración | Fixture de PostgreSQL compartida por la suite; concurrencia de canjes en gracia con barreras; `ValidateSessionAsync` real con `Device.CredentialId` |

## Notas de diseño
- El adaptador "que no cumple" del último escenario es un doble de test que solo existe en el proyecto de contrato para comprobar que la suite detecta el fallo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
