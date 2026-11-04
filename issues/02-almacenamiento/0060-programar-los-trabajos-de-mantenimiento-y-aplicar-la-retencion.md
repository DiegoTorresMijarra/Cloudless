---
id: 0060
titulo: Programar los trabajos de mantenimiento de Storage y aplicar la retención de Versiones
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0021, ADR-0002, ADR-0006]
depende_de: [0051, 0054, 0056, 0059]
estado: pendiente
---

## Contexto
La retención, la purga de la papelera, el GC, el recálculo de uso y la reconciliación son trabajos del servidor (arquitectura §5.3) que viven en el adaptador de entrada `DeviceCloud.Jobs`. Este issue crea esa infraestructura sin bibliotecas nuevas y el primer trabajo, la retención. Ver [storage.md §6.8 y §6.13](../../docs/modules/storage.md#68-retención).

## Alcance
- En `DeviceCloud.Jobs`: `BackgroundService` por tipo de trabajo con `PeriodicTimer` e intervalos de `IStorageSettings`; cada ejecución llama a un caso de uso.
- `IMaintenanceLock` con `pg_advisory_lock` (un trabajo de cada tipo a la vez) y tabla `MaintenanceRun` con estadísticas.
- `RunRetention` (§6.8): por lotes, solo Versiones no actuales de `File` activos, descuento de cuota, `FileVersionPurged` (motivo `Retention`), una auditoría agregada `storage.retention.applied` por pasada.
- Programación de `RecomputeUsage` (0056) y `ReconcileWithIdentity` (0051, 0054).
- `RunMaintenanceNow` (`POST /api/admin/storage/maintenance/{kind}`, solo `superadmin` con sesión interactiva; en este issue `kind` = `retention`, `usage` o `reconcile`, p. ej. `POST /api/admin/storage/maintenance/retention`; un tipo desconocido como `/api/admin/storage/maintenance/defrag` responde `404`; si ya corre, `409 maintenance_already_running`) y `GET /api/admin/storage/maintenance`; auditoría `storage.maintenance.triggered`.

## Fuera de alcance
- Purga de la papelera (0062), GC (0063), eliminación de Espacios (0068), miniaturas (0066): se registran en esta infraestructura en sus issues.

## Criterios de aceptación
```gherkin
Escenario: retención por número de Versiones
  Dado "doc.txt" con 13 Versiones no actuales recientes y la política por defecto
  Cuando se ejecuta RunRetention
  Entonces quedan la actual y las 10 no actuales más recientes, el uso descuenta las 3 purgadas y se audita storage.retention.applied

Escenario: retención por días
  Dado una Versión no actual con SupersededAt hace 91 días
  Cuando se ejecuta RunRetention
  Entonces se purga, y la actual (subida hace 400 días) se conserva

Escenario: versionado desactivado por override
  Dado la carpeta "Fotos" con override Enabled = false y un File con 4 Versiones
  Cuando se ejecuta RunRetention
  Entonces solo queda la actual

Escenario: Nodos en la papelera
  Dado un File en estado Trashed (con el harness) con 15 Versiones no actuales
  Cuando se ejecuta RunRetention
  Entonces no se purga ninguna

Escenario: ejecución solapada
  Dado una pasada de retención en curso
  Cuando el superadmin llama a POST /api/admin/storage/maintenance/retention
  Entonces responde 409 maintenance_already_running

Escenario: lanzamiento manual
  Dado el superadmin con sesión interactiva
  Cuando llama a POST /api/admin/storage/maintenance/retention
  Entonces responde 202 con el id de MaintenanceRun y se audita storage.maintenance.triggered

Escenario: permiso denegado
  Dado un admin
  Cuando llama a POST /api/admin/storage/maintenance/retention
  Entonces responde 403 y se audita storage.access.denied

Escenario: tipo desconocido
  Dado el superadmin
  Cuando llama a POST /api/admin/storage/maintenance/defrag
  Entonces responde 404
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | (de 0042) propiedades de `RetentionEvaluator` |
| Aplicación | `RunRetention` con fakes: lotes, contadores, eventos y auditoría agregada |
| Integración | Retención con PostgreSQL y reloj controlado (`FakeTimeProvider`); exclusión mutua de dos instancias del trabajo; endpoints de mantenimiento |

## Notas de diseño
- Sin Quartz ni Hangfire: `BackgroundService` + `PeriodicTimer` + bloqueo consultivo (decisión local; no añade dependencias).
- Auditoría agregada por pasada y no por Versión (decisión local, storage.md §6.8).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
