---
id: 0288
titulo: Pedir la emisión de Tokens por aprobación con la tool issue_token, sin dar el secreto a la IA
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0008]
depende_de: [0088, 0272, 0275]
estado: pendiente
---

## Contexto
ADR-0024: `issue_token` solo por aprobación. Una IA no puede fabricarse credenciales con más alcance que el suyo ni ver el secreto del Token emitido: lo ve solo el aprobador, una vez. Ver [mcp.md §4.5](../../docs/modules/mcp.md#45-solo-con-aprobación-fuera-de-banda).

## Alcance
- Operación aprobable `identity.issue_token` (`ApprovalOnly`) en `Identity.Application`: `PrepareAsync` exige cada `scopeNodeId` en el alcance de la IA y legible, `scopeActions` ⊆ las de la IA (`scope_exceeds_requester`) y sin sensibles; `ExecuteAsync` llama a `IssueToken` con el aprobador (valida `token.issue`, Q24, y la caducidad) y devuelve el secreto solo en `ShownOnce`; `Public` = `{tokenId, prefix, kind, expiresAt}`.
- Tool `issue_token(name, kind, scopeNodeIds[], scopeActions[], expiresAt)`.

## Fuera de alcance
- Revocar Tokens desde la IA (no se expone).

## Criterios de aceptación
```gherkin
Escenario: pedir y aprobar
  Dado un Token de IA de "ana" con [read, history] sobre "Casa/Fotos"
  Cuando pide issue_token con name "galeria", kind ai, scopeNodeIds [Fotos], scopeActions [read] y expiresAt a 30 días
  Entonces recibe approval_required; al aprobar, la respuesta de la PWA trae el secreto en shownOnce y get_approval devuelve solo tokenId, prefix y expiresAt

Escenario: caducidad mayor que la de la IA
  Dado un Token de IA que caduca en 10 días
  Cuando pide issue_token con expiresAt a 30 días
  Entonces devuelve expiration_exceeds_requester y no se crea solicitud

Escenario: API key con aviso
  Cuando pide issue_token con kind api_key
  Entonces recibe approval_required y el resumen de la solicitud dice que la API key valdrá en la API REST, donde nada pide confirmación

Escenario: más acciones que la IA
  Cuando pide scopeActions [read, write]
  Entonces devuelve scope_exceeds_requester y no se crea solicitud

Escenario: Nodo fuera de su alcance
  Cuando pide scopeNodeIds [Casa/Docs]
  Entonces devuelve node_not_found

Escenario: acción sensible
  Cuando pide scopeActions [read, token.issue]
  Entonces devuelve forbidden_scope_action

Escenario: el aprobador ya no tiene token.issue
  Dado un Token de IA de "ana" con [read] sobre la carpeta "Compartida" de "luis", donde "ana" tiene read y token.issue por ACE
  Y una solicitud issue_token de ese Token con scopeNodeIds [Compartida] y scopeActions [read]
  Cuando "luis" quita a "ana" el token.issue sobre "Compartida" y después "ana" aprueba
  Entonces termina failed con node_action_denied y no se emite nada

Escenario: el secreto no se filtra
  Tras una aprobación correcta
  Entonces el secreto no aparece en ResultJson, en la auditoría, en los logs ni en get_approval
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Preparación (tabla de alcance y acciones), ejecución con el aprobador |
| Integración | Aprobación de extremo a extremo; búsqueda del secreto en BD, auditoría y logs |

## Notas de diseño
- **Cambio de Q117** (decisión del usuario del 2026-11-11, [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): aprobar `identity.issue_token` exige reautenticación con la contraseña; la marca `RequiresReauthentication` y su comprobación las añade [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md), sin cambiar los escenarios de este issue.
- No usa MRTR: depende de 0272 y 0275, no de 0284 (N18). Necesita la ejecución de 0300 (excepción de orden, ver 0272).
- Revisión del PR #18 (N3): `expiresAt` ≤ la caducidad de la credencial que pide (`expiration_exceeds_requester`); para una concesión, el máximo de E1 (`ApiTokenMaxLifetime`). `kind` es `ai` por defecto; con `api_key`, el resumen avisa «Esta API key valdrá en la API REST, donde nada pide confirmación; no vale en MCP» (U1). El Token `ai` emitido nace con `requireOutOfBandApproval` true salvo que la petición diga otra cosa (U3). El nombre del Token va en `aiText` (N5).
- El Token emitido tiene como propietario al aprobador (la sesión que ejecuta), que es el dueño de la IA.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
