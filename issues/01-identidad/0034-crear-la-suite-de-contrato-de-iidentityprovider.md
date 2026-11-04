---
id: 0034
titulo: Crear la suite de contrato de IIdentityProvider y hacer que el adaptador OpenIddict la pase
epica: E1 Identidad
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0008]
depende_de: [0001, 0024, 0029]
estado: pendiente
---

## Contexto
ADR-0017 exige una suite de contrato abstracta por puerto, incluido `IIdentityProvider`, que todo adaptador (OpenIddict hoy; Keycloak o Authentik en el futuro, ADR-0008) debe pasar. El proyecto `tests/Contracts` lo convierte en xUnit el issue 0001. Ver [identity.md §3.2](../../docs/modules/identity.md#32-iidentityprovider-puerto-hacia-el-servidor-de-autorización).

## Alcance
- `IdentityProviderContractTests` abstracta en `tests/Contracts`, con un harness `IIdentityProviderTestHarness` que cada adaptador implementa (arrancar el servidor de autorización, cliente HTTP, `IIdentityGrantService` falso configurable, reloj controlable).
- Casos de la cara de salida: listar, revocar una Sesión, revocar por usuario, tipo, Dispositivo y con exclusión de una Sesión.
- **Casos condicionales de clientes** (registrar, modificar, deshabilitar, listar y revocar por cliente): se escriben en este issue marcados como omitidos con referencia a 0032 y se activan al cerrar 0032, que depende del spike S2. Así esta suite no queda bloqueada por S2.
- Casos de la cara de flujo: PKCE `S256` obligatorio, `redirect_uri` exacta, código de un solo uso, rotación de refresh, detección de reutilización que revoca la familia e informa a `OnRefreshTokenReuseDetectedAsync` de la Sesión implicada (la de la familia del token presentado, no la vigente del Dispositivo: [Q64](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), ventana de gracia por tipo de Sesión (0 s para `Pwa`, `DeviceRefreshReuseLeeway` para `Device`: [Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) con una sola cadena superviviente tras un reintento en gracia (el hermano queda canjeado), revocación con efecto inmediato en el access token, duraciones de `IIdentitySettings`, grant de vinculación delegando en `IIdentityGrantService`, `ValidateSessionAsync` denegado → `invalid_grant`.
- `OpenIddictIdentityProviderContractTests` que hereda la suite con PostgreSQL de Testcontainers.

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
| Integración | Fixture de PostgreSQL compartida por la suite |

## Notas de diseño
- El adaptador "que no cumple" del último escenario es un doble de test que solo existe en el proyecto de contrato para comprobar que la suite detecta el fallo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
