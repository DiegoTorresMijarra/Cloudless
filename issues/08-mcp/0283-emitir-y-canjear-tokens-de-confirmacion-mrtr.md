---
id: 0283
titulo: Emitir y canjear tokens de confirmación MRTR firmados, de un solo uso y ligados a los parámetros
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0036, ADR-0017]
depende_de: [0004, 0268, 0270]
estado: pendiente
---

## Contexto
ADR-0009: el token de confirmación es firmado, de un solo uso y ligado al hash de los parámetros. En el modo sin estado, MRTR devuelve un `InputRequiredResult` con `requestState` que el cliente reenvía; el servidor no puede fiarse de él sin firma. Ver [approvals.md §6.6](../../docs/modules/approvals.md#66-token-de-confirmación-de-mrtr) y [mcp.md §5.2](../../docs/modules/mcp.md#52-capa-1-mrtr). **A revisar con S2**: el spike 0004 confirma el soporte real de MRTR y la forma del SDK.

## Alcance
- `IConfirmationProtector` con Data Protection (propósito `Approvals.Confirmation.v1`, límite de tiempo `Mcp:Confirmation:Lifetime` = 5 min).
- `IssueConfirmationAsync` y `RedeemConfirmationAsync` en `IApprovalsFacade`: misma credencial, misma tool, mismo `ParamsHash`, nonce consumido en `ConfirmationNonce`; motivos `bad_signature`, `expired`, `other_credential`, `other_tool`, `params_changed`, `replayed`.
- Ayudante del adaptador MCP (`McpConfirmation`) que lanza `InputRequiredException` con la elicitación `{confirm: boolean}` y el texto del servidor, y en el reintento lee `inputResponses` y `requestState`.
- Auditoría `mcp.confirmation.rejected`.

## Fuera de alcance
- Qué tools lo usan (0284, 0285).

## Criterios de aceptación
```gherkin
Escenario: confirmación válida
  Dado una tool de prueba destructiva y un cliente del SDK con MRTR
  Cuando la llama, recibe input_required, responde confirm true y reenvía los mismos argumentos con el requestState
  Entonces la tool ejecuta una vez

Escenario: reutilizar el token
  Dado un requestState ya canjeado
  Cuando el cliente lo reenvía con los mismos argumentos
  Entonces la tool devuelve confirmation_invalid, no ejecuta y se audita mcp.confirmation.rejected con reason replayed

Escenario: reutilizar tras reiniciar el Host
  Dado un requestState canjeado antes de reiniciar el Host
  Cuando se reenvía dentro de su vida
  Entonces se rechaza con replayed

Escenario: otros argumentos
  Dado un requestState emitido para nodeId A
  Cuando el cliente lo reenvía con nodeId B
  Entonces se rechaza con params_changed

Escenario: otra credencial
  Dado un requestState emitido para el Token T1
  Cuando lo usa el Token T2 del mismo usuario
  Entonces se rechaza con other_credential

Escenario: caducado o manipulado
  Cuando se reenvía un requestState de hace 6 minutos o con un byte cambiado
  Entonces se rechaza con expired o bad_signature

Escenario: el humano rechaza
  Cuando el cliente responde decline
  Entonces la tool devuelve {status: cancelled_by_user} sin error y no ejecuta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `Issue`/`Redeem` con fakes: cada motivo de rechazo |
| Integración | Flujo MRTR con el cliente del SDK y PostgreSQL; reinicio del Host con el anillo de Data Protection persistido |

## Notas de diseño
- Los Tokens de IA de estos escenarios se emiten con `requireOutOfBandApproval = false`; con el valor por defecto (`true`, U3) las tools nunca piden MRTR (lo prueba 0284).
- Si el SDK fijado en S2 serializa `requestState` de otra forma, se adapta el ayudante, no el contrato de Approvals.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
