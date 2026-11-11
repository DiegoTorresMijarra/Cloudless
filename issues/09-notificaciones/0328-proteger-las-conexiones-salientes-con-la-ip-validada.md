---
id: 0328
titulo: Proteger las conexiones salientes resolviendo y validando en cada envío y conectando a la IP validada
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0002, ADR-0017]
depende_de: [0315, 0327]
estado: pendiente
---

## Contexto
Decisión del usuario: la resolución DNS se valida en cada envío (contra el *DNS rebinding*) y no se siguen redirecciones. Ver [notifications.md §8.6](../../docs/modules/notifications.md#86-destinos-salientes-ssrf).

## Alcance
- Proyecto nuevo `DeviceCloud.Adapters.Notifications.Http` (registrado en el modelo de los tests de arquitectura) con un `HttpClient` propio:
  - `SocketsHttpHandler.ConnectCallback`: resuelve el host, valida todas las direcciones con `IOutboundDestinationPolicy` y la lista permitida vigente, y abre el *socket* contra una IP admitida; TLS con el nombre de la URL.
  - `UseProxy = false`, `AllowAutoRedirect = false`, sin cookies, `ConnectTimeout` 5 s, tiempo total 10 s, cuerpo leído como mucho 4 KiB y descartado.
- Auditoría agregada `notifications.delivery.blocked` con host y motivo.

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

Escenario: lista permitida
  Dado {cidr: 10.0.0.5/32, ports: [8443]} en la lista
  Cuando el webhook apunta a https://10.0.0.5:8443/
  Entonces se entrega

Escenario: error, DNS que no resuelve
  Cuando el nombre no existe
  Entonces el resultado es Retry(dns_failed)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | `ConnectCallback` con un resolvedor inyectable (DNS falso) y el receptor de 0327 |
| Arquitectura | El adaptador solo referencia `Notifications.Application` y `Notifications.Domain`; nadie más lo referencia salvo el Host |

## Notas de diseño
- El resolvedor es un puerto interno del adaptador para poder sustituirlo en los tests.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
