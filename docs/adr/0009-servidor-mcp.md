# ADR-0009: Servidor MCP Streamable HTTP con confirmación humana

- Estado: Propuesto
- Fecha: 2026-11-04

## Contexto y problema
"MCP first": una IA debe poder hacer todo lo que puede hacer un usuario, limitada por los scopes de su token, con confirmación humana en las acciones destructivas.

## Decisión
- **SDK oficial C#** (`ModelContextProtocol.AspNetCore`, v2.x, spec 2026-07-28), modo **sin estado**, endpoint `/mcp` tras autenticación y autorización.
- MCP es un **adaptador de entrada**: cada tool llama a un caso de uso de `Application` y pasa por `IAuthorizationService`. No hay lógica de negocio en las tools.
- **Catálogo inicial de tools** (agrupadas):
  - Consulta: `search_files`, `list_children`, `get_node`, `list_versions`, `backup_status`, `storage_usage`.
  - Operación: `create_folder`, `move_node`, `restore_version`, `restore_from_trash`, `run_backup_job`, `create_backup_job`.
  - Destructivas: `delete_node`, `purge_trash`, `delete_version`.
  - Admin: `manage_user`, `set_acl`, `issue_token`, `configure_replication`.
  - Contenido: `read_text`, `get_metadata` (EXIF, etc.).
- Anotaciones: `readOnlyHint`/`destructiveHint`/`idempotentHint` en todas las tools.
- **Confirmación humana**, en dos capas:
  1. **MRTR** (`input_required`) para clientes que lo soporten.
  2. **Solicitud de aprobación** persistente, aprobable desde la PWA, para clientes sin MRTR o agentes desatendidos. El token de confirmación es firmado, de un solo uso y ligado al hash de los parámetros.
- Los textos mostrados en confirmaciones escapan y truncan los nombres de ficheros (defensa ante inyección de prompt).
- Las tools de larga duración (import, réplica) usan la extensión **Tasks** del SDK o devuelven un id de operación consultable.
- Toda llamada MCP se audita con la identidad del token y del cliente.

## Consecuencias
- Positivas: paridad REST/MCP sin duplicar lógica; seguridad independiente del cliente.
- Negativas: la spec cambia rápido, así que hay que fijar la versión del SDK y tener tests de contrato MCP.
