---
id: 0398
titulo: Reiniciar Backup, Ingest, Notifications, Replication y Storage tras restaurar
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0038, ADR-0040]
depende_de: [0372]
estado: pendiente
---

## Contexto
Segunda mitad del 0372 original (dividido en la revisión del PR #22). Pasos de reinicio de [replication.md §8.1](../../docs/modules/replication.md#81-comando), paso 6, sobre el contrato de 0372. **Fase D**: se implementa antes que 0373 (excepción de orden, como 0300 en E8: 0373 lo necesita aunque tenga número menor).

## Alcance
- **Backup** (orden 30): Ejecuciones `Planning` y `Uploading` → `Abandoned(server_restored)`, reservas de cuota liberadas; `PendingDeletion` sin cambios.
- **Ingest** (orden 40): subidas no terminadas → caducadas; staging vacío.
- **Notifications** (orden 50): canales webhook → `Disabled(secret_unreadable)`; canales Web Push borrados; entregas `Pending` → `Dropped`; las claves VAPID se generan en el primer arranque (0331).
- **Replication** (orden 60): Ejecuciones activas → `Interrupted(server_restored)`; **todos** los Destinos → `Disabled(server_restored)`, también el del disco de origen, para que ningún disparo pise su volcado bueno; con `--new-instance-id`, `InstanceId` nuevo.
- **Storage** (orden 70): miniaturas reencoladas para las Versiones actuales de imágenes sin las suyas.
- Cada paso idempotente y auditado con sus recuentos.

## Fuera de alcance
- Identity y Approvals (0372).

## Criterios de aceptación
```gherkin
Escenario: canales de avisos
  Dado un webhook y una suscripción Web Push antes del export
  Cuando se restaura
  Entonces el webhook queda Disabled(secret_unreadable) y la suscripción ya no existe

Escenario: Destinos desactivados
  Dado un Destino del servidor "al conectar" cuyo disco sigue conectado al restaurar
  Cuando arranca el servidor reconstruido
  Entonces el Destino está Disabled(server_restored) y no se lanza ninguna Ejecución hasta que el superadmin lo reactiva

Escenario: nuevo identificador de instancia
  Cuando se restaura con --new-instance-id
  Entonces InstanceId cambia y los marcadores de los discos pasan a Unknown hasta que se adoptan

Escenario: permiso denegado, reactivar sin ser superadmin
  Cuando "luis" (user) intenta reactivar un Destino del servidor
  Entonces 404 target_not_found

Escenario: error, repetir tras un fallo
  Dado el paso de Notifications fallido y ya corregido
  Cuando se repite el comando
  Entonces los pasos de Backup e Ingest no cambian nada y termina
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada paso con *fakes* e idempotencia |
| Integración | Todos los pasos con PostgreSQL sobre una base restaurada |

## Notas de diseño
- Orden de los pasos fijado por `Order`; el progreso lo anota el comando (0370).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
