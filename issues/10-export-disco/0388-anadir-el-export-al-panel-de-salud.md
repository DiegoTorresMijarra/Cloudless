---
id: 0388
titulo: Añadir los errores del export al panel de salud del superadmin
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0025, ADR-0019]
depende_de: [0150, 0386]
estado: pendiente
---

## Contexto
El panel de salud de E5 deja a E10 añadir sus errores ([backup.md §14.2](../../docs/modules/backup.md#142-panel-de-salud-backups)). Ver [replication.md §12.3](../../docs/modules/replication.md#123-panel-de-salud).

## Alcance
- `GET /api/admin/health/replication` con `GetReplicationHealth`: Destinos de la instancia (servidor y PCs de todos) con estado, conexión, marcador, última Ejecución, atraso, disco casi lleno, espacio libre, `hasFsUuid` y `dumpStaleSince` (volcado del disco más viejo que el último export, 0365); recuentos; compatibilidad de `pg_dump`.
- Sin rutas ni nombres de ficheros; sin auditoría de la lectura.

## Fuera de alcance
- Pantalla (0391).

## Criterios de aceptación
```gherkin
Escenario: panel
  Dado un Destino del servidor con la última Ejecución Failed(disk_full) y uno de un PC atrasado
  Cuando el superadmin pide el panel
  Entonces ve los dos con su motivo y failing = 1, overdue = 1

Escenario: volcado viejo
  Dado un Destino con volcado cuya última Ejecución acabó Failed(disk_full)
  Entonces el panel muestra su dumpStaleSince

Escenario: compatibilidad de pg_dump
  Dado pg_dump 16 y PostgreSQL 17
  Entonces dumpTool.compatible = false

Escenario: permiso denegado, admin
  Cuando "marta" (admin) pide el panel
  Entonces 403 superadmin_required

Escenario: permiso denegado, Token del superadmin
  Cuando lo pide un Token del superadmin
  Entonces 403 interactive_session_required

Escenario: error, sin rutas
  Dada una Ejecución con incidencias con ruta
  Entonces el panel no contiene ninguna ruta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Respuesta y permisos con PostgreSQL |

## Notas de diseño
- Fachada propia de Replication; la PWA compone el panel (sin módulo de salud).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
