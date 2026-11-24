---
id: 0189
titulo: Implementar el cliente del protocolo de backup, de restauración y del catálogo de versiones
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0031, ADR-0032]
depende_de: [0119, 0179, 0181, 0185, 0187]
estado: pendiente
---

## Contexto
`DeviceCloud.Client` envuelve cada endpoint del protocolo de E4 y de sus ampliaciones de E6 con los DTOs de `Shared/DeviceCloud.Contracts`. Ver [cliente-dotnet.md §2](../../docs/modules/cliente-dotnet.md#2-api-pública) y [protocolo-backup.md §4 y §8](../../docs/modules/protocolo-backup.md#4-endpoints).

## Alcance
- `IBackupProtocolClient`: protocolo, Jobs con `ETag` (`ConditionalResult` con `304`), abrir y leer Ejecuciones, lotes, cierre (`ClosePlanOutcome`: `Linking` con progreso, `Uploading`, `QuotaExceeded` con los ámbitos, `Incomplete` con `expected`/`received`), subidas pendientes (paginadas), `replan`, `complete`, `cancel`, estado y `finalize` de una subida.
- `IRestoreClient`: raíces, listado paginado (con `includeTrash`, decisión del usuario U2, 2026-11-09), Versiones y contenido con `Range` (comprobando que el `ETag` no cambia al reanudar).
- `IAgentReleaseClient`: catálogo.
- Cabeceras y cubos de [cliente-dotnet.md §3](../../docs/modules/cliente-dotnet.md) para la restauración: `DeviceCloud-Protocol: 1` en `/api/backup/device/restore/*`; los listados y el catálogo de versiones cuentan en el cubo de `/api/backup/*` (60 por minuto) y el **contenido** en un cubo propio con `limits.restoreRequestsPerMinute` (600), con `429 too_many_downloads` respetando `Retry-After`.

## Fuera de alcance
- tus (0190). Lógica del motor (0198, 0199) y de la restauración (0204).

## Criterios de aceptación
```gherkin
Escenario: una Ejecución completa contra el servidor en proceso
  Dado el servidor en proceso con un Job del "Portátil" y un fichero ya en el servidor
  Cuando el cliente abre la Ejecución, envía un lote con ese fichero, cierra el plan y la completa
  Entonces la clasificación es unchanged, el cierre devuelve Uploading y el informe completed

Escenario: Jobs sin cambios
  Dado la ETag de la respuesta anterior
  Cuando el cliente vuelve a pedir los Jobs con ella
  Entonces recibe NotModified sin cuerpo

Escenario: cierre con 507
  Dado una cuota del usuario menor que el plan
  Cuando el cliente cierra el plan
  Entonces recibe QuotaExceeded con missingBytes por ámbito

Escenario: error, Ejecución de otro Dispositivo
  Dado el runId de una Ejecución del "Móvil"
  Cuando el cliente del "Portátil" la pide
  Entonces lanza ProtocolException con status 404 y code run_not_found

Escenario: permiso denegado en la restauración
  Dado una Versión del "Móvil"
  Cuando el cliente del "Portátil" abre su contenido
  Entonces lanza ProtocolException con status 404 y code version_not_found

Escenario: el contenido de la restauración usa su propio cubo
  Dado el límite restoreRequestsPerMinute del servidor y un cliente con RateBudgetFraction
  Cuando el agente descarga 100 contenidos seguidos y lista a la vez
  Entonces las descargas gastan solo el cubo de contenido, los listados el de /api/backup/* y todas las peticiones llevan DeviceCloud-Protocol: 1

Escenario: contenido reanudado
  Dado una descarga cortada en el byte 1000
  Cuando el cliente reanuda con offset 1000
  Entonces pide Range bytes=1000- y comprueba que el ETag es el mismo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Serialización (*camelCase*, enumeraciones *snake_case*), resultados del cierre, paginación |
| Integración | Contra el servidor en proceso (`WebApplicationFactory` + PostgreSQL + FileSystem) con Sesiones `Device` reales |

## Notas de diseño
- Este cliente puede sustituir al agente simulado de 0131 en sus tests (no es obligatorio).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
