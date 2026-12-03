---
id: 0434
titulo: Limitar las tools del export y la parte de E10 de configure_replication a los Destinos LocalDisk
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0040, ADR-0044, ADR-0024, ADR-0025]
depende_de: [0384, 0385, 0412]
estado: pendiente
---

## Contexto
Con E11, `ReplicationTarget` tiene dos tipos. Las superficies de E10 se diseñaron para discos y no deben gestionar Destinos S3 (credenciales, kit, relevo), que tienen las suyas. Corrección de la revisión del PR #23. Las rutas REST de E10 ya las filtra 0412; aquí van las de MCP y aprobaciones. Ver [replication-s3.md §1](../../docs/modules/replication-s3.md#1-responsabilidad-y-límites) y [mcp.md §15.2](../../docs/modules/mcp.md#152-tools-nuevas).

## Alcance
- Tools `list_export_targets`, `list_export_candidates` y `run_export`: solo `LocalDisk`; un `targetId` S3 → `target_not_found`; los listados no lo incluyen.
- `configure_replication` con `register`, `update` o `unregister`: `PrepareAsync` rechaza un `targetId` S3 con `target_not_found` y no crea solicitud.
- `list_export_runs` y `get_export_run` aceptan Ejecuciones de los dos tipos, cada una con su regla de visibilidad.
- Filas de estas tools en la matriz de permisos de 0444.

## Fuera de alcance
- Las rutas REST (0412). Las tools nuevas de la réplica (0435) y `configure_replication` para vínculos (0436).

## Criterios de aceptación
```gherkin
Escenario: tool de E10 con un Destino S3
  Cuando un Token de IA del superadmin llama a run_export con un targetId S3
  Entonces target_not_found y no se crea ninguna Ejecución

Escenario: listado filtrado
  Cuando la IA llama a list_export_targets
  Entonces solo aparecen Destinos LocalDisk

Escenario: configure_replication de E10 con un Destino S3
  Cuando la IA pide configure_replication update sobre un targetId S3
  Entonces target_not_found y no se crea solicitud

Escenario: permiso denegado
  Dado un Token de IA de un usuario user
  Cuando llama a run_export con un targetId S3
  Entonces target_not_found, sin revelar que existe

Escenario: informe de una Ejecución de réplica
  Dado una Ejecución de réplica de un vínculo visible para la credencial
  Cuando la IA llama a get_export_run
  Entonces recibe su informe
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Filtro por tipo en tools y operación aprobable |
| Contrato MCP | Respuestas de las tools con Destinos de los dos tipos |

## Notas de diseño
- El `404` sigue la regla de E5: no se revela si existe un Destino de otro tipo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
