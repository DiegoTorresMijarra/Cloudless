---
id: 0398
titulo: Reiniciar Backup, Ingest, Notifications, Replication y Storage tras restaurar
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0038, ADR-0040, ADR-0049]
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
- Cada paso idempotente y auditado **paso a paso** con sus recuentos (una entrada por paso, también cuando no cambia nada), con la acción `<modulo>.restore.reset` de cada módulo (`backup.restore.reset`, `ingest.restore.reset`, `notifications.restore.reset`, `replication.restore.reset` y `storage.restore.reset`, como `identity.restore.reset` y `approvals.restore.reset` de 0372); así lo cubre 0396.
- Con `--new-instance-id`, los discos de los Destinos registrados no se tocan: sus marcadores salen `InstanceChanged` hasta que el dueño los readopta (`AdoptDisk`, 0361 y 0375).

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
  Entonces InstanceId cambia y los marcadores de los discos de los Destinos registrados salen InstanceChanged (no Unknown) hasta que el dueño los adopta con AdoptDisk, que reescribe el instanceId del marcador y conserva el export y su papelera, sin reactivar el Destino (ADR-0049, D5)

Escenario: disco de otro sistema de ficheros tras el reinicio
  Dado un marcador con el targetId de un Destino Disabled(server_restored) pero con otro fsUuid
  Cuando se detecta tras --new-instance-id
  Entonces no es InstanceChanged (se trata como IdentityMismatch o Unknown) y AdoptDisk por el camino de InstanceChanged responde 409 marker_not_mismatched

Escenario: cada paso se audita
  Cuando se restaura con --new-instance-id
  Entonces hay una entrada de auditoría por paso de reinicio (Backup, Ingest, Notifications, Replication y Storage) con sus recuentos, y la del paso de Replication incluye el InstanceId nuevo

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
- **Excepciones de orden**: se implementa antes que 0373 (que lo necesita) y antes que 0396 (cobertura de auditoría de E10, número menor, que audita cada paso de este issue y por eso lo declara en `depende_de`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
