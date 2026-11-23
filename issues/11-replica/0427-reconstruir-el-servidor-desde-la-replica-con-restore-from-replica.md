---
id: 0427
titulo: Reconstruir el servidor desde la réplica con restore-from-replica y el kit
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0043, ADR-0038]
depende_de: [0371, 0398, 0417, 0423]
estado: pendiente
---

## Contexto
Decisión del usuario: DR completo desde la nube, reutilizando y ampliando el comando de reconstrucción de E10, con el kit de recuperación. Ver [replication.md §18.16](../../docs/modules/replication.md#1816-restauración) y [ADR-0045](../../docs/adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md).

## Alcance
- `IRestoreSource` con dos implementaciones (disco de E10 y réplica); `restore-from-export` pasa a usarla sin cambiar su comportamiento.
- Comando `devicecloud-server restore-from-replica` con las opciones de §18.16; credenciales por variables de entorno; kit por `--kit-file` o `--kit-stdin` (nunca por argumento); `--dry-run`, `--json`, `--commit`, `--new-instance-id`.
- Comprobaciones: política de destinos salientes con la lista permitida de la configuración; marcador; kit (`kit_mismatch`); confirmación con volcado; descarga descifrada a `restore-dump.part` y suma; las comprobaciones de E10.
- Pasos de E10 con Blobs desde la réplica (por nombre HMAC, descifrados, comprobados, `ImportBlobAsync`, 4 en paralelo, reanudable) y `missingBlobs`.
- Progreso con `SourceKind = Replica` y descriptor sin secretos; la clave solo en memoria del proceso y borrada al terminar.
- Auditoría `replication.restore.completed` con `source = replica`.

## Fuera de alcance
- E2E y guía (0428).

## Criterios de aceptación
```gherkin
Escenario: reconstrucción
  Dado una réplica con un vínculo de servidor completo y volcado confirmado
  Cuando se ejecuta restore-from-replica en un servidor vacío con el kit
  Entonces la base de datos y los Blobs se restauran y el informe cuenta los que faltan

Escenario: kit equivocado
  Cuando se ejecuta con el kit de otra réplica
  Entonces termina con kit_mismatch antes de descargar el volcado

Escenario: kit por argumento
  Cuando se intenta pasar la clave como argumento
  Entonces el comando no tiene esa opción y lo explica

Escenario: cortado y reanudado
  Dado una reconstrucción cortada tras importar la mitad de los Blobs
  Cuando se vuelve a ejecutar
  Entonces sigue desde el último paso sin exigir el destino vacío

Escenario: servidor no vacío
  Dado una base de datos con esquemas de la aplicación y sin progreso
  Cuando se ejecuta
  Entonces termina con restore_target_not_empty sin escribir nada

Escenario: Destinos tras reconstruir
  Cuando termina
  Entonces todos los Destinos están Disabled(server_restored) y los S3 piden reconectar
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Comando contra el motor S3 local y PostgreSQL de Testcontainers; reanudación; `--dry-run` |

## Notas de diseño
- El volcado descifrado en disco es la única copia temporal: `pg_restore` necesita el fichero.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
