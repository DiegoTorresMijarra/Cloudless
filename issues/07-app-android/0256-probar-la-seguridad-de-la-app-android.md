---
id: 0256
titulo: Probar la seguridad de la app Android (puente, copias de seguridad, credencial, APK, perfiles y DoS)
epica: E7 App Android
tipo: test
tamaño: M
adrs: [ADR-0010, ADR-0017, ADR-0032, ADR-0033]
depende_de: [0217, 0251, 0252, 0254]
estado: pendiente
---

## Contexto
Amenazas de [app-android.md §14](../../docs/modules/app-android.md#14-seguridad): contenido de usuario que invoca el plugin, `allowBackup` y `adb`, la credencial del Dispositivo y la Sesión `Pwa` en el mismo proceso, un APK falsificado, varios perfiles y DoS al servidor.

## Alcance
- Puente: HTML, SVG y PDF subidos y abiertos desde la PWA del APK (se abren en el navegador del sistema) y una página de prueba que intenta `androidBridge.postMessage`, `window.open` o navegar el marco principal a `blob:`, `data:`, `javascript:` o `intent:`; un `iframe` de prueba inyectado en la compilación de depuración que llama a `parent.androidBridge.postMessage`; `WebView.setServerBasePath` y `CapacitorHttp` desde JavaScript (revisión del PR #16, N1). El plugin no recibe nada y el WebView sigue en `https://localhost`.
- Inicio de sesión (ADR-0034): la cookie `__Host-dc.auth` no aparece en el WebView de Capacitor; una redirección casi igual no devuelve código; ninguna otra app instalada recibe el código (una app de prueba que registra el antiguo esquema privado no recibe nada).
- Copias: `adb backup`, `bmgr backupnow` y transferencia simulada (`bmgr` con transporte de pruebas) sin datos de la app; compilación de publicación sin `run-as`.
- Credencial y Sesiones: ni el puente ni el WebView exponen la credencial (búsqueda en el almacenamiento del WebView, en el log y en los eventos); la Sesión `Device` contra rutas de la PWA → `403 session_kind_not_allowed`; cerrar sesión en la PWA no desvincula.
- APK: actualización con otra firma rechazada antes del instalador (0251) y por el sistema.
- Perfiles: la app en un usuario secundario (`pm create-user`) es otro Dispositivo con su estado; no lee el almacenamiento del principal.
- DoS: un servidor que responde `429`/`503` con `Retry-After` y la app nunca lo adelanta; tras 10 fallos, espera al siguiente tick.
- CSP y notificaciones en la pantalla bloqueada.

## Fuera de alcance
- Root (riesgo aceptado).

## Criterios de aceptación
```gherkin
Escenario: un fichero visto en la PWA no invoca el plugin
  Dado un HTML subido con un script que llama a androidBridge.postMessage para unlink
  Cuando se abre su vista previa en la app
  Entonces el plugin no registra ninguna llamada y el móvil sigue vinculado

Escenario: navegación blob en el marco principal
  Dado la PWA del APK con una página de prueba
  Cuando intenta location.href = URL.createObjectURL(new Blob([html], {type: "text/html"}))
  Entonces la navegación se rechaza y el plugin no recibe ninguna llamada

Escenario: el puente desde un iframe
  Dado un iframe del mismo origen inyectado en la compilación de depuración
  Cuando llama a parent.androidBridge.postMessage para unlink
  Entonces Capacitor no despacha la llamada y el móvil sigue vinculado

Escenario: permiso denegado a la copia de seguridad
  Dado la app vinculada
  Cuando se ejecuta adb backup -f out.ab app.devicecloud.android
  Entonces el archivo no contiene credential.bin, state.db ni el almacenamiento del WebView

Escenario: setServerBasePath y CapacitorHttp desde JavaScript
  Dado la PWA del APK con una página de prueba
  Cuando llama a WebView.setServerBasePath o a CapacitorHttp desde JavaScript
  Entonces el plugin no recibe nada y el WebView sigue en https://localhost

Escenario: la cookie de la PWA no entra en el WebView de Capacitor
  Dado el inicio de sesión en el WebView aislado (ADR-0034)
  Cuando se examina el WebView de Capacitor tras vincular
  Entonces la cookie __Host-dc.auth no está en él, una redirección casi igual no devuelve código y una app de prueba con el antiguo esquema privado no recibe nada

Escenario: transferencia entre dispositivos simulada
  Dado la app vinculada y el transporte de pruebas de bmgr
  Cuando se ejecuta bmgr backupnow y se restaura en otro emulador
  Entonces la app restaurada no tiene credencial ni estado y queda sin vincular

Escenario: permiso denegado, Sesión Device contra las rutas de la PWA
  Dado la Sesión Device de la app vinculada
  Cuando llama a GET /api/nodes/{id} o a una ruta de administración
  Entonces 403 session_kind_not_allowed

Escenario: cerrar sesión en la PWA no desvincula
  Dado la app vinculada y con Sesión Pwa
  Cuando el usuario cierra sesión en la PWA
  Entonces el Dispositivo sigue vinculado y su siguiente copia se ejecuta

Escenario: error, tras 10 fallos espera al siguiente tick
  Dado un servidor que devuelve 503 a todas las peticiones
  Cuando el motor acumula 10 fallos seguidos
  Entonces deja de intentarlo hasta el siguiente tick de WorkManager y no entra en bucle

Escenario: la pantalla bloqueada y la CSP
  Dado una notificación de borrado masivo pendiente y la pantalla bloqueada
  Cuando se mira la notificación y se carga una página con un recurso de otro origen
  Entonces la notificación no muestra nombres de ficheros ni de carpetas y la CSP bloquea el recurso externo

Escenario: error, APK falsificado
  Dado un APK con el mismo paquete firmado con otra clave
  Cuando la app lo descarga como actualización
  Entonces no lanza el instalador y lo registra

Escenario: varios perfiles
  Dado la app instalada en el usuario 0 y en el usuario 10, vinculadas
  Cuando se listan los Dispositivos de "lucia"
  Entonces son dos Dispositivos distintos y el Job del usuario 10 no ve los ficheros del usuario 0

Escenario: Retry-After respetado
  Dado un servidor que responde 429 con Retry-After 120 a los lotes
  Cuando el motor envía el plan
  Entonces no repite la petición antes de 120 s

Escenario: la credencial no aparece en el WebView
  Dado la app vinculada y con Sesión Pwa
  Cuando se vuelcan localStorage, sessionStorage e IndexedDB del WebView y el log de la app
  Entonces no contienen el refresh token del Dispositivo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (emulador) | Todos los escenarios anteriores |

## Notas de diseño
- La transferencia entre dispositivos se simula con el transporte de pruebas de `bmgr`; la real se comprueba en la lista de 0257 si el usuario tiene dos móviles.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
