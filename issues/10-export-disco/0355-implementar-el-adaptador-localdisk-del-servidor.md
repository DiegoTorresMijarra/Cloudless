---
id: 0355
titulo: Implementar el adaptador LocalDisk del servidor con la suite de contrato
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0040, ADR-0019, ADR-0017]
depende_de: [0351, 0354]
estado: pendiente
---

## Contexto
`DeviceCloud.Adapters.Replication.LocalDisk` existe vacío. Implementa `IReplicationTarget` sobre la biblioteca de formato. Ver [replication.md §4](../../docs/modules/replication.md#4-adaptadores-previstos).

## Alcance
- `LocalDiskTarget : IReplicationTarget` (capacidades: árbol legible, CAS, volcado y papelera; sin cifrado) y su `IReplicaSession` sobre `LocalDiskSession`.
- `IExportFileSystem` para Linux con `openat`/`O_NOFOLLOW|O_DIRECTORY`, `renameat` y `fsync` por `LibraryImport`.
- `ProbeAsync`: conectado, marcador, espacio libre (`statvfs`), perfil de nombres.
- `BeginDbDumpAsync` escribe a `.devicecloud/tmp/dump-<runId>.part` y `CommitAsync` lo coloca en `db-dump/` con `dump-info.json`, de forma atómica, solo si se confirma.
- `VerifyAsync` por muestreo y completo, con `posix_fadvise(DONTNEED)` antes de releer.
- La suite `ReplicationTargetContract` en verde sobre un directorio temporal.

## Fuera de alcance
- Detección de discos (0360).

## Criterios de aceptación
```gherkin
Escenario: la suite de contrato pasa
  Dado el adaptador sobre un directorio temporal
  Cuando corre ReplicationTargetContract
  Entonces pasa entera

Escenario: volcado no confirmado
  Dado un volcado anterior confirmado en db-dump/
  Cuando una sesión escribe un volcado nuevo y se cierra sin CommitAsync
  Entonces db-dump/ conserva el anterior y el temporal se borra en la siguiente sesión

Escenario: verificación detecta corrupción
  Dado un fichero del árbol modificado a mano tras escribirlo
  Cuando VerifyAsync lo comprueba
  Entonces informa verify_mismatch y lo marca corrupt en el manifiesto

Escenario: permiso denegado, carpeta de solo lectura
  Dado un disco montado en solo lectura
  Cuando se abre la sesión
  Entonces devuelve un error read_only sin crear nada

Escenario: error, disco desaparecido
  Cuando la carpeta del disco deja de existir durante la sesión
  Entonces las operaciones fallan con DiskDisconnected
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | `ReplicationTargetContract` sobre un directorio y sobre un `tmpfs` (en Linux) |
| Integración | Volcado no confirmado, verificación, solo lectura |

## Notas de diseño
- Solo Linux: el servidor corre en el contenedor.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
