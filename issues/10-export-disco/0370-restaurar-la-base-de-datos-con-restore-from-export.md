---
id: 0370
titulo: Restaurar la base de datos de un servidor nuevo con el comando reanudable restore-from-export
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0019, ADR-0004]
depende_de: [0365]
estado: pendiente
---

## Contexto
Decisión del usuario: E10 especifica y prueba la reconstrucción de un servidor desde un export completo con volcado. El comando tiene que poder repetirse si se corta. Ver [replication.md §8.1](../../docs/modules/replication.md#81-comando), pasos 1–3.

## Alcance
- Subcomando del Host `restore-from-export <ruta> [--dry-run] [--json] [--new-instance-id]` (sin levantar la API, como `identity recover`).
- **Progreso**: `restore-progress.json` junto a los datos del servidor (escrito de forma atómica) y, desde el paso 2, la tabla `RestoreProgress`, con el `runId` del volcado y el último paso terminado. Sin progreso, o con progreso de otro volcado → comprobación de destino vacío; con progreso del mismo volcado → se salta esa comprobación y se sigue desde el paso siguiente. Terminado → `completed` y una segunda ejecución no hace nada.
- Comprobaciones: estructura, marcador, `manifestFormat`, Ejecución del volcado confirmada, SHA-256 del volcado (`dump_checksum_mismatch`), base de datos y almacén de Blobs vacíos (`restore_target_not_empty`), versión de la aplicación del volcado ≤ la actual (`export_from_newer_version`), PostgreSQL y `pg_restore` ≥ los del volcado (`restore_postgres_too_old`).
- `pg_restore --single-transaction --exit-on-error --no-owner --no-privileges` (`IDatabaseRestorer`) y migraciones pendientes.
- `--dry-run`: solo comprobaciones y recuento de Blobs encontrados y que faltan (incluidos los `missingBlobs` del volcado).
- `--new-instance-id`: lo aplica el paso de Replication (0398).

## Fuera de alcance
- Blobs y reconciliación (0371), pasos de reinicio (0372, 0398).

## Criterios de aceptación
```gherkin
Escenario: restauración en un servidor vacío
  Dado un export completo con volcado y un despliegue nuevo vacío de la misma versión
  Cuando se ejecuta restore-from-export
  Entonces la base de datos tiene los usuarios, Espacios, Nodos, ACL, Jobs y ajustes del volcado, sin credenciales de usuario

Escenario: reanudar tras un corte
  Dado un comando cortado después de pg_restore
  Cuando se ejecuta otra vez con el mismo disco
  Entonces no exige el destino vacío y sigue desde las migraciones

Escenario: permiso denegado, servidor en uso
  Dado un servidor con datos y sin progreso de restauración
  Cuando se ejecuta el comando
  Entonces falla con restore_target_not_empty sin tocar nada

Escenario: progreso de otro volcado
  Dado un progreso guardado de otro volcado
  Cuando se ejecuta con un disco distinto
  Entonces aplica la comprobación de destino vacío y falla con restore_target_not_empty

Escenario: volcado de una versión posterior
  Dado un volcado de la versión 1.4 y una aplicación 1.3
  Entonces falla con export_from_newer_version antes de restaurar

Escenario: error, volcado alterado
  Dado un volcado cuyo SHA-256 no coincide con dump-info.json
  Entonces falla con dump_checksum_mismatch
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Restauración con PostgreSQL de Testcontainers, cada comprobación, `--dry-run`, corte y reanudación en cada paso |

## Notas de diseño
- El comando lo ejecuta el operador del host; se audita al final (0398).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
