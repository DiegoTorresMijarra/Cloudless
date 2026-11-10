---
id: 0226
titulo: Crear el canal HTTP del motor con cabeceras, Problem Details, Retry-After, presupuesto y redacción
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0018, ADR-0033]
depende_de: [0225]
estado: pendiente
---

## Contexto
El motor habla con el servidor con su propio cliente HTTP (OkHttp, Q105), separado del WebView. Reglas del canal de E6 ([cliente-dotnet.md §3](../../docs/modules/cliente-dotnet.md#3-canal-http)) y de [app-android.md §13](../../docs/modules/app-android.md#13-red-reloj-y-servidor).

## Alcance
- Interceptores de OkHttp en `:engine`: selección de URL (principal y alternativa, solo ante error de red), `DeviceCloud-Protocol: 1` donde corresponde, `DeviceCloud-Agent: devicecloud-android/<versión> (android; <abi>)`, `Authorization` desde la sesión (0229) con un solo refresco ante `401`, presupuesto del 80 % de los límites de `GET /api/backup/protocol` con dos limitadores de cubo de fichas, reintentos solo de la **lista cerrada** (agente-pc.md §13) con `Retry-After` en segundos o fecha y espera exponencial con *jitter* hasta 5 min, `ProtocolException` desde Problem Details, `426` que marca la sesión como `ProtocolUnsupported`.
- Redacción de `Authorization`, `refresh_token`, `access_token`, `link_code` y metadatos tus en cualquier registro.
- Solo `https` (salvo *loopback* en depuración); TLS con el `TrustManager` de la plataforma (la configuración de seguridad de red, Q107), sin forma de desactivar la validación.

## Fuera de alcance
- Credencial y refresco (0229). Clientes del protocolo y tus (0230, 0231).

## Criterios de aceptación
```gherkin
Escenario: cabeceras del protocolo
  Dado el canal configurado con la app 1.0.0 en arm64
  Cuando pide GET /api/backup/device/jobs
  Entonces lleva DeviceCloud-Protocol 1, DeviceCloud-Agent "devicecloud-android/1.0.0 (android; arm64)" y Authorization

Escenario: 429 con Retry-After
  Dado un servidor falso que responde 429 con Retry-After 20 a un lote
  Cuando el canal lo reintenta
  Entonces no lo repite antes de 20 s y usa el mismo cuerpo

Escenario: error, petición fuera de la lista cerrada
  Dado un POST /api/devices/me/unlink que falla por error de red
  Cuando el canal recibe el error
  Entonces no lo reintenta solo

Escenario: permiso denegado por el servidor
  Dado una respuesta 403 session_kind_not_allowed
  Cuando el canal la recibe
  Entonces lanza ProtocolException con ese código y no reintenta

Escenario: protocolo no admitido
  Dado una respuesta 426 protocol_unsupported
  Cuando el canal la recibe
  Entonces marca la sesión como ProtocolUnsupported y rechaza las peticiones siguientes salvo el catálogo

Escenario: URL alternativa
  Dado la URL principal inalcanzable y la alternativa disponible
  Cuando se hace una petición
  Entonces se usa la alternativa y se recuerda; un 500 de la principal no provoca el cambio

Escenario: secretos fuera del log
  Dado el registro de depuración activado
  Cuando se canjea un refresh token
  Entonces ninguna línea del log contiene el token ni la cabecera Authorization
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Cada interceptor con `mockwebserver`: cabeceras, lista cerrada, `Retry-After`, presupuesto, `426`, URL alternativa, redacción |

## Notas de diseño
- El presupuesto se recalcula al leer los límites al arrancar y tras cada vinculación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
