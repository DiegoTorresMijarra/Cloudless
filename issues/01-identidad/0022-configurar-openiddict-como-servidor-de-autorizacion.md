---
id: 0022
titulo: Configurar OpenIddict como servidor de autorización y validación de tokens
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0002, ADR-0006, ADR-0018]
depende_de: [0017, 0019]
estado: pendiente
---

## Contexto
ADR-0008 fija OpenIddict 7.x embebido detrás de `IIdentityProvider`. Este issue monta la infraestructura del servidor de autorización y la validación de access tokens en la API, sin flujos de negocio todavía (llegan en 0023, 0024 y 0028). Ver [identity.md §3.2, §4 y §6.1](../../docs/modules/identity.md#32-iidentityprovider-puerto-hacia-el-servidor-de-autorización).

## Alcance
- Puertos `IIdentityProvider` e `IIdentityGrantService` (firmas de §3.2) y tipos `SessionInfo`, `SessionQuery`, `SessionSubject`, `GrantDecision` en `Identity.Application`.
- Adaptador `DeviceCloud.Adapters.Identity.OpenIddict`: servidor OpenIddict (última 7.x parcheada) con almacenes EF Core en el esquema `identity` con prefijo `oidc_` y migraciones propias; endpoints `/connect/authorize`, `/connect/token`, `/connect/revoke`, `/connect/userinfo` y metadatos en modo *passthrough*.
- Solo Authorization Code con PKCE `S256` obligatorio y `refresh_token`; flujo implícito, *password grant* y *client credentials* deshabilitados.
- Duraciones de tokens desde `IIdentitySettings` (0019); refresh tokens rotatorios.
- Claves de firma y cifrado generadas en el primer arranque y persistidas protegidas con Data Protection; el anillo de claves de Data Protection persistido en PostgreSQL con `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (decisión del usuario en [Q28](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: dependencia aprobada). Si el dump de BD del export (ADR-0019) excluye o cifra esas tablas lo decide E10.
- Siembra al arrancar de los clientes de primera parte `devicecloud-pwa` (con una `redirect_uri` por cada `PublicUrls`) y `devicecloud-agent`.
- Validación de access tokens con OpenIddict Validation local y comprobación de la autorización en BD (revocación inmediata), **registrada por el adaptador** (`AddOpenIddictIdentity()`); el *policy scheme* por prefijo del bearer (§6.1) se compone en el **Host**. `DeviceCloud.Api` no referencia OpenIddict. Claims `sub`, `dc_role` (informativo), `dc_kind`, `dc_device`, `dc_session`, `dc_stamp`.
- `ICurrentPrincipalAccessor` en `DeviceCloud.Api` que construye `CurrentPrincipal` (Identity.Contracts) a partir de los claims, incluido `SessionKind` desde `dc_kind` (`Pwa`, `Device`, `OAuthClient`). Con él, la autorización deniega las acciones sensibles a las Sesiones `OAuthClient` ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
- Paquetes de OpenIddict y `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (aprobado en Q28) en el CPM.

## Fuera de alcance
- Login con contraseña y cookie (0023), Sesiones y reutilización (0024), grant de vinculación (0028), clientes de terceros (0032).

## Criterios de aceptación
```gherkin
Escenario: metadatos publicados
  Dado el Host arrancado
  Cuando se pide GET /.well-known/openid-configuration
  Entonces incluye authorization_endpoint, token_endpoint, revocation_endpoint, code_challenge_methods_supported = ["S256"] y no anuncia implicit ni password

Escenario: claves persistentes
  Dado el Host arrancado una vez
  Cuando se reinicia
  Entonces las claves públicas de /.well-known/jwks son las mismas y los tokens emitidos antes siguen siendo válidos

Escenario: petición sin PKCE
  Dado el cliente devicecloud-pwa
  Cuando se llama a /connect/authorize sin code_challenge o con method "plain"
  Entonces responde invalid_request y no se emite código

Escenario: redirect_uri no registrada
  Dado el cliente devicecloud-pwa
  Cuando se llama a /connect/authorize con una redirect_uri distinta de las sembradas
  Entonces responde con error sin redirigir a esa URL

Escenario: API sin token o con token inválido
  Dado un endpoint protegido de prueba
  Cuando se llama sin bearer, con un JWT manipulado o caducado
  Entonces responde 401

Escenario: tipo de Sesión en el principal
  Dado access tokens emitidos por el harness con dc_kind "pwa", "device" y "oauth_client"
  Cuando un endpoint de prueba lee el CurrentPrincipal
  Entonces SessionKind es Pwa, Device y OAuthClient respectivamente, y un dc_kind desconocido responde 401

Escenario: cliente de primera parte sembrado una sola vez
  Dado el Host reiniciado varias veces
  Cuando se listan los clientes
  Entonces devicecloud-pwa y devicecloud-agent existen exactamente una vez, con las redirect_uri actuales de PublicUrls
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Host con PostgreSQL (Testcontainers): metadatos, PKCE obligatorio, redirect_uri exacta, persistencia de claves tras reinicio, 401 en la API |
| Arquitectura | El adaptador OpenIddict solo referencia `Identity.Application` e `Identity.Contracts`; ningún módulo ni `DeviceCloud.Api` depende de tipos de OpenIddict |

## Notas de diseño
- El adaptador también es punto de entrada HTTP (`/connect/*`), pero las reglas viven en `IIdentityGrantService`; el adaptador solo traduce a OpenIddict.
- La suite de contrato de `IIdentityProvider` se escribe en 0034 cuando existan los flujos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
