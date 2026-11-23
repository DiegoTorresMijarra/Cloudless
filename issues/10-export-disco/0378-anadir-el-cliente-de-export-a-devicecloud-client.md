---
id: 0378
titulo: Añadir el cliente del export a DeviceCloud.Client
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0041, ADR-0031]
depende_de: [0189, 0377]
estado: pendiente
---

## Contexto
El agente usa `DeviceCloud.Client` para todo el protocolo. Ver [cliente-dotnet.md §8](../../docs/modules/cliente-dotnet.md#8-ampliaciones-de-e10).

## Alcance
- `IExportClient` con las llamadas de [protocolo-backup.md §10](../../docs/modules/protocolo-backup.md#10-ampliaciones-de-e10).
- Lista cerrada del `RetryHandler` ampliada (GET, `runs` con `requestId`, `progress`, `issues` con `batchId`, `complete`, `cancel`); `ConfirmMarkerAsync` sin reintento automático.
- Cubo nuevo de `RateBudgetHandler` con `exportContentRequestsPerMinute`.
- Mapeo de los códigos nuevos (`target_not_found`, `export_run_not_ready`, `export_run_not_active`, `content_not_in_inventory`, `too_many_export_runs`).

## Fuera de alcance
- Uso por el agente (0379–0382).

## Criterios de aceptación
```gherkin
Escenario: paginación del inventario
  Dado un servidor falso con 3 páginas de elementos
  Cuando se enumera ListItemsAsync
  Entonces se reciben todos en orden

Escenario: reanudación del contenido
  Cuando la descarga se corta en el byte 5000
  Entonces OpenContentAsync con offset 5000 envía Range y comprueba que el ETag no cambia

Escenario: permiso denegado, Sesión no válida
  Cuando el servidor responde 401 dos veces
  Entonces el cliente refresca una vez y después marca RelinkRequired

Escenario: error, inventario no listo
  Cuando el servidor responde 409 export_run_not_ready
  Entonces el cliente lanza ProtocolException con ese código sin reintentar
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Manejadores y mapeo con `HttpMessageHandler` falso |
| Integración | Llamadas contra el servidor en proceso |
| Arquitectura | `DeviceCloud.Client` sigue sin paquetes fuera de .NET |

## Notas de diseño
- DTOs en `DeviceCloud.Contracts.Export.V1`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
