---
id: 0426
titulo: Reiniciar los Destinos S3 tras restaurar el servidor y reconectarlos con credenciales y kit
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0042, ADR-0043, ADR-0044]
depende_de: [0398, 0425]
estado: pendiente
---

## Contexto
Sale de dividir el issue de conexión y relevo en la revisión del PR #23. Tras cualquier reconstrucción los secretos de los Destinos S3 son ilegibles (el anillo no viaja) y el estado de réplica es el del volcado; un Destino `secrets_unreadable` o `remote_taken_over` también se reconecta. Ver [replication.md §18.15 y §18.16](../../docs/modules/replication.md#1816-restauración).

## Alcance
- **Pasos de reinicio** de Replication (amplía el de 0398, también tras `restore-from-export`): Destinos S3 `Disabled(server_restored)` con `ReconcileRequired` y `ManualRunRequired`; arrendamientos, subidas multiparte, retenciones y trabajos de restauración borrados o `Failed(server_restored)`.
- `ReconnectReplicaTarget` (prueba `replica_key`) para `server_restored`, `remote_taken_over` y `secrets_unreadable`: credenciales y kit; el kit se valida contra `KeyCheck` y descifrando `keycheck` (`kit_mismatch`); reconciliación; relevo con `TakeOverAsync` (0425) y sus confirmaciones (`foreign_replica_not_confirmed`, `remote_ahead_not_confirmed` si la réplica va por delante del volcado o del estado local, U5); `Active` con `ManualRunRequired` y la estimación de lo que irá a la papelera remota por vínculo.
- Las Ejecuciones automáticas no arrancan hasta una Ejecución manual de cada vínculo.
- Auditoría `replication.replica.target.reconnected`.

## Fuera de alcance
- Conectar una réplica existente y el relevo en sí (0425). PWA (0441).

## Criterios de aceptación
```gherkin
Escenario: tras restaurar desde un disco
  Dado un servidor reconstruido con restore-from-export que tenía un Destino S3
  Cuando arranca
  Entonces el Destino está Disabled(server_restored) y habilitarlo responde target_requires_reconnect

Escenario: reconectar
  Dado ese Destino, las credenciales, el kit y una prueba replica_key
  Cuando el superadmin lo reconecta y la réplica no va por delante
  Entonces se reconcilia, el marcador tiene un registrationId nuevo y el Destino queda Active con ManualRunRequired

Escenario: réplica por delante del volcado
  Dado una réplica con confirmaciones posteriores al volcado del que se reconstruyó el servidor
  Cuando el superadmin reconecta sin confirmRemoteAhead
  Entonces 409 remote_ahead_not_confirmed y se le propone conectarla en solo lectura

Escenario: réplica de otra instancia sin confirmar
  Dado un Destino Disabled(server_restored) cuya réplica fue tomada después por otro servidor
  Cuando el superadmin la reconecta sin confirmar el relevo
  Entonces 409 foreign_replica_not_confirmed y el Destino sigue Disabled

Escenario: error, la réplica ya no está
  Dado un Destino Disabled(server_restored) y un prefijo sin marcador (borrado en el proveedor)
  Cuando el superadmin lo reconecta
  Entonces 404 remote_not_found y el Destino sigue Disabled(server_restored)

Escenario: secretos ilegibles
  Dado un Destino Disabled(secrets_unreadable)
  Cuando el superadmin lo reconecta con sus credenciales y su kit
  Entonces vuelve a Active

Escenario: kit equivocado
  Cuando reconecta con el kit de otro Destino
  Entonces 400 kit_mismatch y no se guarda nada

Escenario: primera Ejecución tras reconectar
  Dado un vínculo con ManualRunRequired
  Cuando vence su pauta
  Entonces no se lanza hasta que el superadmin la pide a mano

Escenario: permiso denegado
  Dado un admin
  Cuando pide reconectar
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Pasos de reinicio con un volcado restaurado; reconexión contra el motor S3 local |

## Notas de diseño
- La estimación «elementos más recientes que el servidor» compara el estado de réplica reconciliado con el inventario del vínculo sin escribir nada.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
