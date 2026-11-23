---
id: 0351
titulo: Definir el puerto IReplicationTarget con sesión por Ejecución y su suite de contrato
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0040, ADR-0015, ADR-0017]
depende_de: [0001, 0349]
estado: pendiente
---

## Contexto
[ADR-0040](../../docs/adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md) fija el puerto mínimo que sirve a `LocalDisk` y al S3 de E11. Ver [replication.md §3.1](../../docs/modules/replication.md#31-puerto-de-destinos).

## Alcance
- `IReplicationTarget`, `IReplicaSession`, `TargetCapabilities`, resultados y DTOs en `Replication.Application`.
- Adaptador **en memoria** de referencia (tests).
- Suite abstracta `ReplicationTargetContract` en `tests/Contracts`: idempotencia de cada escritura, escritura interrumpida que no deja nada visible, sesión exclusiva (`Locked`), papelera y purga que respeta los hashes protegidos, verificación que detecta un fichero alterado, reapertura tras una caída, capacidades no admitidas, `MarkerMismatch` y `UnsupportedFormat`.

## Fuera de alcance
- `LocalDisk` (0355), S3 (E11).

## Criterios de aceptación
```gherkin
Escenario: escritura idempotente
  Dada una sesión abierta
  Cuando se escribe dos veces el mismo fichero del árbol con el mismo contenido
  Entonces la segunda no cambia nada y devuelve Unchanged

Escenario: sesión exclusiva
  Dada una sesión abierta sobre un Destino
  Cuando se abre otra sobre el mismo Destino
  Entonces devuelve Locked con quién la tiene

Escenario: purga con hashes protegidos
  Dados dos elementos en la papelera de hace 40 días, uno cuyo hash está protegido
  Cuando se purga lo anterior a 30 días con ese hash protegido
  Entonces solo se purga el otro

Escenario: error, corte a mitad de una escritura
  Cuando el flujo de contenido falla a mitad
  Entonces nada nuevo es visible en el árbol ni en el estado de réplica

Escenario: permiso denegado, capacidad no admitida
  Dado un adaptador sin DbDump
  Cuando se pide BeginDbDumpAsync
  Entonces lanza NotSupportedException
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | La suite contra el adaptador en memoria (y después contra `LocalDisk`, 0355, y el agente, 0380) |

## Notas de diseño
- Las operaciones de ADR-0015 (`PutBlob`, `Has`, `PutManifest`, borrar) siguen existiendo dentro de la sesión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
