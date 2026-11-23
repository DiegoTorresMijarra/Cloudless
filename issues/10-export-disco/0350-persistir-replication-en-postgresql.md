---
id: 0350
titulo: Persistir Replication en PostgreSQL y fijar sus reglas de arquitectura
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0006, ADR-0040]
depende_de: [0349]
estado: pendiente
---

## Contexto
Esquema `replication` con las tablas de [replication.md §2.1](../../docs/modules/replication.md#21-tablas).

## Alcance
- Migraciones propias de `ReplicationInstance` (con `InstanceId` generado en la primera migración), `ReplicationTarget`, `ReplicationBinding`, `ExportRun`, `ExportRunItem`, `ExportRunIssue`, `ServerDiskCandidate`, `DeviceExportVolume` y `ReplicationMaintenanceRun`.
- Índice único parcial de una Ejecución activa por Destino; unicidad de nombre por ubicación y de identidad de disco; concurrencia optimista con `Version`.
- `IReplicationRepository` e `IReplicationUnitOfWork` con reintentos ante `40001`/`40P01`.
- Inserción del inventario por lotes y lectura por páginas con *keyset* por `Seq`.
- Tests de arquitectura del módulo: `Replication.Application` solo referencia `Contracts` de otros módulos; solo Notifications, el Host y los adaptadores de entrada referencian `Replication.Contracts`.

## Fuera de alcance
- Exclusiones del volcado (0359).

## Criterios de aceptación
```gherkin
Escenario: una Ejecución activa por Destino
  Dado un Destino con una Ejecución Running
  Cuando otra transacción inserta otra Ejecución Preparing para el mismo Destino
  Entonces falla por el índice único y el repositorio lo traduce a export_run_active

Escenario: edición concurrente
  Dados dos usuarios que leen el Destino en la versión 3
  Cuando ambos guardan cambios
  Entonces el segundo recibe precondition_failed

Escenario: permiso denegado, dependencia prohibida
  Dado un proyecto de otro módulo que referencia Replication.Application
  Cuando corren los tests de arquitectura
  Entonces fallan

Escenario: inventario grande
  Dados 200 000 elementos de inventario
  Cuando se insertan y se leen por páginas de 1000
  Entonces se leen todos una vez, en orden de Seq, sin huecos

Escenario: error, nombre repetido
  Dado un Destino del servidor "Disco azul"
  Cuando se crea otro del servidor con el nombre "disco AZUL"
  Entonces falla con target_name_taken
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Migraciones, índices y concurrencia con PostgreSQL de Testcontainers |
| Arquitectura | Reglas de referencias del módulo |

## Notas de diseño
- `ExportRunItem` puede crecer mucho: índices solo por `(RunId, Seq)` y `(RunId, VersionId)`; se purga a los 7 días (0369).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
