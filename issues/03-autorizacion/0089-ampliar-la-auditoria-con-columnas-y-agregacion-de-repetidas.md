---
id: 0089
titulo: Ampliar la auditoría con columnas propias y agregación de entradas repetidas
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0007, ADR-0017]
depende_de: [0020, 0052]
estado: pendiente
---

## Contexto
E1 creó un `IAuditLog` mínimo (0020) y dejó para E3 la consulta y la retención. Decisiones del usuario: se auditan las mutaciones, **todas** las denegaciones y los accesos del superadmin a datos ajenos (las lecturas normales no); las denegaciones repetidas del mismo principal, acción y Nodo en una ventana corta forman una entrada con contador; la retención es configurable. Ver [authorization.md §8.3 y §8.5](../../docs/modules/authorization.md#83-agregación-de-entradas-repetidas). La retención va en 0098 (dividido para mantener este issue en tamaño M).

## Alcance
- Migración de `audit.audit_entries`: columnas `Outcome`, `TargetId`, `SourceAddress`, `SpaceId`, `PrincipalUserId`, `AggregationKey`, `WindowStart`, `RepeatCount` (1 por defecto) y `LastAt`, copiando desde `Details` los valores existentes; índices de §8.5 y único parcial `(AggregationKey, WindowStart)`.
- `AuditRecord` gana `SpaceId` (propiedad `init`, aditiva). Al escribir, Audit fija `PrincipalUserId` (usuario propietario del principal) y, si falta `SpaceId` y hay `NodeId`, lo resuelve con `IStorageQueries.GetNodeLocationAsync`.
- **Agregación** en el adaptador de `IAuditLog`, transparente para los llamantes, **solo** para la lista cerrada de §8.3: las denegaciones `identity.access.denied`, `storage.access.denied` y `authorization.access.denied` (ventana `DenialAggregationWindow`) y los accesos privilegiados `storage.superadmin.access`, `authorization.superadmin.access` y `authorization.admin.access` (ventana `PrivilegedAccessAggregationWindow`). Clave `(Action, PrincipalType, PrincipalId, NodeId, TargetId, SourceAddress, Via)` para todas (los accesos privilegiados, por Nodo); `Via` es `Details.via` de `authorization.admin.access` (`space` u `owner`, vacío en las demás) y la entrada conserva `Details.viaUserId` (revisión del PR #8, Q53). `WindowStart = floor(At / ventana) · ventana`; `INSERT … ON CONFLICT (AggregationKey, WindowStart) DO UPDATE SET RepeatCount = RepeatCount + 1, LastAt = …`. `identity.login.failed` y las mutaciones nunca se agregan.
- El reloj es `TimeProvider` (inyectable) para que los tests controlen las ventanas.
- Ajustes `Audit:DenialAggregationWindow` y `Audit:PrivilegedAccessAggregationWindow` de authorization.md §9, validados al arrancar.
- `IAuditLog` sigue sin operaciones de modificación ni de borrado.

## Fuera de alcance
- Retención (0098). Consulta por API (0090). Resumen de auditoría por Ejecución de backup: [Q43](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta) mantiene la auditoría por Versión y solo lo añadirá E4 si las mediciones de volumen lo exigen; `storage.version.created` no entra en la lista de acciones agregadas. Outbox (descartado en Q36).

## Criterios de aceptación
```gherkin
Escenario: denegaciones repetidas en una entrada
  Dado DenialAggregationWindow = 60 s y un TimeProvider falso
  Cuando se registran tres storage.access.denied del mismo principal, acción "read" y Nodo dentro de la misma ventana
  Entonces existe una sola entrada con RepeatCount 3 y LastAt la de la tercera

Escenario: denegaciones distintas no se agregan
  Dado la misma ventana
  Cuando se registran storage.access.denied del mismo principal sobre dos Nodos distintos
  Entonces existen dos entradas con RepeatCount 1

Escenario: acceso privilegiado agregado por Nodo
  Dado PrivilegedAccessAggregationWindow = 15 min y un TimeProvider falso
  Cuando se registran veinte storage.superadmin.access del superadmin, diez sobre "Fotos" y diez sobre "Docs" del mismo Espacio
  Entonces existen dos entradas con RepeatCount 10, cada una con su NodeId y el SpaceId del Espacio

Escenario: denegaciones desde direcciones distintas no se agregan
  Dado la misma ventana
  Cuando se registran dos storage.access.denied idénticos salvo la dirección de origen
  Entonces existen dos entradas, cada una con su SourceAddress

Escenario: los fallos de login no se agregan
  Dado tres identity.login.failed seguidos para el mismo nombre de usuario
  Cuando se registran
  Entonces existen tres entradas

Escenario: las mutaciones no se agregan
  Dado dos storage.node.created idénticos en la misma ventana
  Cuando se registran
  Entonces existen dos entradas

Escenario: agregación sin carreras
  Dado diez denegaciones idénticas registradas en paralelo
  Cuando terminan
  Entonces existe una sola entrada con RepeatCount 10

Escenario: ajuste no válido
  Dado Audit__DenialAggregationWindow = 1 s
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste

Escenario: la auditoría sigue siendo solo de inserción para los módulos
  Dado el puerto IAuditLog
  Cuando se inspecciona su contrato
  Entonces no expone operaciones de modificación ni de borrado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cálculo de claves y ventanas; resolución de `SpaceId` y `PrincipalUserId` con fakes |
| Integración | Migración con datos de E1 y E2 (PostgreSQL, Testcontainers); agregación concurrente; fallo de la BD de auditoría sin afectar al caso de uso (como en 0020) |

## Notas de diseño
- Alcance del admin en la consulta ([Q57](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, ampliada con [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): basta con guardar `SpaceId` y `PrincipalUserId`; qué Espacios cuentan como asignados (también los de propietario asignado) se calcula al consultar (0090), así que no se guarda el propietario del Espacio en la entrada.
- La lista cerrada de acciones agregadas, la dirección de origen en la clave y la agregación por Nodo de los accesos privilegiados son decisiones locales (authorization.md §8.3).
- Ventana fija (`WindowStart`) en lugar de deslizante: atómica con un único `INSERT … ON CONFLICT`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
