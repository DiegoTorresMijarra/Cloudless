---
id: 0223
titulo: Admitir CORS para el origen de la app Android solo en las rutas que se autentican con Authorization o con un ticket de contenido
epica: E7 App Android
tipo: feature
tamaño: S
adrs: [ADR-0018, ADR-0033]
depende_de: [0022, 0115, 0141, 0147]
estado: pendiente
---

## Contexto
La PWA del APK llama a la API desde `https://localhost` (aceptado por el usuario en [Q106](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Sin cookies en la API, permitir ese origen no da acceso a nada sin un *bearer*. Ver [identity.md §14.2](../../docs/modules/identity.md#142-cors-para-el-origen-de-la-app).

## Alcance
- Ajuste de infraestructura `Network:Cors:AppOrigins` (por defecto `["https://localhost"]`; vacío desactiva CORS), validado al arrancar (orígenes absolutos sin ruta).
- Política CORS en el Host para `/api/*` (salvo `/api/auth/login` y `/api/auth/consent`), `/connect/token`, `/connect/revoke`, `/connect/userinfo`, `/.well-known/*`, `/uploads` y, solo `GET`/`HEAD`, los tickets de contenido `/api/content/*` (0141; revisión del PR #16, N2: la PWA del APK los carga con `crossorigin="anonymous"`), con `Range` permitida y `Content-Range`, `Accept-Ranges` y `Content-Length` expuestas; nunca en `/connect/authorize`. `Cross-Origin-Resource-Policy` y `frame-ancestors` no cambian.
- Sin `Access-Control-Allow-Credentials`; métodos, cabeceras permitidas y expuestas (incluidas las de tus y `DeviceCloud-Upload-Result`) y `Access-Control-Max-Age` 600 s de identity.md §14.2.
- Las *preflight* no cuentan en los límites de peticiones.

## Fuera de alcance
- El cliente OAuth (0222). La CSP de la PWA en el APK (0244).

## Criterios de aceptación
```gherkin
Escenario: preflight de la app
  Dado el origen https://localhost en AppOrigins
  Cuando llega OPTIONS /api/nodes/{id}/children con Origin https://localhost y Access-Control-Request-Headers authorization
  Entonces responde 204 con Access-Control-Allow-Origin https://localhost, sin Access-Control-Allow-Credentials

Escenario: subida tus desde la app
  Dado una subida interactiva registrada por "lucia" desde la app
  Cuando la PWA del APK hace POST /uploads y PATCH con Origin https://localhost
  Entonces las respuestas exponen Location, Upload-Offset y DeviceCloud-Upload-Result al JavaScript

Escenario: vídeo con ticket desde la app
  Dado un ticket inline de un vídeo de "lucia"
  Cuando la PWA del APK lo carga con <video crossorigin="anonymous"> y Range bytes=0-
  Entonces la respuesta 206 lleva Access-Control-Allow-Origin https://localhost y expone Content-Range, sin Access-Control-Allow-Credentials

Escenario: error, origen no permitido
  Dado AppOrigins por defecto
  Cuando llega una petición con Origin https://evil.example
  Entonces la respuesta no lleva cabeceras CORS

Escenario: permiso denegado, rutas de la cookie de autorización
  Dado el origen https://localhost permitido
  Cuando llega OPTIONS /api/auth/login o una petición a /connect/authorize con ese Origin
  Entonces la respuesta no lleva cabeceras CORS

Escenario: CORS desactivado
  Dado AppOrigins vacío
  Cuando llega una preflight desde https://localhost
  Entonces no hay cabeceras CORS

Escenario: error de configuración
  Dado AppOrigins con "https://localhost/app"
  Cuando arranca el Host
  Entonces no arranca y el log explica que un origen no lleva ruta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Tabla de rutas × orígenes con el servidor en proceso: cabeceras presentes o ausentes, cabeceras expuestas de tus, *preflight* fuera de los límites, configuración inválida |

## Notas de diseño
- La política vive en el Host (composición), no en los módulos.
- Por qué no añade riesgo: identity.md §14.2. Una app nativa no está limitada por CORS, así que el control real siguen siendo los tokens.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
