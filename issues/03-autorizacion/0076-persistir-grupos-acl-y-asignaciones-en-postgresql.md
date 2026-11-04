---
id: 0076
titulo: Persistir grupos, ACL y asignaciones de admin en PostgreSQL con EF Core
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0007, ADR-0017]
depende_de: [0017, 0074]
estado: pendiente
---

## Contexto
ADR-0006: metadatos en PostgreSQL con EF Core y un esquema por módulo. Authorization necesita sus tablas, sus repositorios, una unidad de trabajo con reintento y una lectura en instantánea para el evaluador. Ver [authorization.md §2.1, §3.1 y §9](../../docs/modules/authorization.md#2-modelo-de-datos).

## Alcance
- `AuthorizationDbContext`, esquema `authorization` y migración inicial con `UserGroup`, `GroupMember`, `NodeAcl`, `Ace` y `AdminAssignment` (índices, `CHECK` de principal, FK `Ace.NodeId → NodeAcl` y `Ace.GroupId → UserGroup` con `ON DELETE CASCADE`, `GroupMember.GroupId` con cascada). Sin FK hacia los esquemas `identity` ni `storage`.
- Repositorios `INodeAclRepository`, `IGroupRepository` e `IAdminAssignmentRepository` con las firmas de §3.1. `IGroupRepository.DeleteAsync` devuelve el número de ACEs borradas en cascada. `GetSliceAsync` en una sola consulta (`NodeId = ANY(@path)` y principal = usuario o grupos). `ListSharedWithAsync` paginado por cursor.
- `IAuthorizationUnitOfWork`: `ExecuteAsync` en SERIALIZABLE con reintento ante `40001`/`40P01` (`TransactionRetry`, espera exponencial con jitter) que lanza `AuthorizationBusyException` al agotarse; `ReadSnapshotAsync` en REPEATABLE READ de solo lectura.
- `IAuthorizationSettings` con la sección `Authorization` de §9 (`MaxAcesPerNode`, `AncestorRecheckAttempts`, `TransactionRetry`, `SharedWithMePageMaxSize`, `Maintenance:ReconcileInterval`), validada al arrancar.
- Registro en el Host.

## Fuera de alcance
- Casos de uso y endpoints (0079, 0083, 0084). Evaluación (0077).

## Criterios de aceptación
```gherkin
Escenario: guardar y leer la ACL de un Nodo
  Dado un NodeAcl con una ACE de usuario y otra de grupo y la marca «sin herencia»
  Cuando se guarda y se lee con GetSliceAsync para el usuario y su grupo
  Entonces se obtienen ambas ACEs con sus máscaras y la marca

Escenario: borrar un grupo borra sus ACEs y sus miembros
  Dado el grupo "Familia" con dos miembros y ACEs en tres Nodos
  Cuando se borra el grupo
  Entonces DeleteAsync devuelve 3 y no quedan filas de Ace ni de GroupMember del grupo

Escenario: una ACE por principal y Nodo
  Dado una ACE de "pablo" en "Fotos"
  Cuando otra transacción inserta directamente una segunda ACE de "pablo" en "Fotos"
  Entonces la restricción única la rechaza

Escenario: conflicto de serialización
  Dado dos transacciones SERIALIZABLE que se cruzan sobre la misma fila NodeAcl
  Cuando una aborta con 40001
  Entonces ExecuteAsync la repite y ambas terminan; si se agotan los intentos se lanza AuthorizationBusyException

Escenario: ajuste no válido
  Dado Authorization__MaxAcesPerNode = 5
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste

Escenario: la fila NodeAcl vacía desaparece
  Dado un NodeAcl con una sola ACE y sin marca
  Cuando se quita la ACE y se guarda
  Entonces la fila NodeAcl ya no existe
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Repositorios y migración con PostgreSQL (Testcontainers): cascadas, únicos, `CHECK`, `GetSliceAsync` con caminos de 128 Nodos, paginación de `ListSharedWithAsync`, reintento y agotamiento, instantánea de solo lectura (no ve cambios confirmados después de abrirla) |
| Aplicación | Validación de ajustes |
| Arquitectura | `Authorization.Infrastructure` no referencia internals de otros módulos |

## Notas de diseño
- La tabla se llama `UserGroup` para no chocar con `GROUP` de SQL; en el dominio y la API es «grupo» (decisión local).
- `NodeAcl.SpaceId` está desnormalizado para limpiar al eliminar un Espacio (0091); es inmutable en E2 y E3; mover entre Espacios se especifica en E5 ([Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta), que decidirá cómo se actualiza.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
