# ADR-0024: Tools MCP sensibles solo con aprobación humana

- Estado: Aceptado
- Fecha: 2026-11-04
- Complementa a [ADR-0009](0009-servidor-mcp.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0009](0009-servidor-mcp.md) parte de que una IA «debe poder hacer todo lo que puede hacer un usuario, limitada por los scopes de su token» e incluye en su catálogo inicial las tools de administración `manage_user`, `set_acl`, `issue_token` y `configure_replication`, sujetas solo a la confirmación humana de las acciones destructivas (MRTR o solicitud de aprobación).

Al especificar E1 el usuario decidió ([Q26](../research/04-handoff-especificador.md#preguntas-abiertas)) que una IA conectada por OAuth tiene **el mismo límite que los Tokens de IA**: ninguno de los dos ejerce las acciones sensibles (`share`, `admin`, `token.issue`) ni la gestión de identidad. Eso choca con el catálogo de ADR-0009, que quedó registrado como discrepancia en Q26 sin editar el ADR. El usuario ha resuelto la discrepancia (2026-11-04). Este ADR la registra sin editar ADR-0009.

## Opciones consideradas
- **A.** Mantener el catálogo literal de ADR-0009: la IA ejecuta las tools de administración dentro de sus scopes, con confirmación MRTR.
- **B. Las tools sensibles no se exponen a la IA para ejecución directa**: si la IA las pide, pasan por Approvals (aprobación humana fuera de banda).
- **C.** Quitar esas tools del catálogo de MCP.

## Decisión
**Opción B.**
- Las tools `manage_user`, `set_acl`, `issue_token` y `configure_replication` **no** se exponen para ejecución directa a los **Tokens de IA** ni a los **clientes OAuth de IA** (Sesiones `OAuthClient`). Ningún scope de Token ni de OAuth las concede.
- Si la IA las pide, la petición se convierte en una **solicitud de aprobación** del módulo Approvals (aprobación humana **fuera de banda**, desde la PWA). La confirmación MRTR dentro de la conversación **no basta** para estas tools: la decide un humano en una sesión interactiva, no el cliente MCP.
- El resto del catálogo de ADR-0009 no cambia: las tools de consulta y operación se ejecutan dentro de los permisos efectivos de la IA, y las destructivas siguen la confirmación en dos capas de ADR-0009.
- El **detalle** del flujo (forma de la solicitud, quién puede aprobar, caducidad, con qué principal se ejecuta la acción aprobada y cómo se audita) se especifica en **E8**. El formato de los scopes de Nodos y acciones para clientes MCP también es de E8, con el resultado del spike S2 ([Q25](../research/04-handoff-especificador.md#preguntas-abiertas)).

## Consecuencias
- Positivas:
  - Una credencial de IA robada o una inyección de prompt no pueden cambiar permisos, usuarios, Tokens ni réplicas sin que un humano lo apruebe fuera de la conversación.
  - Coincide con lo ya especificado en E1–E3: `dc.api` y los Tokens excluyen las acciones sensibles, y `IAuthorizationService` las deniega a Tokens, Sesiones `OAuthClient` y Sesiones `Device` (Q26, Q49).
- Negativas:
  - Pierde la paridad total REST/MCP que buscaba ADR-0009 para esas cuatro tools: administrar desde una IA es más lento.
  - E8 tiene que resolver con qué principal se ejecuta una acción aprobada (el humano que aprueba, el cliente en nombre del usuario o un principal de sistema auditado).
- Implementación: E8 (MCP y Approvals). En E1–E3 ya se aplica la parte que niega las acciones sensibles a la IA ([identity.md §6.8](../modules/identity.md#68-registro-manual-de-clientes-oauth), [authorization.md §5.1](../modules/authorization.md#51-pasos)).
