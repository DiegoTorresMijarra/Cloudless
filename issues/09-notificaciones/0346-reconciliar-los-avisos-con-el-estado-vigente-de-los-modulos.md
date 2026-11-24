---
id: 0346
titulo: Reconciliar los avisos con el estado vigente de Approvals, Backup e Identity de forma idempotente
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0002]
depende_de: [0317, 0318, 0320, 0324]
estado: pendiente
---

## Contexto
Decisión del usuario U1 (2026-11-14, revisión independiente del PR #20): sin outbox (Q36), un aviso se perdía si el proceso caía entre el commit de origen y el manejador. Un trabajo periódico lo repara a partir de los estados vigentes, sustituyendo a «como mucho una vez». Ver [notifications.md §7.5](../../docs/modules/notifications.md#75-reconciliación).

## Alcance
- Consultas aditivas: `IApprovalsQueries.ListPendingAsync` ([approvals.md §14](../../docs/modules/approvals.md#14-ampliaciones-de-e9)), `IBackupQueries.ListPendingMassDeletionsAsync` y `ListOverdueJobsAsync` ([backup.md §18](../../docs/modules/backup.md#18-ampliaciones-de-e9)), `IIdentityQueries.ListDevicesInRelinkRequiredAsync` y `ListPasswordResetsIssuedAsync`, con las columnas `RelinkRequiredAt` y `RelinkRequiredReason` de `Device` ([identity.md §16.2](../../docs/modules/identity.md#162-consultas-para-notifications)).
- `ReconcileNotices` en `DeviceCloud.Jobs` cada 5 min, con bloqueo, dentro de la ventana de 24 h: llama a `RecordNotice` con la misma `SourceKey` que los manejadores (tabla de §7.5).
- Idempotencia con `NoticeSource`, también con avisos agregados (N5).
- Los manejadores de 0317, 0318 y 0320 usan las mismas `SourceKey`.

## Fuera de alcance
- Reconciliar resultados (`approval.result`, Ejecuciones, cuota, disco, mantenimiento): siguen siendo como mucho una vez.

## Criterios de aceptación
```gherkin
Escenario: reinicio entre el commit de origen y el manejador
  Dado una solicitud de aprobación de "ana" confirmada en la base de datos
  Y el proceso que se detiene antes de despachar ApprovalRequested
  Cuando el Host vuelve a arrancar y corre ReconcileNotices
  Entonces "ana" tiene un aviso approval.pending con sus entregas, una sola vez

Escenario: error transitorio de la base de datos en el manejador
  Dado un MassDeletionPendingConfirmation cuyo manejador falla porque PostgreSQL no responde
  Cuando la base de datos vuelve y corre la pasada siguiente
  Entonces el propietario recibe backup.mass_deletion_pending

Escenario: una SourceKey por tipo
  Dado una solicitud pendiente, un borrado masivo pendiente, un Job atrasado, un Dispositivo en RelinkRequired y un restablecimiento emitido, todos sin aviso
  Cuando corre ReconcileNotices
  Entonces crea un aviso de cada tipo con la SourceKey de la tabla de §7.5, el mismo que habría creado el manejador

Escenario: sin duplicados
  Dado un aviso ya creado por el manejador
  Cuando corre la reconciliación tres veces
  Entonces sigue habiendo un aviso y las mismas entregas

Escenario: idempotencia con un aviso agregado
  Dado un aviso approval.pending agregado con 3 solicitudes de "ana"
  Cuando la reconciliación vuelve a ver las 3 Pending
  Entonces Count sigue en 3 y no se crean entregas

Escenario: estado que ya no está vigente
  Dado una solicitud que caducó antes de la pasada
  Cuando corre la reconciliación
  Entonces no se crea approval.pending

Escenario: permiso denegado, revinculación forzada por el dueño
  Dado un Dispositivo en RelinkRequired con motivo forced_by_owner
  Cuando corre la reconciliación
  Entonces no se crea aviso

Escenario: fuera de la ventana
  Dado un borrado masivo Pending creado hace 3 días y sin aviso (despliegue nuevo de E9)
  Cuando corre la reconciliación
  Entonces no se avisa

Escenario: error, una consulta falla
  Cuando IBackupQueries lanza durante la pasada
  Entonces se registra, las demás fuentes se reconcilian y la pasada siguiente reintenta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de fuentes × estado × aviso existente o agregado |
| Integración | Reinicio real del Host entre el commit de origen y el manejador; error transitorio de PostgreSQL con Testcontainers (pausa del contenedor) |

## Notas de diseño
- Las consultas no devuelven parámetros, resúmenes ni datos de la IA; solo identificadores, fechas y recuentos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
