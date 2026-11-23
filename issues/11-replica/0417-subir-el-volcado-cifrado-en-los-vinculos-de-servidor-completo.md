---
id: 0417
titulo: Subir el volcado cifrado y coherente en los vínculos de servidor completo
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0043, ADR-0044]
depende_de: [0363, 0415]
estado: pendiente
---

## Contexto
Decisión del usuario: con alcance servidor completo, la réplica incluye el volcado sin secretos de ADR-0042, cifrado. Coherencia con los Blobs: la instantánea de E10. Ver [replication.md §18.10](../../docs/modules/replication.md#1810-ejecución-de-réplica), pasos 3 y 7.

## Alcance
- Con `IncludeDbDump`, `pg_dump --snapshot` (0363) en la transacción del inventario; su salida se cifra (tipo `dump`) y se sube en flujo a `d/<runId>` en multiparte, sin fichero temporal en el servidor; suma SHA-256 del volcado en claro.
- La subida del volcado se completa cuando se han intentado subir todos los Blobs del inventario; `missingBlobs` como en E10; `dumpInfo` (versiones, migraciones, exclusiones) dentro de la confirmación cifrada.
- `ReplicaDumpBlob` reescrito en la confirmación; el volcado anterior pasa a la papelera remota.
- Sin confirmación, la subida multiparte del volcado se aborta y el anterior sigue siendo el bueno (`dumpStaleSince` en el panel de salud).
- `DumpMaxDuration`, `dump_tool_too_old` y `dump_timeout` de E10.

## Fuera de alcance
- Restaurar desde este volcado (0427).

## Criterios de aceptación
```gherkin
Escenario: volcado coherente
  Dado un vínculo de servidor completo con volcado y escrituras concurrentes durante la Ejecución
  Cuando se confirma
  Entonces todos los Blobs que referencia el volcado están Live en el Destino o en missingBlobs

Escenario: sin temporales
  Cuando se sube un volcado de 2 GiB
  Entonces no se crea ningún fichero en el disco del servidor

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
| Integración | PostgreSQL y el motor S3 local; coherencia con escrituras concurrentes; ausencia de temporales |

## Notas de diseño
- El volcado nunca va por MCP: el servidor completo no es visible para una IA.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
