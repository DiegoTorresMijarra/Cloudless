---
id: 0267
titulo: Auditar toda llamada MCP y encadenar la acción con el contexto de auditoría
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0036, ADR-0017]
depende_de: [0089, 0265]
estado: pendiente
---

## Contexto
ADR-0009 y la arquitectura §7 piden auditar toda acción de IA con la identidad del Token y del cliente. Además, la acción que hace un caso de uso (p. ej. `storage.node.trashed`) tiene que poder enlazarse con la llamada MCP o con la solicitud de aprobación que la causó. Ver [mcp.md §9](../../docs/modules/mcp.md#9-auditoría) y [authorization.md §16.3](../../docs/modules/authorization.md#163-contexto-de-auditoría).

## Alcance
- `IAuditContext` (*scoped*) en `Audit.Contracts` con las claves cerradas `client`, `mcpCallId`, `approvalId`, `approvalOperation`, `requesterKind` y `requesterId`; el adaptador de `IAuditLog` las copia a `Details` de toda entrada del mismo ámbito sin pisar las que ya trae.
- Filtro de llamada que escribe `mcp.tool.called` por cada `tools/call` con `tool`, `outcome`, `code?`, `durationMs`, `paramsHash`, `client?`, `tokenId?`, `sessionId?`, `approvalId?`, `includeLocation?` y `NodeId` del objetivo principal; nunca el contenido ni los argumentos completos.
- `mcpCallId` (uuid v7 por llamada) en el contexto.
- Filtro `approvalId` en `GET /api/admin/audit` con índice de expresión.

## Fuera de alcance
- `mcp.access.denied` (0265), `mcp.rate_limited` (0266), `mcp.confirmation.rejected` (0283), entradas de Approvals (0271–0274).

## Criterios de aceptación
```gherkin
Escenario: llamada correcta
  Dado un Token de IA de "ana"
  Cuando llama a get_node sobre "Fotos"
  Entonces hay una entrada mcp.tool.called con principal Token, tool get_node, outcome succeeded, NodeId de "Fotos" y paramsHash

Escenario: llamada denegada
  Dado el mismo Token sin write
  Cuando llama a create_folder bajo "Fotos"
  Entonces hay una entrada mcp.tool.called con outcome denied y code node_action_denied, además de storage.access.denied del caso de uso con el mismo mcpCallId en Details

Escenario: la acción del módulo lleva el contexto
  Dado una Sesión OAuthClient de "ana" con el cliente "cli-ia"
  Cuando llama a create_folder con éxito
  Entonces la entrada storage.node.created lleva Details.client "cli-ia" y el mismo mcpCallId que mcp.tool.called

Escenario: write_file no guarda el contenido
  Cuando un Token llama a write_file con un contenido de texto conocido
  Entonces ninguna entrada de auditoría ni ningún log contiene ese texto

Escenario: clave fuera de la lista
  Cuando un componente intenta IAuditContext.Set("password", "x")
  Entonces lanza ArgumentException y no se escribe nada

Escenario: consulta por solicitud de aprobación
  Dado entradas con Details.approvalId A y B
  Cuando el superadmin consulta GET /api/admin/audit?approvalId=A
  Entonces solo recibe las de A
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | `IAuditContext` (claves permitidas, no pisa `Details` existentes) |
| Integración | Entradas escritas por llamadas reales con PostgreSQL; búsqueda de secretos y contenido en auditoría y logs |

## Notas de diseño
- `mcp.tool.called` **no** se agrega: una entrada por llamada (ADR-0009); el volumen lo acotan los límites de 0266 y la retención de E3.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
