---
id: 0423
titulo: Conectar una réplica existente, reconectar tras restaurar el servidor y tomar el relevo
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0043, ADR-0044]
depende_de: [0398, 0405, 0422]
estado: pendiente
---

## Contexto
Tras cualquier reconstrucción los secretos de los Destinos S3 son ilegibles (el anillo no viaja) y el estado de réplica es el del volcado. Una réplica sin servidor tiene que poder conectarse desde uno nuevo. Dos servidores no deben escribir a la vez. Ver [ADR-0045](../../docs/adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) y [replication.md §18.15](../../docs/modules/replication.md#1815-reconciliación-conexión-relevo-y-baja).

## Alcance
- **Pasos de reinicio** de Replication (amplía el de 0398, también tras `restore-from-export`): Destinos S3 `Disabled(server_restored)` con `ReconcileRequired` y `ManualRunRequired`; arrendamientos, subidas multiparte, retenciones y trabajos de restauración borrados o `Failed(server_restored)`.
- `ReconnectReplicaTarget` (prueba `replica_key`): credenciales y kit; el kit se valida contra `KeyCheck` y descifrando `keycheck` (`kit_mismatch`); reconciliación; `registrationId` nuevo escrito en el marcador; `Active` con `ManualRunRequired` y la estimación de lo que irá a la papelera remota por vínculo.
- `RegisterReplicaTarget` con `mode: attach`: marcador presente (`remote_not_found`), kit válido, confirmación si es de otra instancia (`foreign_replica_not_confirmed`), reconciliación desde el manifiesto, vínculos `Detached` con `DetachedLabel`, relevo.
- Relevo: tras reescribir el marcador, el servidor anterior falla su siguiente sesión con `remote_taken_over` (0414, 0415).
- Auditoría `replication.replica.target.reconnected`, `.attached` y `.taken_over`.

## Fuera de alcance
- Restaurar Nodos de los vínculos separados (0426). PWA (0436).

## Criterios de aceptación
```gherkin
Escenario: tras restaurar desde un disco
  Dado un servidor reconstruido con restore-from-export que tenía un Destino S3
  Cuando arranca
  Entonces el Destino está Disabled(server_restored) y habilitarlo responde target_requires_reconnect

Escenario: reconectar
  Dado ese Destino, las credenciales, el kit y una prueba replica_key
  Cuando el superadmin lo reconecta
  Entonces se reconcilia, el marcador tiene un registrationId nuevo y el Destino queda Active con ManualRunRequired

Escenario: kit equivocado
  Cuando reconecta con el kit de otro Destino
  Entonces 400 kit_mismatch y no se guarda nada

Escenario: primera Ejecución tras reconectar
  Dado un vínculo con ManualRunRequired
  Cuando vence su pauta
  Entonces no se lanza hasta que el superadmin la pide a mano

Escenario: conectar una réplica de otro servidor
  Dado un servidor nuevo y el kit de una réplica de otra instancia
  Cuando la conecta confirmando el relevo
  Entonces el Destino queda Active con sus vínculos Detached y sus Nodos explorables

Escenario: relevo
  Dado el servidor original todavía en marcha con el mismo Destino
  Cuando el servidor nuevo conecta la réplica y el original abre su siguiente sesión
  Entonces el original termina Failed(remote_taken_over) y su Destino queda Disabled(remote_taken_over)

Escenario: permiso denegado
  Dado un admin
  Cuando pide reconectar
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Dos instancias de la aplicación contra el mismo motor S3 local; pasos de reinicio con un volcado restaurado |

## Notas de diseño
- La estimación «elementos más recientes que el servidor» compara el estado de réplica reconciliado con el inventario del vínculo sin escribir nada.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
