---
id: 0245
titulo: Iniciar sesión desde la app en una Activity propia con un WebView aislado y sin puente
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0033, ADR-0034]
depende_de: [0035, 0222, 0244]
estado: pendiente
---

## Contexto
Decisión del usuario U1 (2026-11-10, revisión del PR #16; [ADR-0034](../../docs/adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)): el inicio de sesión se hace en una Activity propia con un WebView sin el puente de Capacitor, que carga `/connect/authorize` del servidor configurado y captura la redirección en `shouldOverrideUrlLoading`, sin salir de la app; ninguna otra app puede recibir el código. Sustituye la propuesta provisional de Q106 (navegador del sistema y esquema privado). Ver [app-android.md §3.3](../../docs/modules/app-android.md#33-inicio-de-sesión-adr-0034).

## Alcance
- `angular-auth-oidc-client` (0035) con la autoridad del servidor vinculado, `client_id` `devicecloud-android` y `redirect_uri` `https://app.devicecloud.invalid/oauth/callback` cuando la plataforma es nativa; en el navegador, sin cambios.
- Método del puente `openAuthorization({url})`: solo URL de un servidor configurado, ruta `/connect/authorize`, `client_id` y `redirect_uri` de la app; abre `AuthActivity`.
- `AuthActivity` en `:app`: proceso propio (`android:process=":auth"`) con `WebView.setDataDirectorySuffix("auth")`, sin Capacitor ni interfaces JavaScript; JavaScript activo solo para la página de login del servidor; navegación permitida solo a los orígenes del servidor configurado; `shouldOverrideUrlLoading` (también en redirecciones) compara esquema, host, puerto y ruta **exactos** con la `redirect_uri`: si coincide, no la carga y devuelve `code` y `state`; cualquier otra URL se bloquea. Al terminar o cancelar se borran sus cookies y su almacenamiento web.
- Evento `authCallback` con la URL reconstruida; la PWA llama a `checkAuth(url)`.
- Cierre de sesión: revoca la Sesión `Pwa` y no toca la credencial del Dispositivo.

## Fuera de alcance
- Vincular el móvil (0247).

## Criterios de aceptación
```gherkin
Escenario: inicio de sesión
  Dado la app configurada y sin sesión
  Cuando el usuario pulsa «Iniciar sesión» y se identifica en AuthActivity
  Entonces la redirección se captura sin cargarla, AuthActivity se cierra y la PWA tiene una Sesión Pwa y muestra el explorador

Escenario: cookie aislada
  Dado un inicio de sesión terminado en AuthActivity
  Cuando se inspeccionan las cookies del WebView de Capacitor
  Entonces no contienen __Host-dc.auth, y el almacén de AuthActivity está vacío tras cerrarse

Escenario: navegación fuera del servidor bloqueada
  Dado AuthActivity abierta
  Cuando la página intenta navegar a https://evil.example o a un esquema que no es https
  Entonces la navegación se bloquea y no se abre nada fuera de la app

Escenario: cierre de sesión no desvincula
  Dado la app con Sesión Pwa y el móvil vinculado
  Cuando el usuario cierra sesión
  Entonces la Sesión Pwa se revoca y el motor sigue con su credencial y sus copias

Escenario: error, state que no coincide
  Dado una redirección capturada con un state que la PWA no generó
  Cuando llega el evento authCallback
  Entonces la biblioteca la rechaza y no canjea el código

Escenario: permiso denegado a una URL que no es del servidor
  Dado la PWA (o un XSS) llama a openAuthorization con https://evil.example/connect/authorize
  Cuando el plugin la recibe
  Entonces responde un error y no abre nada

Escenario: credenciales incorrectas
  Dado una contraseña incorrecta en AuthActivity
  Cuando el usuario la envía
  Entonces el servidor responde como en E1 y no hay redirección capturada

Escenario: cancelar
  Dado AuthActivity abierta
  Cuando el usuario pulsa atrás sin terminar
  Entonces la Activity se cierra sin resultado, se borra su almacén, la PWA sigue sin sesión y permite reintentarlo

Escenario: redirección casi igual
  Dado una redirección a https://app.devicecloud.invalid/oauth/callback/x o con otro puerto
  Cuando la ve shouldOverrideUrlLoading
  Entonces no se acepta como la redirección, se bloquea y no se devuelve ningún código
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Configuración OIDC por plataforma, manejo de `authCallback` |
| Unidad (Robolectric) | Validación de la URL en `openAuthorization`; comparación exacta de la redirección; política de navegación de `AuthActivity` |
| Integración (emulador) | Flujo completo en `AuthActivity` (UI Automator) contra el servidor en contenedor; aislamiento de cookies entre procesos; cancelación |

## Notas de diseño
- Sin AppAuth ni `@capacitor/browser` (Q105): una Activity con un `WebView` del sistema basta.
- Desviación de RFC 8252 aceptada y explicada en ADR-0034.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
