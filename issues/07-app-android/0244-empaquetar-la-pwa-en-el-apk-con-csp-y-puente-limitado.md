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
- `BridgeWebViewClient` propio en `:app`: cabecera CSP de app-android.md §3.2 en la respuesta del `index.html` con los orígenes configurados; navegación fuera de `https://localhost` → navegador del sistema; `onReceivedSslError` siempre cancela.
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
  Dado un HTML subido y mostrado en la vista previa sandbox
  Cuando su contenido intenta androidBridge.postMessage para llamar a DeviceCloudBackup
  Entonces el plugin no recibe ninguna llamada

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
| Integración (emulador) | CSP real en el documento, navegación externa, `iframe sandbox` sin puente, `adb backup`, CA desconocida |

## Notas de diseño
- Si la cabecera CSP no se pudiera inyectar en alguna versión del WebView, se usa una `<meta>` equivalente generada al arrancar (app-android.md §3.2) y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
