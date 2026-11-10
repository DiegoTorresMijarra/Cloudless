---
id: 0222
titulo: Registrar el cliente OAuth de primera parte de la app Android con redirección a un esquema privado
epica: E7 App Android
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0033]
depende_de: [0022, 0024]
estado: pendiente
---

## Contexto
La PWA empaquetada en el APK se sirve desde `https://localhost` y no puede usar la `redirect_uri` de `devicecloud-pwa`. Propuesta aplicada de forma provisional en [Q106](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): inicio de sesión en el navegador del sistema con un cliente propio y redirección a un esquema privado (RFC 8252). Ver [identity.md §14.1](../../docs/modules/identity.md#141-cliente-oauth-devicecloud-android).

## Alcance
- Siembra del cliente `devicecloud-android` junto a `devicecloud-pwa` y `devicecloud-agent` (0022): público, `authorization_code` + `refresh_token`, PKCE `S256` obligatorio, `redirect_uri` exacta `app.devicecloud.android:/oauth/callback`, *scopes* `openid profile offline_access dc.api`, sin consentimiento, no modificable desde la API.
- Sus Sesiones son `Pwa` (`dc_kind = pwa`) con `PwaRefreshLifetime` y `RefreshReuseLeeway` = 0 s.
- La lista de Sesiones de la cuenta (0024) muestra el cliente de cada Sesión `Pwa` («App Android» o «Navegador»).

## Fuera de alcance
- CORS (0223). El flujo en la app (0245).

## Criterios de aceptación
```gherkin
Escenario: inicio de sesión de la app
  Dado "lucia" con la cookie de autorización en el navegador del sistema
  Cuando se pide /connect/authorize con client_id devicecloud-android, redirect_uri app.devicecloud.android:/oauth/callback y code_challenge S256
  Entonces el servidor redirige a app.devicecloud.android:/oauth/callback con code y state, y el canje con el code_verifier en /connect/token devuelve tokens de una Sesión Pwa

Escenario: la Sesión de la app es una Sesión Pwa
  Dado un access token emitido para devicecloud-android
  Cuando "lucia" pide POST /api/devices/link-codes
  Entonces responde 201, como desde la PWA del navegador

Escenario: error, redirect_uri distinta
  Dado el cliente devicecloud-android
  Cuando se pide /connect/authorize con redirect_uri https://localhost/auth/callback
  Entonces responde invalid_request sin redirigir

Escenario: error, sin PKCE
  Dado el cliente devicecloud-android
  Cuando se pide /connect/authorize sin code_challenge
  Entonces responde invalid_request

Escenario: permiso denegado, cliente de primera parte no editable
  Dado el superadmin en Sesión Pwa
  Cuando intenta modificar o deshabilitar devicecloud-android por la API de clientes OAuth
  Entonces responde 403 o 409 como con devicecloud-pwa y el cliente no cambia

Escenario: Sesiones visibles en la cuenta
  Dado "lucia" con una Sesión en el navegador y otra en la app
  Cuando abre sus Sesiones
  Entonces ve las dos, una marcada «App Android»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Flujo completo con el servidor en proceso (redirección al esquema privado, canje con PKCE), errores de `redirect_uri` y PKCE, tipo de Sesión, cliente no editable |

## Notas de diseño
- El `applicationId` `app.devicecloud.android` es una decisión local de [app-android.md §2.1](../../docs/modules/app-android.md#21-piezas-y-módulos-gradle); si cambia, cambia aquí la `redirect_uri`.
- Riesgo aceptado (identity.md §14.1): otra app puede registrar el mismo esquema, pero sin el `code_verifier` no canjea el código.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
