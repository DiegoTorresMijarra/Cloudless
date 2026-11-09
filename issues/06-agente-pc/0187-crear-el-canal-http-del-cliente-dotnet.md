---
id: 0187
titulo: Crear el canal HTTP de DeviceCloud.Client con cabeceras, errores, reintentos y presupuesto de peticiones
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0013, ADR-0018]
depende_de: [0186]
estado: pendiente
---

## Contexto
`DeviceCloud.Client` es el cliente .NET del protocolo de E4. Su canal HTTP aplica las reglas comunes del protocolo (cabecera de versión, Problem Details, `Retry-After`) y protege al servidor de un agente defectuoso (decisión del usuario: respetar `Retry-After` y los límites de E4). Ver [cliente-dotnet.md §3](../../docs/modules/cliente-dotnet.md#3-canal-http) y [agente-pc.md §13](../../docs/modules/agente-pc.md#13-reloj-red-y-servidor).

## Alcance
- `DeviceCloudClientOptions` y la cadena de manejadores de cliente-dotnet.md §3: selección de URL (principal y alternativas), cabeceras `DeviceCloud-Protocol` y `DeviceCloud-Agent`, autenticación (con un `IDeviceSession` de prueba en este issue), presupuesto (dos limitadores de cubo de fichas al 80 % de los límites publicados), reintentos (`Retry-After` en segundos y en fecha, exponencial con *jitter* hasta 5 min, solo errores de red, `429` y `503`, y solo para la **lista cerrada** de peticiones de agente-pc.md §13: fuera `/connect/token`, `POST /api/devices/me/unlink` y tus, revisión del PR #14, N6), Problem Details → `ProtocolException`, redacción de secretos.
- `426` marca el estado `ProtocolUnsupported` y bloquea las peticiones posteriores salvo el catálogo de versiones.
- TLS: solo `https` (salvo *loopback*), raíz adicional opcional sin opción de desactivar la validación.

## Fuera de alcance
- Credencial y refresco (0188). Llamadas del protocolo (0189). tus (0190).

## Criterios de aceptación
```gherkin
Escenario: cabeceras del protocolo
  Dado un servidor falso que registra las peticiones
  Cuando el canal envía GET /api/backup/device/jobs, OPTIONS /uploads y GET /api/agent-releases
  Entonces la primera lleva DeviceCloud-Protocol 1 y DeviceCloud-Agent, la segunda no lleva DeviceCloud-Protocol y la tercera tampoco

Escenario: Retry-After se respeta
  Dado un servidor falso que responde 429 con Retry-After 7 y después 200
  Cuando el canal envía la petición con un TimeProvider de pruebas
  Entonces no reintenta antes de 7 s y devuelve el 200

Escenario: presupuesto propio por debajo del límite
  Dado limits.requestsPerMinute 60
  Cuando el motor intenta 100 peticiones a /api/backup/* en un minuto
  Entonces el canal deja salir como mucho 48 y retiene el resto

Escenario: error, protocolo no admitido
  Dado un servidor falso que responde 426 protocol_unsupported con minimum 2
  Cuando el canal envía cualquier petición del protocolo
  Entonces lanza ProtocolException con code protocol_unsupported, el estado pasa a ProtocolUnsupported y las peticiones siguientes del protocolo fallan sin salir a la red

Escenario: error, petición fuera de la lista de reintentos (N6)
  Dado un servidor falso que corta la conexión tras recibir POST /api/devices/me/unlink y POST /connect/token
  Cuando el canal envía cada una
  Entonces ninguna se reintenta automáticamente y la excepción llega al llamante

Escenario: error 4xx no se reintenta
  Dado un servidor falso que responde 409 run_not_active
  Cuando el canal envía la petición
  Entonces lanza ProtocolException con ese code sin reintentar

Escenario: permiso denegado por TLS
  Dado un servidor con un certificado de una CA que no es del sistema ni la configurada
  Cuando el canal se conecta
  Entonces falla la conexión y no hay forma de configurarlo para aceptarla sin la CA

Escenario: secretos fuera de los logs
  Dado un registro de pruebas
  Cuando el canal envía una petición con Authorization y un cuerpo con refresh_token
  Entonces ninguna línea registrada contiene el token
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Cada manejador con un `HttpMessageHandler` falso y `FakeTimeProvider`; mapeo de códigos conocidos y desconocidos según su estado HTTP |
| Integración | Conexión TLS con una CA de pruebas como raíz adicional (Kestrel en proceso) |

## Notas de diseño
- Sin dependencias fuera de .NET ([Q95](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), confirmada; los paquetes de Q94 son del agente, no del cliente).
- El presupuesto se ajusta a `GET /api/backup/protocol`; hasta leerlo, usa los valores por defecto de E4 (60 y 600).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
