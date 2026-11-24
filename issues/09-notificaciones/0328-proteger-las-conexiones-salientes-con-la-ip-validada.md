---
id: 0328
titulo: Proteger las conexiones salientes resolviendo y validando en cada envío y conectando a la IP validada
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0002, ADR-0017]
depende_de: [0011, 0315, 0327]
estado: pendiente
---

## Contexto
Decisión del usuario: la resolución DNS se valida en cada envío (contra el *DNS rebinding*) y no se siguen redirecciones. Ver [notifications.md §8.6](../../docs/modules/notifications.md#86-destinos-salientes-ssrf).

## Alcance
- Proyecto nuevo `DeviceCloud.Adapters.Notifications.Http` (registrado en el modelo de los tests de arquitectura) con un `HttpClient` propio:
  - `SocketsHttpHandler.ConnectCallback`: resuelve el host, valida todas las direcciones con `IOutboundDestinationPolicy` y la lista permitida vigente, y abre el *socket* contra una IP admitida; TLS con el nombre de la URL.
  - `UseProxy = false`, `AllowAutoRedirect = false`, sin cookies, `ConnectTimeout` 5 s, tiempo total 10 s, cuerpo leído como mucho 4 KiB y descartado.
- Auditoría agregada `notifications.delivery.blocked` con host y motivo.
- **Cambios de la revisión del PR #20**:
  - **B1**: sin reutilizar conexiones. `PooledConnectionLifetime = TimeSpan.Zero` y `Connection: close`, sin HTTP/2 multiplexado, para que cada envío pase por `ConnectCallback` con la política y la lista vigentes. Justificación en [notifications.md §8.6](../../docs/modules/notifications.md#86-destinos-salientes-ssrf).
  - **N11**: resolvedor DNS y conector de *sockets* (`IOutboundSocketConnector`) inyectables.
  - **U4** (decisión del usuario, 2026-11-14): cálculo de las direcciones de los servicios del despliegue (PostgreSQL y `BlobStore:S3:Endpoint`) al arrancar y cada 5 min.
- Las llamadas del conector pasan por la redacción de 0011: `url.full` reducido a `esquema://host:puerto` y sin los logs de `IHttpClientFactory` (auditoría de coherencia, 2026-11-24, hallazgo I2).

## Fuera de alcance
- Formatos de webhook (0330) y Web Push (0333).

## Criterios de aceptación
```gherkin
Escenario: DNS rebinding
  Dado un DNS de pruebas que responde 93.184.216.34 en la primera consulta y 127.0.0.1 en la segunda
  Cuando se envía dos veces al mismo nombre
  Entonces la primera conecta a la pública y la segunda se rechaza con destination_not_allowed sin abrir conexión a 127.0.0.1

Escenario: conecta a la IP validada
  Dado un nombre que resuelve a una IP pública
  Cuando se envía
  Entonces el socket se abre contra esa IP y el certificado se valida con el nombre

Escenario: proxy de entorno ignorado
  Dado HTTPS_PROXY apuntando a un proxy de pruebas
  Cuando se envía
  Entonces el proxy no recibe nada

Escenario: permiso denegado, privada sin lista permitida
  Cuando un webhook apunta a un receptor en 10.0.0.5
  Entonces el resultado es Failed(destination_not_allowed) y se audita notifications.delivery.blocked con el host

Escenario: dos envíos seguidos con un cambio de DNS entre ellos (B1)
  Dado un primer envío a un nombre que resuelve a 93.184.216.34 y llega
  Cuando el DNS de pruebas pasa a 127.0.0.1 y se envía otra vez al mismo nombre de inmediato
  Entonces el conector de sockets se llama dos veces y el segundo envío se rechaza con destination_not_allowed sin conexión a 127.0.0.1

Escenario: dos envíos seguidos con un cambio de la lista permitida entre ellos (B1)
  Dado un primer envío entregado a https://10.0.0.5:8443/ permitido
  Cuando el superadmin quita la entrada y se envía otra vez de inmediato
  Entonces el segundo abre conexión nueva y se rechaza con destination_not_allowed

Escenario: permiso denegado, servicio del despliegue (U4)
  Dado 10.0.0.0/8 en la lista permitida y la cadena de conexión de PostgreSQL apuntando a un nombre que resuelve a 10.0.0.3
  Cuando un webhook apunta a https://10.0.0.3/
  Entonces se rechaza con forbidden_address sin conexión

Escenario: lista permitida
  Dado {cidr: 10.0.0.5/32, ports: [8443]} en la lista
  Cuando el webhook apunta a https://10.0.0.5:8443/
  Entonces se entrega

Escenario: error, DNS que no resuelve
  Cuando el nombre no existe
  Entonces el resultado es Retry(dns_failed)

Escenario: la URL del webhook no llega a las trazas ni a los logs
  Dado el exportador de trazas en memoria de 0011, la captura de logs y un webhook "https://hooks.example.org/t/secreto-123?token=abc"
  Cuando se envía una entrega
  Entonces url.full es "https://hooks.example.org:443" y ningún span, atributo ni log contiene "secreto-123" ni "token=abc"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Envío real con el exportador de trazas en memoria y la captura de logs de 0011: la URL del webhook no aparece (hallazgo I2) |
| Integración | `ConnectCallback` con un resolvedor inyectable (DNS falso) y el receptor de 0327 |
| Arquitectura | El adaptador solo referencia `Notifications.Application` y `Notifications.Domain`; nadie más lo referencia salvo el Host |

## Notas de diseño
- El resolvedor y el conector de *sockets* son puertos internos del adaptador para poder sustituirlos en los tests (N11): el conector cuenta las conexiones y registra la `IPEndPoint` de cada una.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
