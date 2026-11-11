---
id: 0030
titulo: Emitir y validar Tokens opacos con scopes y caducidad obligatoria
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0007, ADR-0009]
depende_de: [0023, 0025]
estado: pendiente
---

## Contexto
Decisión del usuario: los Tokens (API keys y tokens de IA) son opacos, se guarda solo su hash, el secreto se muestra una vez, llevan propietario, scopes (Nodos + acciones), caducidad obligatoria y revocación. Nunca pueden incluir `share`, `admin` ni `token.issue` (el mismo límite se aplica a los clientes OAuth de IA, [Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). En E1 se emiten y validan; la evaluación sobre Nodos llega con E3. Ver [identity.md §6.7](../../docs/modules/identity.md#67-emisión-uso-y-revocación-de-tokens).

## Alcance
- `IssueToken` y `POST /api/tokens` (solo Sesión interactiva; propietario = usuario de la Sesión).
- Formato `dc_ak_<prefijo>_<secreto>` / `dc_ai_<prefijo>_<secreto>`: prefijo público de 12 caracteres, secreto de 256 bits base64url; se guarda SHA-256 del token completo.
- Validaciones: `expiresAt` obligatorio y ≤ `ApiTokenMaxLifetime`; `scopeActions` no vacío, del catálogo de ADR-0007 y sin `share`, `admin` ni `token.issue`; `scopeNodeIds` no vacío y con identificadores bien formados.
- `ValidateToken` y manejador de autenticación en `DeviceCloud.Api` para bearers `dc_…`: búsqueda por prefijo, comparación en tiempo constante, caducidad, revocación, propietario `Active`; produce `CurrentPrincipal(Type = Token, Scope = …)`. `LastUsedAt` como mucho una vez por minuto.
- Auditoría `identity.token.issued`; los rechazos de validación se cuentan en métricas, no en auditoría (decisión local, evita inundar la tabla).

## Fuera de alcance
- Listado y revocación (0031). Comprobación de existencia de Nodos (E2) y de `token.issue` por Nodo (E3), ver [Q24](../../docs/research/04-handoff-especificador.md#preguntas-abiertas). Tools MCP (E8). Pantalla (0037).

## Criterios de aceptación
```gherkin
Escenario: emitir un token de IA
  Dado "diego" con Sesión interactiva
  Cuando emite un Token "asistente" de tipo ai con acciones read e history, un Nodo y caducidad a 30 días
  Entonces responde 201 con el token completo "dc_ai_…", que solo aparece en esta respuesta, y se audita identity.token.issued sin el secreto

Escenario: usar el token
  Dado ese Token vigente
  Cuando se llama a GET /api/me con "Authorization: Bearer dc_ai_…"
  Entonces responde 200 con principalType Token, el usuario "diego" y su scope

Escenario: acción prohibida
  Dado "diego" con Sesión interactiva
  Cuando emite un Token con la acción share, admin o token.issue
  Entonces responde 400 forbidden_scope_action y no se crea nada

Escenario: sin caducidad o con caducidad excesiva
  Dado "diego" con Sesión interactiva
  Cuando emite un Token sin expiresAt o a más de ApiTokenMaxLifetime
  Entonces responde 400 expiration_required o expiration_too_long

Escenario: token caducado, manipulado o de un usuario desactivado
  Dado un Token caducado, con un carácter cambiado o cuyo propietario está Deactivated (fixture en BD)
  Cuando se usa contra GET /api/me
  Entonces responde 401 invalid_token

Escenario: un Token intenta emitir Tokens
  Dado un Token vigente de un superadmin
  Cuando llama a POST /api/tokens
  Entonces responde 403 interactive_session_required y se audita identity.access.denied

Escenario: un Token intenta gestionar usuarios
  Dado un Token vigente de un superadmin
  Cuando llama a POST /api/admin/users
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Restricciones de emisión (tabla de casos con todas las acciones del catálogo) |
| Aplicación | `IssueToken` y `ValidateToken` con fakes; el secreto no llega al repositorio ni a la auditoría |
| Integración | Emisión y uso por HTTP con PostgreSQL; ningún log contiene el token |

## Notas de diseño
- **Cambio de E8** (decisión del usuario U1, 2026-11-11, revisión del PR #18; [ADR-0035](../../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)): un Token de IA (`dc_ai_…`) **solo vale en `/mcp`**; la API REST lo rechaza con `401 invalid_token` (`code = token_kind_not_allowed`). Cambia el contrato: el escenario «usar el token» se cumple con una API key (`dc_ak_…`); con un Token `ai`, `GET /api/me` responde `401`. Lo implementa [0261](../08-mcp/0261-anadir-el-scope-dc-mcp-con-indicadores-de-recurso-y-audiencia.md). Además (U3), los Tokens `ai` ganan `requireOutOfBandApproval`, `true` por defecto ([0259](../08-mcp/0259-modelar-la-concesion-de-cliente-y-cargar-su-alcance-en-la-sesion.md)).
- SHA-256 basta porque el secreto es aleatorio de 256 bits (no es una contraseña).
- El prefijo `dc_` permite al *policy scheme* elegir el manejador y a los escáneres de secretos detectar fugas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
