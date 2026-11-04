---
id: 0090
titulo: Consultar la auditoría con alcance por rol
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0009, ADR-0023]
depende_de: [0079, 0089]
estado: pendiente
---

## Contexto
Decisión del usuario: la consulta de la auditoría es solo para `admin` y `superadmin`. El superadmin ve todo; un admin, solo lo de su alcance (decisión del usuario en [Q57](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, ampliada con [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): sus Espacios asignados incluyen los de sus usuarios asignados). Además, para revisar la vía del «usuario títere», la consulta permite filtrar las acciones de un admin sobre los usuarios que él creó ([Q62](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Ver [authorization.md §8.4 y §10.4](../../docs/modules/authorization.md#84-consulta).

## Alcance
- Puerto `IAuditQueries` en `Audit.Application` y caso de uso `QueryAudit`.
- `GET /api/admin/audit` con los filtros de §10.4 (incluido el prefijo `action=storage.*`), orden por `At` descendente, cursor, `limit` ≤ `Audit:PageMaxSize` y rango ≤ `Audit:QueryMaxRangeDays` (`400 invalid_audit_query`).
- Permiso: sesión interactiva (`403 interactive_session_required`); `superadmin` todo; `admin` las entradas con `SpaceId` en sus Espacios asignados (los explícitos y, de forma dinámica, los que tienen como propietario actual a un usuario asignado: `IAdministrationScope.GetScopeAsync` en el momento de la consulta), o con `PrincipalUserId` o `TargetId` entre sus usuarios asignados o él mismo; las de sistema sin Espacio, solo el superadmin; `user` → `403`.
- Filtro `targetCreatedBy=<userId>` (Q62): entradas cuyo `TargetId` es un usuario con `CreatedByUserId` = ese usuario, resuelto con `IIdentityQueries.ListUsersAsync` filtrado por creador (filtro aditivo en `Identity.Contracts`, **decisión local**). Se combina con el alcance del admin, nunca lo amplía.
- La consulta no se audita (decisión local).

## Fuera de alcance
- Visor en la PWA (E5). Exportar la auditoría (E10, si se pide).

## Criterios de aceptación
```gherkin
Escenario: el superadmin consulta todo
  Dado entradas de varios Espacios y usuarios
  Cuando el superadmin llama a GET /api/admin/audit?action=storage.*
  Entonces obtiene todas las entradas de Storage, la más reciente primero, con repeatCount y lastAt

Escenario: el admin solo ve su alcance
  Dado "marta" con el Espacio "Lucía" asignado, una entrada storage.node.created en "Lucía" y otra en el Espacio "Viajes", que no tiene asignado ni cuyo propietario le está asignado
  Cuando "marta" llama a GET /api/admin/audit
  Entonces obtiene la de "Lucía" y no la de "Viajes"

Escenario: el admin ve lo que hacen sus usuarios asignados
  Dado "pablo" asignado a "marta" y una entrada identity.login.failed de "pablo"
  Cuando "marta" filtra por principalId "pablo"
  Entonces obtiene esa entrada

Escenario: el admin ve las entradas de los Espacios de sus usuarios asignados (Q53)
  Dado "pablo" asignado a "marta", sin asignación de Espacio, y una entrada storage.version.created en el Espacio personal de "pablo"
  Cuando "marta" llama a GET /api/admin/audit?spaceId={personal de pablo}
  Entonces obtiene esa entrada; y tras quitarle el superadmin la asignación de "pablo", la misma consulta ya no la devuelve

Escenario: acciones de un admin sobre los usuarios que creó (Q62)
  Dado "marta" que creó a "titere" y le restableció la contraseña, y también restableció la de "pablo", creado por el superadmin
  Cuando el superadmin llama a GET /api/admin/audit?principalId={marta}&targetCreatedBy={marta}
  Entonces obtiene la entrada identity.password.reset_issued de "titere" y no la de "pablo"

Escenario: permiso denegado a un user
  Dado "pablo" con rol user
  Cuando llama a GET /api/admin/audit
  Entonces responde 403

Escenario: consulta no válida
  Dado el superadmin
  Cuando pide un rango de 500 días con Audit:QueryMaxRangeDays = 366
  Entonces responde 400 invalid_audit_query

Escenario: sesión no interactiva
  Dado un Token vigente del superadmin
  Cuando llama a GET /api/admin/audit
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Construcción del filtro de alcance del admin con un fake de `IAdministrationScope` |
| Integración | Endpoint con PostgreSQL, índices usados (plan sin recorrido completo con 1 millón de entradas), paginación estable con entradas agregadas que cambian `LastAt` |

## Notas de diseño
- El orden y el cursor usan `(At, Id)`; una entrada agregada conserva su `At` aunque cambie `LastAt`, así que la paginación es estable.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
