---
id: 0370
titulo: Restaurar la base de datos de un servidor nuevo con el comando restore-from-export
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0019, ADR-0004]
depende_de: [0365]
estado: pendiente
---

## Contexto
Decisión del usuario: E10 especifica y prueba la reconstrucción de un servidor desde un export completo con volcado. Ver [replication.md §8.1](../../docs/modules/replication.md#81-comando), pasos 1–3.

## Alcance
- Subcomando del Host `restore-from-export <ruta> [--dry-run] [--json]` (sin levantar la API, como `identity recover`).
- Comprobaciones: estructura, marcador, `manifestFormat`, Ejecución del volcado confirmada, SHA-256 del volcado, base de datos vacía y almacén de Blobs vacío (`restore_target_not_empty`), versión de la aplicación del volcado ≤ la actual (`export_from_newer_version`), PostgreSQL y `pg_restore` ≥ los del volcado (`restore_postgres_too_old`).
- `pg_restore --single-transaction --exit-on-error --no-owner --no-privileges` (`IDatabaseRestorer`) y migraciones pendientes.
- `--dry-run`: solo comprobaciones y recuento de Blobs encontrados y que faltan.

## Fuera de alcance
- Blobs y reconciliación (0371), reinicio (0372).

## Criterios de aceptación
```gherkin
Escenario: restauración en un servidor vacío
  Dado un export completo con volcado y un despliegue nuevo vacío de la misma versión
  Cuando se ejecuta restore-from-export
  Entonces la base de datos tiene los usuarios, Espacios, Nodos, ACL, Jobs y ajustes del volcado

Escenario: permiso denegado, servidor en uso
  Dado un servidor con datos
  Cuando se ejecuta el comando
  Entonces falla con restore_target_not_empty sin tocar nada

Escenario: volcado de una versión posterior
  Dado un volcado de la versión 1.4 y una aplicación 1.3
  Entonces falla con export_from_newer_version antes de restaurar

Escenario: error, volcado alterado
  Dado un volcado cuyo SHA-256 no coincide con dump-info.json
  Entonces falla con dump_checksum_mismatch

Escenario: aplicación más nueva
  Dado un volcado de la 1.2 y una aplicación 1.3
  Cuando se restaura
  Entonces se aplican las migraciones de la 1.3
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Restauración con PostgreSQL de Testcontainers, cada comprobación, `--dry-run` |

## Notas de diseño
- El comando lo ejecuta el operador del host; se audita al final (0372).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
