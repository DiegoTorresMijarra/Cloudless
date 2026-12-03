---
id: 0419
titulo: Subir el volcado cifrado y coherente en los vínculos de servidor completo
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0043, ADR-0044]
depende_de: [0363, 0406, 0417]
estado: pendiente
---

## Contexto
Decisión del usuario: con alcance servidor completo, la réplica incluye el volcado sin secretos de ADR-0042, cifrado. Coherencia con los Blobs: la instantánea de E10. Ver [replication-s3.md §10](../../docs/modules/replication-s3.md#10-ejecución-de-réplica), pasos 3 y 7.

## Alcance
- Con `IncludeDbDump`, `pg_dump --snapshot` (0363) en la transacción del inventario, con el catálogo de exclusiones de E11 (0406); su salida se **cifra a un temporal del staging** (`<staging>/replica-dump/<runId>.part`), contado en el espacio del staging y comprobado contra su margen libre antes de empezar (`staging_full` si no cabe); suma SHA-256 del volcado en claro. La transacción de la instantánea no espera al proveedor (revisión del PR #23).
- La subida de `d/<runId>` desde el temporal va **después** y desacoplada de `pg_dump`, cuando se han intentado subir todos los Blobs del inventario; `missingBlobs` como en E10; `dumpInfo` (versiones, migraciones, exclusiones) dentro de la confirmación cifrada.
- `ReplicaDumpBlob` reescrito en la confirmación; el volcado anterior pasa a la papelera remota. El temporal se borra al confirmar o al terminar la Ejecución sin confirmar, y una pasada de limpieza borra los temporales huérfanos tras una caída.
- Sin confirmación, la subida multiparte del volcado se aborta (no se reanuda: solo los Blobs se reanudan) y el anterior sigue siendo el bueno (`dumpStaleSince` en el panel de salud).
- `DumpMaxDuration`, `dump_tool_too_old` y `dump_timeout` de E10.

## Fuera de alcance
- Restaurar desde este volcado (0430).

## Criterios de aceptación
```gherkin
Escenario: volcado coherente
  Dado un vínculo de servidor completo con volcado y escrituras concurrentes durante la Ejecución
  Cuando se confirma
  Entonces todos los Blobs que referencia el volcado están Live en el Destino o en missingBlobs

Escenario: temporal en el staging
  Cuando se sube un volcado de 2 GiB
  Entonces el único temporal está en el staging, cifrado, cuenta en su uso y se borra al confirmar

Escenario: staging sin espacio
  Dado un staging con menos libre que el margen más el tamaño estimado del volcado
  Cuando arranca la Ejecución con volcado
  Entonces termina Failed(staging_full) sin empezar pg_dump

Escenario: proveedor lento
  Dado un proveedor que sube a 1 MiB/s
  Cuando se hace el volcado
  Entonces pg_dump termina y cierra la transacción de la instantánea sin esperar a la subida

Escenario: Ejecución sin confirmar
  Dado una Ejecución interrumpida antes de confirmar
  Cuando se consulta el Destino
  Entonces el volcado bueno es el anterior y su subida multiparte se ha abortado

Escenario: secretos
  Cuando se descarga y descifra el volcado
  Entonces las tablas excluidas, incluida ReplicationTargetSecret, están vacías
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | PostgreSQL y el motor S3 local; coherencia con escrituras concurrentes; temporal en el staging y su limpieza |

## Notas de diseño
- El volcado nunca va por MCP: el servidor completo no es visible para una IA.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
