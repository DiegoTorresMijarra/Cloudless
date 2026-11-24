---
id: 0118
titulo: Registrar el resultado de las subidas en la Ejecución y replanificar tras hash_mismatch
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0012, ADR-0013]
depende_de: [0114, 0117]
estado: pendiente
---

## Contexto
Decisión del usuario: tras un `hash_mismatch`, el agente vuelve a calcular el hash y manda la entrada en un manifiesto nuevo; tras 3 fallos de la misma entrada en la Ejecución, se omite como «fichero que cambia» y se reintenta en la siguiente Ejecución. Como el plan ya está cerrado, ese manifiesto nuevo es un `replan` de la entrada (decisión local). Backup se entera del resultado de cada subida por los eventos de Ingest. Ver [backup.md §6.7](../../docs/modules/backup.md#67-subidas) y [§6.8](../../docs/modules/backup.md#68-reintento-tras-hash_mismatch).

## Alcance
- Manejadores idempotentes `HandleUploadCommitted` y `HandleUploadFailed`: estado de la entrada (`Committed`, `HashMismatch`, `Failed(código)`), `VersionId`, contadores vivos de `Stats` y `LastActivityAt`. Un evento de una Ejecución ya terminada solo suma `lateCommits` (backup.md §6.13, C6).
- `ReplanEntry` y `POST /api/backup/runs/{id}/replans {entryId, size, mtime, sha256}` en `Uploading`: solo para entradas en `HashMismatch` (si Backup no recibió el evento, consulta `IIngestQueries.GetAsync`); incrementa `Attempts` y compara **después** con `Attempts >= HashMismatchMaxAttempts` (3, es decir, al tercer fallo) → `Skipped(file_changing)` y aviso en el informe; si no, reclasificación (`unchanged`, `link` creado en la misma petición con la reserva, o `upload` con una concesión nueva en `Ready`, `GrantKey` = entrada + intento).
- Idempotente con el mismo cuerpo; la parte reservada no cambia (el exceso de un tamaño mayor se comprueba al confirmar).

## Fuera de alcance
- Cerrar la Ejecución con su informe (0119).

## Criterios de aceptación
```gherkin
Escenario: el resultado de la subida llega a la entrada
  Dado una Ejecución en Uploading con la entrada "c.jpg" en upload
  Cuando Ingest publica UploadCommitted con result created para su uploadId
  Entonces la entrada queda Committed con su versionId y Stats.uploaded suma 1; si el evento se entrega dos veces, solo suma una

Escenario: replan tras hash_mismatch
  Dado la entrada "c.jpg" en HashMismatch con Attempts 1
  Cuando el agente llama a POST /api/backup/runs/{id}/replans con el hash recalculado H5
  Entonces responde 200 con upload y un uploadId nuevo en Ready, y Attempts es 2

Escenario: el fichero cambia demasiadas veces
  Dado la entrada "c.jpg" en HashMismatch con Attempts 3
  Cuando el agente hace replan
  Entonces responde 200 con skipped y code file_changing, y la entrada queda Skipped con un aviso en el informe

Escenario: el límite se aplica al tercer fallo, no al cuarto
  Dado una entrada con Attempts = 2 en HashMismatch
  Cuando llega el tercer replan
  Entonces Attempts pasa a 3, la entrada queda Skipped(file_changing) y la respuesta lo dice; con Attempts = 1 → 2 sigue reclasificándose

Escenario: replan repetido
  Dado un replan aceptado
  Cuando el agente lo repite con el mismo cuerpo
  Entonces recibe la misma respuesta y Attempts no cambia

Escenario: evento perdido
  Dado una subida en HashMismatch en Ingest cuyo UploadFailed no llegó a Backup
  Cuando el agente hace replan de esa entrada
  Entonces Backup consulta Ingest y acepta el replan

Escenario: error, la entrada no está en hash_mismatch
  Dado la entrada "a.jpg" Committed
  Cuando el agente hace replan
  Entonces responde 409 entry_not_replannable

Escenario: permiso denegado, entrada de la Ejecución de otro Dispositivo
  Dado una Ejecución del "PC" de "lucia"
  Cuando el "Móvil" hace replan de una de sus entradas
  Entonces responde 404 run_not_found y se audita backup.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejadores (idempotencia, Ejecución terminada) y `ReplanEntry` con fakes |
| Integración | PostgreSQL + Ingest real: tres `460` seguidos con el cliente tus de pruebas y omisión; evento perdido |

## Notas de diseño
- `replan` es el «manifiesto nuevo» de la decisión del usuario adaptado al plan cerrado (decisión local, backup.md §6.8).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
