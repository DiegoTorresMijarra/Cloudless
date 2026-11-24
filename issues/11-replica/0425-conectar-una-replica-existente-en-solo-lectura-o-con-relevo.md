---
id: 0425
titulo: Conectar una réplica existente en solo lectura o tomando el relevo atómico
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0043, ADR-0044]
depende_de: [0405, 0424]
estado: pendiente
---

## Contexto
Una réplica sin servidor tiene que poder conectarse desde uno nuevo, y dos servidores no deben escribir a la vez en ella. La revisión del PR #23 añadió el modo **solo lectura** para explorar, restaurar y hacer simulacros (U5), la confirmación para tomar una réplica en la que otro servidor sigue escribiendo, y el **relevo atómico**. La reconexión tras restaurar va en 0426. Ver [ADR-0045](../../docs/adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) y [replication.md §18.7 y §18.15](../../docs/modules/replication.md#1815-reconciliación-conexión-relevo-y-baja).

## Alcance
- `RegisterReplicaTarget` con `mode: readonly` (prueba `replica_key`): marcador presente (`remote_not_found`), kit válido contra `keyCheck` y `keycheck` (`kit_mismatch`), reconciliación de solo lectura, Destino `Active` con `AccessMode = ReadOnly`, vínculos `Detached`. **No** escribe nada en el proveedor, no toma el relevo, no tiene Ejecuciones de réplica ni retenciones.
- `RegisterReplicaTarget` con `mode: attach` (prueba `replica_key`): lo mismo y además el **relevo**: confirmación si el marcador es de otra instancia o de otro registro (`foreign_replica_not_confirmed`) y, si la última confirmación remota aceptada es posterior al estado local, `confirmRemoteAhead` (`remote_ahead_not_confirmed`, U5); vínculos `Detached` con `DetachedLabel`.
- **Relevo atómico**: el marcador pasa el registro anterior a `previousRegistrations` con `untilSeq` = la última confirmación remota aceptada y escribe un `registrationId` nuevo; las confirmaciones nuevas empiezan en `untilSeq + 1`. Operación `TakeOverAsync` reutilizable por la reconexión (0426).
- Pasar un Destino `ReadOnly` a `ReadWrite` = la misma operación de relevo con sus confirmaciones.
- Auditoría `replication.replica.target.attached` (con el modo) y `.taken_over`.

## Fuera de alcance
- Pasos de reinicio y reconexión tras restaurar (0426). Restaurar Nodos (0429). PWA (0441).

## Criterios de aceptación
```gherkin
Escenario: solo lectura
  Dado un servidor nuevo y el kit de una réplica en la que el servidor original sigue escribiendo
  Cuando el superadmin la conecta en solo lectura
  Entonces el Destino queda ReadOnly con sus vínculos Detached, el marcador no cambia y el original sigue replicando sin errores

Escenario: solo lectura no escribe
  Dado un Destino ReadOnly
  Cuando se reconcilia y se exploran sus Nodos
  Entonces no se envía ningún PUT ni DELETE al proveedor

Escenario: tomar el relevo de una réplica activa
  Dado una réplica cuya última confirmación es posterior al estado local
  Cuando el superadmin la conecta con relevo sin confirmRemoteAhead
  Entonces 409 remote_ahead_not_confirmed y no se escribe nada

Escenario: réplica de otra instancia sin confirmar
  Dado una réplica cuyo marcador es de otra instancia o de otro registro
  Cuando el superadmin la conecta con relevo sin foreignReplicaConfirmed
  Entonces 409 foreign_replica_not_confirmed y no se escribe nada

Escenario: error, el prefijo no tiene réplica
  Dado un prefijo sin marcador
  Cuando el superadmin intenta conectar en solo lectura o con relevo
  Entonces 404 remote_not_found y no se guarda ningún Destino ni secreto

Escenario: relevo confirmado
  Cuando la conecta con relevo y las dos confirmaciones
  Entonces el marcador tiene un registrationId nuevo y el anterior en previousRegistrations con su untilSeq

Escenario: carrera del relevo
  Dado el servidor original con una Ejecución en curso
  Cuando el servidor nuevo toma el relevo y después el original sube su confirmación con seq untilSeq + 1
  Entonces los lectores ignoran esa confirmación, el original falla con remote_taken_over al releer el marcador o por el 412 de la escritura condicional, y sus objetos quedan como sueltos

Escenario: kit equivocado
  Cuando conecta con el kit de otro Destino
  Entonces 400 kit_mismatch y no se guarda nada

Escenario: permiso denegado
  Dado un admin
  Cuando pide conectar una réplica
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Dos instancias de la aplicación contra el mismo motor S3 local; carrera inyectada entre la subida de la confirmación del servidor relevado y el relevo; solo lectura sin escrituras (contador de peticiones) |

## Notas de diseño
- La comparación «réplica por delante» usa la última confirmación aceptada frente a la última `ReplicaCommit` local (o ninguna, en un servidor nuevo: entonces cualquier confirmación cuenta como por delante si es de otra instancia).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
