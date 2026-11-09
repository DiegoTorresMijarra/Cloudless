---
id: 0188
titulo: Gestionar la credencial del Dispositivo en el cliente con refresco rotatorio y gracia
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0031]
depende_de: [0028, 0034, 0182, 0187]
estado: pendiente
---

## Contexto
Regla de identity.md §6.5 para E6: el agente descarta la respuesta de un refresh cancelado por timeout y reintenta con el mismo refresh dentro de la gracia de 10 s de las Sesiones `Device`. Decisión del usuario: la persistencia del refresh rotado es atómica y, si un corte la pierde, `relink_required` y el flujo de revinculación de Q34/Q69. Ver [cliente-dotnet.md §4](../../docs/modules/cliente-dotnet.md#4-credencial-del-dispositivo) y [agente-pc.md §7](../../docs/modules/agente-pc.md#7-credencial-y-sesión).

## Alcance
- `IDeviceSession` e `ICredentialSink`: vinculación con el grant de identity.md §6.6, refresco serializado, renovación por reloj monotónico (`expires_in`), `TokenRequestTimeout`, descarte de respuestas tardías, reintentos con el mismo refresh dentro de la gracia (como mucho 2 en 9 s, propuesta local), persistencia antes de usar, estado `RelinkRequired` ante `invalid_grant`, `UnlinkAsync` con `POST /api/devices/me/unlink` (un `401` o `409 device_not_active` al repetirla tras una respuesta perdida es éxito, N6).
- **Persistencia que falla** (revisión del PR #14, N4): el refresh nuevo se conserva en memoria, no se hace ninguna otra petición y `PersistRotatedAsync` se reintenta con espera exponencial; estado `CredentialNotPersisted`.
- **Conectividad y fallos de conexión** (N5): petición barata sin credencial (`GET /.well-known/openid-configuration`) antes de presentar un refresh; una petición que no llegó a salir (conexión rechazada, DNS, TLS) no cuenta como intento ni abre la gracia; solo un timeout después de enviarla.
- Integración con el `AuthenticationHandler` de 0187: ante `401`, un refresco y un reintento.

## Fuera de alcance
- Almacenes de secretos de cada plataforma (0193, 0195). Orden `link` del CLI (0203).

## Criterios de aceptación
```gherkin
Escenario: vincular
  Dado un servidor en proceso con un código de vinculación de "lucia"
  Cuando el cliente llama a LinkAsync con ese código, el nombre "Portátil" y platform windows
  Entonces PersistRotatedAsync recibe el refresh token antes de que LinkAsync devuelva el deviceId

Escenario: refresco cancelado por timeout dentro de la gracia
  Dado un servidor falso que retiene 6 s la primera respuesta de refresco de R1 y responde al instante la segunda
  Cuando el cliente refresca con TokenRequestTimeout 4 s
  Entonces cancela la primera, reintenta con R1 antes de 9 s desde el primer envío, persiste el R2' de la segunda y nunca usa el refresh de la respuesta retenida

Escenario: refresco contra el servidor real con respuesta perdida
  Dado el servidor en proceso con DeviceRefreshReuseLeeway 10 s y un proxy de pruebas que descarta la primera respuesta del refresco
  Cuando el cliente refresca
  Entonces obtiene un access token válido con el reintento y el Dispositivo sigue activo

Escenario: error, la persistencia falla y se recupera (N4)
  Dado un ICredentialSink que lanza al persistir las dos primeras veces y después funciona
  Cuando el cliente recibe R2
  Entonces conserva R2 en memoria, no envía ninguna otra petición mientras tanto, reintenta el guardado con espera, lo guarda al tercer intento y solo entonces usa el access token nuevo

Escenario: error, conexión rechazada al refrescar (N5)
  Dado un servidor que rechaza la conexión (puerto cerrado) durante 30 s y después responde
  Cuando el cliente necesita refrescar con R1
  Entonces no presenta R1 mientras la comprobación de conectividad falla, no consume la gracia, y cuando vuelve el servidor canjea R1 una sola vez y sigue activo

Escenario: permiso denegado, credencial reutilizada
  Dado un refresh R1 ya canjeado fuera de la gracia
  Cuando el cliente lo presenta
  Entonces recibe invalid_grant, el estado pasa a RelinkRequired y no reintenta contra /connect/token

Escenario: un solo refresco a la vez
  Dado diez peticiones concurrentes con el access token caducado
  Cuando se envían
  Entonces el servidor recibe un solo refresco
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Timeout, descarte, reintento dentro y fuera de la gracia, serialización, fallo de persistencia, con `FakeTimeProvider` |
| Integración | Contra el servidor en proceso (OpenIddict, 0034): vinculación, refresco, gracia con respuesta perdida, reutilización fuera de la gracia → `relink_required`, `UnlinkAsync` |

## Notas de diseño
- `TokenRequestTimeout` = 4 s (propuesta local), por debajo de `DeviceRefreshReuseLeeway` (10 s).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
