---
id: 0090
titulo: Consultar la auditoría con alcance por rol
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0009]
depende_de: [0079, 0089]
estado: pendiente
---

## Contexto
Decisión del usuario: la consulta de la auditoría es solo para `admin` y `superadmin`. El superadmin ve todo; un admin, solo lo de su alcance ([Q57](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), propuesta por defecto). Ver [authorization.md §8.4 y §10.4](../../docs/modules/authorization.md#84-consulta).

## Alcance
- Puerto `IAuditQueries` en `Audit.Application` y caso de uso `QueryAudit`.
- `GET /api/admin/audit` con los filtros de §10.4 (incluido el prefijo `action=storage.*`), orden por `At` descendente, cursor, `limit` ≤ `Audit:PageMaxSize` y rango ≤ `Audit:QueryMaxRangeDays` (`400 invalid_audit_query`).
- Permiso: sesión interactiva (`403 interactive_session_required`); `superadmin` todo; `admin` las entradas con `SpaceId` en sus Espacios asignados, o con `PrincipalUserId` o `TargetId` entre sus usuarios asignados o él mismo (`IAdministrationScope.GetScopeAsync`); `user` → `403`.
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
  Dado "marta" con el Espacio "Lucía" asignado, una entrada storage.node.created en "Lucía" y otra en el Espacio "Viajes" sin asignar
  Cuando "marta" llama a GET /api/admin/audit
  Entonces obtiene la de "Lucía" y no la de "Viajes"

Escenario: el admin ve lo que hacen sus usuarios asignados
  Dado "pablo" asignado a "marta" y una entrada identity.login.failed de "pablo"
  Cuando "marta" filtra por principalId "pablo"
  Entonces obtiene esa entrada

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
