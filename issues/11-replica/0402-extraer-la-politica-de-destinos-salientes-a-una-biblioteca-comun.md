---
id: 0402
titulo: Extraer la política de destinos salientes a una biblioteca común con la lista permitida de la réplica
epica: E11 Réplica
tipo: chore
tamaño: M
adrs: [ADR-0038, ADR-0044, ADR-0029, ADR-0002]
depende_de: [0315, 0328]
estado: pendiente
---

## Contexto
ADR-0044 (punto 9) aplica la política de destinos salientes de ADR-0038 a los endpoints S3. La política vive en Notifications (0314) y el conector protegido en su adaptador HTTP (0328); Replication no puede referenciar internals de otro módulo (ADR-0002). Ver [replication-s3.md §17](../../docs/modules/replication-s3.md#17-destinos-salientes) y [notifications.md §18.3](../../docs/modules/notifications.md#183-política-de-destinos-salientes-compartida).

## Alcance
- Proyecto nuevo `src/Server/Shared/DeviceCloud.OutboundHttp`, sin referencias a módulos ni a ASP.NET Core: la tabla de direcciones de [notifications.md §8.6](../../docs/modules/notifications.md#86-destinos-salientes-ssrf), la validación de URL, los servicios del despliegue y el `SocketsHttpHandler` con `ConnectCallback` a la IP validada, sin proxy ni redirecciones, con el resolvedor y el conector inyectables.
- Opciones por llamante: lista permitida, puertos públicos y `PooledConnectionLifetime` (cero para los webhooks, como hasta ahora; 5 min para la réplica).
- Notifications pasa a usarla **sin cambiar** reglas, códigos ni tests (los de 0314 y 0328 siguen en verde). Si 0314 y 0328 no están implementados, se implementan aquí directamente.
- Ajuste de negocio `Replication:Replica:S3PrivateAllowlist` con el tipo de 0315 (hasta 32 entradas dentro de «Privada y local»), aportado por Replication.
- Tests de arquitectura: la biblioteca no referencia módulos; solo la usan `Adapters.Notifications.Http` y `Adapters.Replication.S3`.
- La biblioteca conserva la redacción de 0011 sobre sus conexiones: `url.full` sin ruta ni consulta y sin los logs de `IHttpClientFactory` (auditoría de coherencia, 2026-11-24, hallazgo I2).

## Fuera de alcance
- El cliente S3 (0407). La pantalla de la lista permitida (0441 la enlaza; el editor es el de 0339).

## Criterios de aceptación
```gherkin
Escenario: Notifications no cambia
  Dado la suite de 0314 y 0328
  Cuando se ejecuta tras la extracción
  Entonces pasa entera sin cambios en sus aserciones

Escenario: endpoint S3 público
  Dado la política con las opciones de la réplica
  Cuando se valida https://s3.eu-central-1.example.com resuelto a una IP pública
  Entonces se admite

Escenario: S3 de casa sin lista permitida
  Cuando se valida https://nas.local:9000 resuelto a 192.168.1.20
  Entonces se rechaza con destination_not_allowed

Escenario: S3 de casa permitido
  Dado 192.168.1.0/24 con el puerto 9000 en Replication:Replica:S3PrivateAllowlist
  Cuando se valida https://nas.local:9000
  Entonces se admite

Escenario: la lista de Notifications no vale para la réplica
  Dado 192.168.1.0/24 solo en Notifications:WebhookPrivateAllowlist
  Cuando se valida el endpoint S3 en 192.168.1.20
  Entonces se rechaza

Escenario: motor de Blobs del propio despliegue
  Dado el motor de Blobs del despliegue en 172.18.0.5 y 172.16.0.0/12 en la lista permitida de la réplica
  Cuando se valida un endpoint que resuelve a 172.18.0.5
  Entonces se rechaza con forbidden_address

Escenario: http
  Cuando se valida http://s3.example.com
  Entonces se rechaza con invalid_endpoint (https_required)

Escenario: permiso denegado al editar la lista
  Dado un admin en su Sesión Pwa
  Cuando cambia Replication:Replica:S3PrivateAllowlist
  Entonces 403 superadmin_required

Escenario: la biblioteca común no filtra URLs a las trazas
  Dado el exportador de trazas en memoria de 0011 y un Destino S3 con prefijo "familia/réplica"
  Cuando el conector de la biblioteca hace una petición de la réplica y otra de un webhook
  Entonces url.full de ambas solo tiene esquema, host y puerto, y ningún log contiene la ruta del objeto ni la del webhook
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Redacción de 0011 sobre el conector extraído, con una petición S3 y otra de webhook (hallazgo I2) |
| Dominio | Tabla de direcciones con las dos configuraciones |
| Integración | Conector con resolvedor falso (*rebinding*), conexión reutilizada como mucho 5 min en la réplica y nunca en los webhooks |
| Arquitectura | Referencias de la biblioteca |

## Notas de diseño
- `http` para un S3 de la red de casa: no (decisión del usuario en [Q130](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), revisión del PR #23).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
