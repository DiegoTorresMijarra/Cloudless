---
id: 0430
titulo: Reconstruir el servidor desde la réplica con restore-from-replica y el kit
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0043, ADR-0038]
depende_de: [0371, 0398, 0419, 0426]
estado: pendiente
---

## Contexto
Decisión del usuario: DR completo desde la nube, reutilizando y ampliando el comando de reconstrucción de E10, con el kit de recuperación. Ver [replication.md §18.16](../../docs/modules/replication.md#1816-restauración) y [ADR-0045](../../docs/adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md).

## Alcance
- `IRestoreSource` con dos implementaciones (disco de E10 y réplica); `restore-from-export` pasa a usarla sin cambiar su comportamiento.
- Comando `devicecloud-server restore-from-replica` con las opciones de §18.16; credenciales por variables de entorno; kit por `--kit-file` o `--kit-stdin` (nunca por argumento); `--dry-run`, `--json`, `--commit`, `--new-instance-id`.
- Comprobaciones: política de destinos salientes con la lista permitida de la configuración; marcador; kit (`kit_mismatch`); última confirmación con volcado **de un registro aceptado** (regla de 0417); descarga descifrada a `restore-dump.part` y suma; las comprobaciones de E10.
- **Réplica activa** (U5): si hay confirmaciones aceptadas posteriores a la elegida (otro servidor sigue escribiendo), el comando lo avisa con su fecha; con `--dry-run`, en el informe.
- Pasos de E10 con Blobs desde la réplica (por nombre HMAC, descifrados, comprobados, `ImportBlobAsync`, 4 en paralelo, reanudable) y `missingBlobs`; con versionado, si un objeto falta o no descifra, la última versión que descifra y da el hash (`ListObjectVersions` y lectura por versión, U2).
- **No escribe nada** en el proveedor (sirve como simulacro).
- Progreso con `SourceKind = Replica` y descriptor sin secretos; la clave solo en memoria del proceso y borrada al terminar; la salida `--json` y los logs nunca llevan el kit ni las credenciales.
- Auditoría `replication.restore.completed` con `source = replica`.

## Fuera de alcance
- E2E y guía (0431).

## Criterios de aceptación
```gherkin
Escenario: reconstrucción
  Dado una réplica con un vínculo de servidor completo y volcado confirmado
  Cuando se ejecuta restore-from-replica en un servidor vacío con el kit
  Entonces la base de datos y los Blobs se restauran y el informe cuenta los que faltan

Escenario: otro servidor sigue escribiendo
  Dado una réplica con confirmaciones posteriores al último volcado
  Cuando se ejecuta con --dry-run
  Entonces el informe avisa de la réplica activa con la fecha de la última confirmación y no escribe nada en el proveedor

Escenario: objeto corrupto con versionado
  Dado un Blob del volcado cuya versión actual en el proveedor está corrupta y la anterior es buena
  Cuando se reconstruye
  Entonces se importa la versión anterior y el informe lo anota

Escenario: sin secretos en la salida
  Cuando se ejecuta con --json y --kit-stdin
  Entonces la salida y los logs no contienen la clave ni las credenciales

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
