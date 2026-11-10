---
id: 0245
titulo: Iniciar sesión desde la app en el navegador del sistema con el cliente devicecloud-android
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0033]
depende_de: [0035, 0222, 0244]
estado: pendiente
---

## Contexto
Propuesta provisional de [Q106](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): la PWA del APK inicia sesión en el navegador del sistema con PKCE y redirección a un esquema privado. Ver [app-android.md §3.3](../../docs/modules/app-android.md#33-inicio-de-sesión-q106).

## Alcance
- `angular-auth-oidc-client` (0035) con la autoridad del servidor vinculado, `client_id` `devicecloud-android` y `redirect_uri` `app.devicecloud.android:/oauth/callback` cuando la plataforma es nativa; en el navegador, sin cambios.
- Método del puente `openAuthorization({url})`: solo URL de un servidor configurado con ruta `/connect/authorize`; la abre con `Intent.ACTION_VIEW`.
- Filtro de `Intent` en `MainActivity` (`singleTask`) para el esquema privado; evento `authCallback` con la URL; la PWA llama a `checkAuth(url)`.
- Cierre de sesión: revoca la Sesión `Pwa` y no toca la credencial del Dispositivo.

## Fuera de alcance
- Vincular el móvil (0247).

## Criterios de aceptación
```gherkin
Escenario: inicio de sesión
  Dado la app configurada y sin sesión
  Cuando el usuario pulsa «Iniciar sesión», se identifica en el navegador del sistema y vuelve
  Entonces la PWA tiene una Sesión Pwa y muestra el explorador

Escenario: cierre de sesión no desvincula
  Dado la app con Sesión Pwa y el móvil vinculado
  Cuando el usuario cierra sesión
  Entonces la Sesión Pwa se revoca y el motor sigue con su credencial y sus copias

Escenario: error, state que no coincide
  Dado una redirección al esquema privado con un state que la PWA no generó
  Cuando llega el evento authCallback
  Entonces la biblioteca la rechaza y no canjea el código

Escenario: permiso denegado a una URL que no es del servidor
  Dado la PWA (o un XSS) llama a openAuthorization con https://evil.example/connect/authorize
  Cuando el plugin la recibe
  Entonces responde un error y no abre nada

Escenario: credenciales incorrectas
  Dado una contraseña incorrecta en el navegador
  Cuando el usuario la envía
  Entonces el servidor responde como en E1 y no hay redirección a la app

Escenario: cancelar en el navegador
  Dado el usuario vuelve a la app sin terminar el inicio de sesión
  Cuando la PWA recupera el foco
  Entonces sigue sin sesión y permite reintentarlo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Configuración OIDC por plataforma, manejo de `authCallback` |
| Unidad (Robolectric) | Validación de la URL en `openAuthorization`, filtro de `Intent` |
| Integración (emulador) | Flujo completo con el navegador del emulador (UI Automator) contra el servidor en contenedor |

## Notas de diseño
- Sin AppAuth ni `@capacitor/browser` (Q105): un `Intent` y el filtro de la concha bastan.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
