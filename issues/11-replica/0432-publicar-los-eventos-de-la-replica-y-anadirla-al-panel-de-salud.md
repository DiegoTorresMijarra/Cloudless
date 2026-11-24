---
id: 0432
titulo: Publicar los eventos de la réplica, ampliar las consultas y añadirla al panel de salud
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0020, ADR-0025]
depende_de: [0386, 0388, 0420, 0422]
estado: pendiente
---

## Contexto
Decisión del usuario: los errores de la réplica van al panel de salud y a Notifications. Ver [replication.md §18.20](../../docs/modules/replication.md#1820-eventos-auditoría-avisos-y-panel-de-salud).

## Alcance
- Eventos `ReplicaRunFinished`, `ReplicaOverdue`, `ReplicaCredentialsRejected`, `ReplicaBlobsReleased`, `ReplicaTargetDisabled` (`secrets_unreadable`, `remote_taken_over`), `ReplicaProviderBehind` y `ReplicaTargetRetired`, tras el commit.
- `IReplicationQueries` amplía con `ListFailedReplicaRunsAsync`, `ListOverdueReplicaBindingsAsync`, `ListCredentialsRejectedTargetsAsync`, `ListDisabledReplicaTargetsAsync` y `ListProviderBehindTargetsAsync` (para la reconciliación de Notifications).
- `GET /api/admin/health/replication` añade `replicas` con el formato de §18.20 (modo de acceso, Object Lock con su fin de retención, proveedor por detrás) y `gcHolds` (modo seguro del GC, de 0420), sin rutas ni nombres de ficheros; solo superadmin en Sesión `Pwa`.

## Fuera de alcance
- Avisos (0433), pantalla (0442).

## Criterios de aceptación
```gherkin
Escenario: Ejecución fallida
  Dado una Ejecución de réplica que termina Failed(container_not_found)
  Cuando se confirma su estado
  Entonces se publica ReplicaRunFinished con ese motivo tras el commit

Escenario: eventos de aviso y de cierre
  Dado un Destino S3 con un vínculo atrasado, credenciales rechazadas, objetos liberados por el tope, secretos ilegibles, un proveedor por detrás y luego dado de baja
  Cuando se confirma cada hecho
  Entonces se publican ReplicaOverdue, ReplicaCredentialsRejected, ReplicaBlobsReleased, ReplicaTargetDisabled (secrets_unreadable), ReplicaProviderBehind y ReplicaTargetRetired, cada uno una vez y solo tras el commit

Escenario: eventos perdidos
  Dado un evento perdido por una caída entre el commit y la publicación
  Cuando Notifications reconcilia con las consultas de IReplicationQueries
  Entonces encuentra el hecho y crea el aviso sin duplicarlo

Escenario: panel de salud
  Dado un Destino con credenciales rechazadas, 3 retenciones y un vínculo atrasado
  Cuando el superadmin consulta el panel
  Entonces replicas muestra credentialsRejectedSince, holds.count = 3 y el vínculo con overdueSince

Escenario: GC en modo seguro
  Dado el GC con tres pasadas seguidas sin poder consultar las retenciones
  Cuando el superadmin consulta el panel
  Entonces gcHolds.status es safe_mode con failingPasses = 3

Escenario: permiso denegado
  Dado un admin
  Cuando consulta el panel de salud de la réplica
  Entonces 403 superadmin_required

Escenario: sin rutas
  Cuando se consulta el panel
  Entonces ninguna respuesta contiene rutas de ficheros, endpoints completos, prefijos ni credenciales
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Eventos tras el commit, consultas y API con PostgreSQL |

## Notas de diseño
- El host del proveedor sí se muestra (lo configuró un superadmin); el prefijo no.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
