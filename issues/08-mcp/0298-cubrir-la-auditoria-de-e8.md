---
id: 0298
titulo: Cubrir la auditoría de E8 y su consulta por rol
epica: E8 MCP
tipo: test
tamaño: S
adrs: [ADR-0009, ADR-0036, ADR-0017]
depende_de: [0090, 0291, 0295]
estado: pendiente
---

## Contexto
Toda llamada MCP se audita (ADR-0009) y la acción aprobada enlaza la solicitud (ADR-0036). Este issue comprueba que todas las acciones de los catálogos de E8 se escriben donde toca y que la consulta de E3 las muestra con el alcance correcto. Ver [mcp.md §9](../../docs/modules/mcp.md#9-auditoría), [approvals.md §9.2](../../docs/modules/approvals.md#92-catálogo-de-auditoría-approvalsauditactions) e [identity.md §15.6](../../docs/modules/identity.md#156-auditoría-de-e8).

## Alcance
- Test que recorre las constantes de `McpAuditActions`, `ApprovalsAuditActions` y las nuevas de Identity y comprueba que cada una se escribe en algún escenario.
- Consulta `GET /api/admin/audit` con los filtros `approvalId` y `action=mcp.*` por superadmin y por admin.

## Fuera de alcance
- Retención (sin cambios, E3).

## Criterios de aceptación
```gherkin
Escenario: cadena completa
  Dado una llamada a delete_node sin MRTR aprobada por "ana"
  Cuando el superadmin consulta por su approvalId
  Entonces ve mcp.tool.called (approval_requested), approvals.request.created, approvals.request.approved, storage.node.trashed y approvals.request.executed

Escenario: alcance del admin
  Dado "admin1" con el Espacio de "ana" asignado
  Cuando consulta action=mcp.*
  Entonces ve las llamadas sobre el Espacio de "ana" y no las de Espacios que no gestiona

Escenario: cobertura del catálogo
  Cuando se ejecuta el test de cobertura
  Entonces todas las acciones de auditoría de E8 aparecen al menos una vez

Escenario: un user no consulta
  Cuando "ana" (user) pide GET /api/admin/audit
  Entonces responde 403
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Lo anterior con PostgreSQL |

## Notas de diseño
- Igual que 0071, 0096, 0128 y 0177 en épicas anteriores.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
