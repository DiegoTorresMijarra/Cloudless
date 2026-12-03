---
id: 0400
titulo: Persistir el estado de réplica, la configuración S3 y los secretos del Destino
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0044, ADR-0043, ADR-0002]
depende_de: [0350, 0399]
estado: pendiente
---

## Contexto
ADR-0044 guarda el estado de réplica del S3 en el servidor (ADR-0040 lo anticipaba). Tablas en [replication-s3.md §2](../../docs/modules/replication-s3.md#2-modelo-de-datos).

## Alcance
- Migración del esquema `replication`: columnas nuevas de `ReplicationTarget`, `ReplicationBinding` y `ExportRun`; tablas `S3TargetSettings`, `ReplicationTargetSecret`, `ReplicaObject`, `ReplicaStrayObject`, `ReplicaStaleVersion`, `ReplicaSpace`, `ReplicaNode`, `ReplicaVersion`, `ReplicaAcl`, `ReplicaCommit`, `ReplicaDumpBlob`, `ReplicaLease`, `ReplicaMultipartUpload`, `ReplicaBlobHold`, `ReplicaRestoreJob`, `ReplicaRestoreIssue`; `RestoreProgress` con `SourceKind` y `SourceDescriptor`.
- Incluye lo que añadió la revisión del PR #23: `AccessMode`, `ObjectLockMode`, `ConditionalWrites`, `ChecksumMode`, `VerifyRotationDays` y `VerifyCursor`, `ProviderBehindSince`, `ConsecutiveFailures` y `RetryNotBefore` del vínculo, `RegistrationId` de `ReplicaCommit`, los antepasados, el nombre y `WasCurrent` de `ReplicaBlobHold` y `RequestedAsSuperadmin` de `ReplicaRestoreJob`.
- Índices: `ReplicaObject (TargetId, State, PurgeAfter)`, `ReplicaBlobHold (Sha256, ExpiresAt)`, `ReplicaNode (TargetId, ParentNodeId)`, `ReplicaVersion (TargetId, NodeId)`, único `S3TargetSettings (Endpoint normalizado, ContainerName, Prefix)` entre los no `Retired`.
- Repositorios con lecturas por lotes con *keyset* y escritura por lotes (100 filas) del estado de réplica; la aplicación de una confirmación en **una** transacción.
- Arrendamiento: `TryAcquireLeaseAsync` (inserción o toma de uno caducado en una sola sentencia), `HeartbeatAsync` (falla si ya no es suyo), `ReleaseAsync`.
- Reglas de arquitectura: solo `DeviceCloud.Adapters.Replication.S3` referencia `AWSSDK.S3` dentro de Replication; `ReplicationTargetSecret` solo la lee `IReplicaSecretStore`.

## Fuera de alcance
- Exclusión del volcado (0406). Protección con Data Protection (0405).

## Criterios de aceptación
```gherkin
Escenario: arrendamiento exclusivo
  Dado un arrendamiento vigente del Destino para la Ejecución A
  Cuando la Ejecución B intenta tomarlo
  Entonces no lo obtiene

Escenario: arrendamiento caducado
  Dado un arrendamiento sin latido desde hace 11 minutos
  Cuando la Ejecución B intenta tomarlo
  Entonces lo obtiene y el latido de A falla a partir de ese momento

Escenario: confirmación atómica
  Dado una confirmación con 10 000 cambios de Nodos y Versiones
  Cuando falla la transacción a mitad
  Entonces el estado de réplica queda como antes de la confirmación

Escenario: prefijo repetido
  Dado un Destino S3 activo con el contenedor "familia" y el prefijo "dc/"
  Cuando se guarda otro con el mismo endpoint, contenedor y prefijo
  Entonces la base de datos lo rechaza por el índice único

Escenario: arquitectura
  Dado un proyecto de Replication distinto del adaptador S3 que referencia AWSSDK.S3
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Migraciones y repositorios con PostgreSQL de Testcontainers; arrendamiento con dos conexiones concurrentes; confirmación atómica |
| Arquitectura | Referencias del SDK y de la tabla de secretos |

## Notas de diseño
- `ReplicaMultipartUpload.Salt` no es secreta (va en la cabecera del objeto).
- El estado de réplica viaja en el volcado; los secretos no (0406).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
