---
id: 0222
titulo: Registrar el cliente OAuth de primera parte de la app Android y devolver la cuenta dueña al vincular
epica: E7 App Android
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0033, ADR-0034]
depende_de: [0022, 0024, 0028]
estado: pendiente
---

## Contexto
La PWA empaquetada en el APK se sirve desde `https://localhost` y no puede usar la `redirect_uri` de `devicecloud-pwa`. Decisión del usuario U1 (2026-11-10, revisión del PR #16; [ADR-0034](../../docs/adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)): el inicio de sesión se hace en una Activity propia con un WebView aislado y sin puente, que captura la redirección antes de cargarla. Además (N11), la app confirma tras el canje para qué cuenta hará copias. Ver [identity.md §14.1 y §14.3](../../docs/modules/identity.md#141-cliente-oauth-devicecloud-android).

## Alcance
- Siembra del cliente `devicecloud-android` junto a `devicecloud-pwa` y `devicecloud-agent` (0022): público, `authorization_code` + `refresh_token`, PKCE `S256` obligatorio, `redirect_uri` exacta `https://app.devicecloud.invalid/oauth/callback`, *scopes* `openid profile offline_access dc.api`, sin consentimiento, no modificable desde la API.
- Sus Sesiones son `Pwa` (`dc_kind = pwa`) con `PwaRefreshLifetime` y `RefreshReuseLeeway` = 0 s.
- La lista de Sesiones de la cuenta (0024) muestra el cliente de cada Sesión `Pwa` («App Android» o «Navegador»).
- Códigos deterministas (N13): `redirect_uri` no registrada, sin `code_challenge` o con un método distinto de `S256` → `400 invalid_request` sin redirigir; modificar o deshabilitar un cliente de primera parte → `409 client_is_first_party` (el código de 0032; auditoría de coherencia, 2026-11-24, I7).
- Respuesta del grant de vinculación y de revinculación (0028) con los parámetros opcionales `dc_owner_user_name` y `dc_owner_display_name` (aditivo).

## Fuera de alcance
- CORS (0223). El flujo en la app (0245) y la confirmación con la cuenta dueña (0229, 0247).

## Criterios de aceptación
```gherkin
Escenario: inicio de sesión de la app
  Dado "lucia" con la cookie de autorización en el WebView de la app
  Cuando se pide /connect/authorize con client_id devicecloud-android, redirect_uri https://app.devicecloud.invalid/oauth/callback y code_challenge S256
  Entonces el servidor redirige a https://app.devicecloud.invalid/oauth/callback con code y state, y el canje con el code_verifier en /connect/token devuelve tokens de una Sesión Pwa

Escenario: la Sesión de la app es una Sesión Pwa
  Dado un access token emitido para devicecloud-android
  Cuando "lucia" pide POST /api/devices/link-codes
  Entonces responde 201, como desde la PWA del navegador

Escenario: error, redirect_uri distinta
  Dado el cliente devicecloud-android
  Cuando se pide /connect/authorize con redirect_uri https://localhost/auth/callback
  Entonces responde 400 invalid_request sin redirigir

Escenario: error, sin PKCE
  Dado el cliente devicecloud-android
  Cuando se pide /connect/authorize sin code_challenge
  Entonces responde 400 invalid_request sin redirigir

Escenario: permiso denegado, cliente de primera parte no editable
  Dado el superadmin en Sesión Pwa
  Cuando intenta modificar o deshabilitar devicecloud-android por la API de clientes OAuth
  Entonces responde 409 client_is_first_party y el cliente no cambia

Escenario: cuenta dueña al vincular
  Dado un código de vinculación generado por "lucia" (nombre visible «Lucía»)
  Cuando un agente lo canjea en /connect/token con el grant de vinculación
  Entonces la respuesta incluye dc_owner_user_name "lucia" y dc_owner_display_name «Lucía», y un agente que los ignora sigue funcionando

Escenario: Sesiones visibles en la cuenta
  Dado "lucia" con una Sesión en el navegador y otra en la app
  Cuando abre sus Sesiones
  Entonces ve las dos, una marcada «App Android»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Flujo completo con el servidor en proceso (redirección a la `redirect_uri` registrada, canje con PKCE), errores de `redirect_uri` y PKCE con su código exacto, tipo de Sesión, cliente no editable (`409`), parámetros de la cuenta dueña en el canje |

## Notas de diseño
- La `redirect_uri` usa un dominio `.invalid` (RFC 2606) que nunca resuelve: si la app no la capturara, no se cargaría nada ni la recibiría nadie (ADR-0034). Ya no hay esquema privado ni riesgo de que otra app reciba el código.
- El código `409 client_is_first_party` es el de 0032 (N13 fijó un código determinista; la auditoría de coherencia del 2026-11-24, I7, unificó el nombre, que antes era `first_party_client_immutable`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
