---
id: 0269
titulo: Modelar el dominio de las solicitudes de aprobación con sus estados, su caducidad y sus huellas
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0022, ADR-0002]
depende_de: []
estado: pendiente
---

## Contexto
El módulo Approvals (uno de los once de [ADR-0022](../../docs/adr/0022-once-modulos-con-notifications-y-settings.md), creado vacío en la Fase 0) guarda las peticiones de una IA que necesitan a un humano. Ver [approvals.md §1–§2](../../docs/modules/approvals.md#2-modelo-de-datos) y [ADR-0036](../../docs/adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md).

## Alcance
- `ApprovalRequest` (Approvals.Domain) con los campos de approvals.md §2.1 y la máquina de estados de §2.2: `Pending`, `Executing`, `Succeeded`, `Failed(code)`, `Interrupted`, `Rejected`, `Cancelled(reason)`, `Expired`.
- Caducidad: `ExpiresAt = CreatedAt + Lifetime` (1 h, decisión del usuario); un `Pending` vencido no admite decisiones.
- `ParamsHash`: JSON canónico de RFC 8785 y SHA-256 en hexadecimal (`CanonicalJson`).
- Objeto de valor de la huella de objetivos (comparación por igualdad).
- `RequesterKind` (`Token` \| `ClientGrant`) y `OwnerUserId`.
- `Interrupted → Succeeded | Failed` permitido si llega el resultado de esa ejecución; `ExecutingInstanceId` en la transición a `Executing`; `AiText` (texto libre de la IA, aparte del resumen) (revisión del PR #18, N5 y N7).

## Fuera de alcance
- Persistencia (0270), casos de uso (0271–0274), tokens de confirmación (0283).

## Criterios de aceptación
```gherkin
Escenario: transiciones permitidas
  Dado una solicitud Pending creada a las 10:00 con caducidad de 1 h
  Cuando se aprueba a las 10:30
  Entonces pasa a Executing y después puede pasar a Succeeded, Failed o Interrupted

Escenario: transición prohibida
  Dado una solicitud Rejected
  Cuando se intenta aprobar, rechazar o cancelar
  Entonces el dominio lanza ApprovalNotPendingException y no cambia

Escenario: caducada
  Dado una solicitud Pending creada a las 10:00
  Cuando se intenta aprobar a las 11:00:01
  Entonces el dominio lanza ApprovalExpiredException y la solicitud queda Expired

Escenario: huella de parámetros estable
  Dado {"b":1,"a":"x"} y {"a":"x","b":1.0}
  Cuando se calcula ParamsHash
  Entonces los dos dan el mismo hash, y {"a":"y","b":1} da otro

Escenario: resultado tardío de una interrumpida
  Dado una solicitud Interrupted
  Cuando llega el resultado Succeeded de su ejecución
  Entonces pasa a Succeeded; y una Rejected no admite ese paso

Escenario: Failed lleva su código
  Cuando una ejecución termina en Failed sin código
  Entonces el dominio lo rechaza
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla completa de transiciones permitidas y prohibidas; caducidad en el límite exacto con `TimeProvider` falso; propiedad (CsCheck): reordenar claves y cambiar la representación numérica no cambia el hash, cambiar un valor sí |
| Arquitectura | `Approvals.Domain` sin EF Core ni ASP.NET Core |

## Notas de diseño
- Canonicalización propia de RFC 8785 sobre `System.Text.Json` (sin dependencias nuevas) **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
