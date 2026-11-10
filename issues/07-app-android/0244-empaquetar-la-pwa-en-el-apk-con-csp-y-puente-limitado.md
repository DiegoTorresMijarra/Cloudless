---
id: 0244
titulo: Empaquetar la PWA en el APK con origen propio, CSP del servidor vinculado y puente limitado al marco principal
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0018, ADR-0027, ADR-0033]
depende_de: [0153, 0223, 0224]
estado: pendiente
---

## Contexto
La PWA del APK se sirve desde `https://localhost` y llama al servidor vinculado (propuesta provisional de Q106). Ningún contenido de usuario mostrado en la PWA puede invocar el plugin. Certificados según Q107. Ver [app-android.md §3](../../docs/modules/app-android.md#3-la-pwa-dentro-del-apk) y [pwa.md §15.1](../../docs/modules/pwa.md#151-la-pwa-dentro-del-apk).

## Alcance
- `capacitor.config`: `androidScheme: "https"`, `hostname: "localhost"`, sin `server.url`, `allowNavigation` vacío, `android.useLegacyBridge: false`, `webContentsDebuggingEnabled: false` en publicación.
- `BridgeWebViewClient` propio en `:app`: cabecera CSP de app-android.md §3.2 (con `frame-src 'none'`) en la respuesta del `index.html` con los orígenes configurados; en el marco principal solo `https://localhost/` exacto (N1): otras URL `https` → navegador del sistema; `blob:`, `data:`, `javascript:`, `file:`, `content:`, `intent:` y cualquier otro esquema → rechazadas y registradas; `onReceivedSslError` siempre cancela.
- Plugins incluidos de Capacitor (N1): `CapacitorHttp` y `CapacitorCookies` desactivados; el plugin `WebView` sustituido por uno propio con el mismo nombre que responde `unimplemented` a `setServerBasePath` y `persistServerBasePath`, y la ruta base guardada se borra al arrancar. Si la sustitución no funciona con la versión fijada de Capacitor, se anota en el PR y se abre una pregunta.
- Vista previa en el APK (N2): `<img>`, `<video>` y `<audio>` con `crossorigin="anonymous"`; sin `iframe` (lo que E5 muestra en un `iframe sandbox`, y siempre el PDF, se abre en el navegador del sistema). La prueba de estructura de la PWA prohíbe `iframe` en la plataforma nativa y, en el navegador, un `iframe` del mismo origen sin `sandbox`.
- Si el WebView no admite `WEB_MESSAGE_LISTENER`, el plugin se desactiva (`bridge_unsupported`) y la PWA pide actualizar el WebView.
- Manifiesto y recursos: `allowBackup="false"`, `fullBackupContent="false"`, `dataExtractionRules` que excluyen todo, `network_security_config.xml` con CA del sistema y del usuario sin texto en claro (Q107) y `debug-overrides` con la CA de pruebas solo en depuración.
- PWA: `API_BASE_URL` desde `getShellConfig()`; sin *service worker* en la plataforma nativa; aviso de versión de la app frente al servidor; pantalla `/setup/server` que llama a `configureServer` (confirmación nativa con el host) y recarga con la CSP nueva.

## Fuera de alcance
- Inicio de sesión (0245). El resto del puente (0246).

## Criterios de aceptación
```gherkin
Escenario: la PWA del APK habla con el servidor
  Dado la app configurada con https://nas.local:8443
  Cuando se abre el explorador
  Entonces las llamadas van a https://nas.local:8443/api con Origin https://localhost y la respuesta del index.html lleva la CSP con ese origen en connect-src

Escenario: un enlace externo sale al navegador
  Dado una descarga con ticket attachment en la PWA del APK
  Cuando el usuario la pulsa
  Entonces se abre en el navegador del sistema y el WebView sigue en https://localhost

Escenario: error, contenido de usuario intenta usar el puente
  Dado un HTML subido por "lucia"
  Cuando lo abre desde la PWA del APK
  Entonces se abre en el navegador del sistema, nunca en un iframe de la app, y el plugin no recibe ninguna llamada

Escenario: navegación blob en el marco principal
  Dado la PWA del APK
  Cuando algo intenta navegar el marco principal a una URL blob: o data:
  Entonces la navegación se rechaza, se registra y el WebView sigue en https://localhost

Escenario: plugin WebView sustituido
  Dado la app en marcha
  Cuando la PWA llama a WebView.setServerBasePath con una carpeta del almacenamiento compartido
  Entonces responde unimplemented y los recursos se siguen sirviendo desde el APK

Escenario: vídeo con crossorigin
  Dado un vídeo de "lucia"
  Cuando se reproduce en la PWA del APK
  Entonces el elemento video lleva crossorigin="anonymous" y la petición al ticket se hace en modo CORS

Escenario: error, certificado no válido
  Dado un servidor con un certificado firmado por una CA que el móvil no conoce
  Cuando la app lo intenta usar
  Entonces la conexión falla y no hay forma de aceptarlo desde la app

Escenario: permiso denegado a la copia de seguridad
  Dado la app con datos
  Cuando se ejecuta adb backup o bmgr backupnow para app.devicecloud.android
  Entonces no se copia ningún dato de la app

Escenario: WebView sin WEB_MESSAGE_LISTENER
  Dado un WebView que no admite la función
  Cuando la PWA llama a link
  Entonces responde bridge_unsupported y la PWA pide actualizar el WebView
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Robolectric) | Construcción de la CSP, decisión de navegación, desactivación del plugin |
| Unidad (Vitest) | `API_BASE_URL`, sin *service worker* en nativo, aviso de versión, pantalla `/setup/server` con el puente simulado y axe |
| Integración (emulador) | CSP real en el documento, navegación externa, rechazo de `blob:`/`data:`/`intent:` en el marco principal, plugin `WebView` sustituido, `adb backup`, CA desconocida |

## Notas de diseño
- Si la cabecera CSP no se pudiera inyectar en alguna versión del WebView, se usa una `<meta>` equivalente generada al arrancar (app-android.md §3.2) y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
