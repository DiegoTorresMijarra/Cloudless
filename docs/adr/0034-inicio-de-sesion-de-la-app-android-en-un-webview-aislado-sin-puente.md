# ADR-0034: Inicio de sesión de la app Android en una Activity propia con un WebView aislado y sin puente

- Estado: Aceptado
- Fecha: 2026-11-10
- Sustituye a [ADR-0033](0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) **solo** en el punto pendiente del inicio de sesión ([Q106](../research/04-handoff-especificador.md#preguntas-abiertas)); el resto de ADR-0033 sigue vigente. Complementa a [ADR-0008](0008-identidad-puerto-openiddict.md) y a [ADR-0010](0010-agente-android-capacitor.md)

## Contexto y problema
La PWA empaquetada en el APK se sirve desde el origen local de Capacitor (`https://localhost`) y no puede usar la `redirect_uri` de `devicecloud-pwa`. Al especificar E7 se aplicó de forma provisional (ADR-0033, Q106) el inicio de sesión en el **navegador del sistema** con un cliente propio y redirección a un **esquema privado** (RFC 8252 §7.1). Con esa opción, otra app instalada en el móvil puede registrar el mismo esquema y recibir el código: PKCE impide que lo canjee, pero el código sale de la app, la sesión del navegador queda abierta fuera de ella y el usuario abandona la app para identificarse.

En la revisión independiente del PR #16 (2026-11-10) el usuario decidió otra cosa (U1). Como cambia la superficie de seguridad del inicio de sesión, se registra en este ADR. ADR-0033 es del mismo PR y aún no está en `master`: se edita solo para que remita aquí, sin integrar este punto en su texto, para que la decisión del usuario y su desviación de RFC 8252 queden en un registro propio **(decisión del agente)**.

## Opciones consideradas
- **A.** Navegador del sistema con un esquema privado (la propuesta provisional de Q106).
- **B.** Navegador del sistema con un enlace `https` verificado (*App Links*): exige publicar `assetlinks.json` con la huella del APK en el dominio de cada servidor doméstico.
- **C. Activity propia con un WebView sin el puente de Capacitor**, que carga `/connect/authorize` del servidor configurado y captura la redirección antes de cargarla.

## Decisión
**Opción C** (decisión del usuario U1, 2026-11-10).
- Una `Activity` propia de la concha (`AuthActivity`) con un `WebView` **sin** Capacitor ni `addJavascriptInterface`/`addWebMessageListener`, que carga `{servidor}/connect/authorize` con el cliente `devicecloud-android` (público, PKCE `S256`). El servidor muestra su propia página `/login` como en el navegador.
- La `redirect_uri` es exacta: **`https://app.devicecloud.invalid/oauth/callback`** (dominio `.invalid`, reservado por RFC 2606: nunca resuelve, así que, si la captura fallara, no se carga nada ni la recibe nadie) **(valor: decisión del agente)**.
- `shouldOverrideUrlLoading` (que Android llama también para las redirecciones del servidor) compara esquema, host, puerto y ruta **exactos** con esa URI; si coinciden, no la carga, devuelve `code` y `state` a la PWA por el plugin y cierra la Activity. Cualquier otra navegación fuera de los orígenes del servidor configurado se bloquea (no se abre en ningún sitio).
- **Cookie aislada**: la Activity corre en un **proceso propio** (`android:process=":auth"`) con `WebView.setDataDirectorySuffix("auth")`, así que su almacén de cookies y su caché no se comparten con el WebView de Capacitor. Al terminar se borran sus cookies y su almacenamiento web.
- El código **nunca sale de la app**: ninguna otra app puede recibirlo, porque no hay esquema ni enlace que el sistema despache.

**Desviación de RFC 8252 (y por qué se acepta)**: RFC 8252 §8.12 desaconseja los agentes de usuario embebidos porque la app que los aloja puede leer lo que el usuario escribe. Aquí la app y el servidor son del mismo proyecto (cliente de **primera parte**, como la PWA), así que esa amenaza no aplica; a cambio se elimina el riesgo de que otra app reciba el código y no se sale de la app. Lo que se pierde (el inicio de sesión ya abierto en el navegador y sus gestores de contraseñas) se acepta.

## Consecuencias
- Positivas:
  - El código de autorización no puede llegar a otra app.
  - La cookie `__Host-dc.auth` del inicio de sesión no está nunca en el WebView de la PWA ni en el de Capacitor.
  - El usuario no sale de la app.
- Negativas:
  - Un proceso y una Activity más que mantener; el gestor de contraseñas del navegador no actúa (sí el autocompletado del sistema).
  - Se aparta de la recomendación general de RFC 8252 para apps nativas (justificado arriba).
- Implementación: [app-android.md §3.3](../modules/app-android.md#33-inicio-de-sesión-adr-0034), [identity.md §14.1](../modules/identity.md#141-cliente-oauth-devicecloud-android) e issues [0222](../../issues/07-app-android/0222-registrar-el-cliente-oauth-de-la-app-android.md) y [0245](../../issues/07-app-android/0245-iniciar-sesion-desde-la-app-en-un-webview-aislado.md).
