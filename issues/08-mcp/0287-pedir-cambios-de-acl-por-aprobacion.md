---
id: 0287
titulo: Pedir cambios de ACL por aprobación con la tool set_acl
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0024, ADR-0036, ADR-0023, ADR-0007]
depende_de: [0084, 0272, 0275]
estado: pendiente
---

## Contexto
ADR-0024: `set_acl` nunca se ejecuta directamente; se convierte en una solicitud que aprueba el dueño en la PWA y que se ejecuta con su principal y el `share` limitado (ADR-0023). Para no revelar el directorio de usuarios a la IA, el principal de la ACE solo se resuelve con el aprobador. Ver [mcp.md §4.5](../../docs/modules/mcp.md#45-solo-con-aprobación-fuera-de-banda) y [authorization.md §16.2](../../docs/modules/authorization.md#162-principal-de-una-acción-aprobada-q26).

## Alcance
- Operaciones aprobables `authorization.set_ace` y `authorization.remove_ace` (`ApprovalOnly`) en `Authorization.Application`: `PrepareAsync` comprueba que el Nodo está en el alcance de la IA y le es legible y que las acciones son del catálogo; `DescribeAsync` y `ExecuteAsync` resuelven `{type, name}` con el directorio del aprobador; ejecución con `SetAce` / `RemoveAce`. Huella: (`NodeId`, versión de la ACL).
- Tool `set_acl(nodeId, principal, allow[], deny[] | remove)` que siempre devuelve `approval_required`.

## Fuera de alcance
- Marca «sin herencia» (no se expone a la IA).

## Criterios de aceptación
```gherkin
Escenario: pedir y aprobar
  Dado un Token de IA de "ana" con [read] sobre su carpeta "Casa/Fotos"
  Cuando llama a set_acl con principal {type: group, name: "Familia"} y allow [read]
  Entonces recibe approval_required; al aprobar "ana", el grupo "Familia" tiene read sobre "Fotos", la auditoría authorization.ace.set tiene principal "ana" y Details.approvalId

Escenario: nunca directo
  Dado un cliente con MRTR
  Cuando llama a set_acl
  Entonces no recibe input_required: siempre approval_required

Escenario: Nodo fuera del alcance de la IA
  Cuando pide set_acl sobre una carpeta que "ana" puede compartir pero que no está en el alcance del Token
  Entonces devuelve node_not_found y no se crea solicitud

Escenario: no revela si el usuario existe
  Cuando pide set_acl con principal {type: user, name: "noexiste"}
  Entonces recibe approval_required igual que con un usuario real; el detalle de la PWA muestra «no existe»; al aprobar, termina failed con principal_not_found para "ana" y get_approval da a la IA execution_failed

Escenario: resumen para el aprobador
  Dado una solicitud set_acl para el usuario "pepe" (displayName "Pepe García") con allow [read, share]
  Cuando "ana" abre el detalle
  Entonces ve «pepe» y «Pepe García» resueltos, y share aparece destacado como acción que da poder para compartir

Escenario: share limitado
  Dado "ana" con read y share (sin write) sobre una carpeta de "luis" incluida en el alcance del Token
  Cuando la IA pide allow [read, write] y "ana" lo aprueba
  Entonces termina failed con share_exceeds_own_permissions y no cambia la ACL

Escenario: ACE sobre sí mismo
  Cuando la IA pide una ACE individual para "ana" y "ana" la aprueba
  Entonces termina failed con ace_affects_self

Escenario: la ACL cambió entre medias
  Dado la solicitud creada con la versión 4 de la ACL de "Fotos" y otra edición que la pasa a la 5
  Cuando "ana" aprueba
  Entonces termina failed con approval_target_changed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Operaciones con fakes: preparación con la IA, resolución con el aprobador, reglas de ADR-0023 |
| Integración | Tool y aprobación de extremo a extremo con PostgreSQL |

## Notas de diseño
- **Cambio de Q117** (decisión del usuario del 2026-11-11, [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): aprobar `authorization.set_ace` y `authorization.remove_ace` exige reautenticación con la contraseña; la marca `RequiresReauthentication` y su comprobación las añade [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md), sin cambiar los escenarios de este issue.
- No usa MRTR: depende de 0272 y 0275, no de 0284, para no depender del MRTR de 0283–0284 ni de su spike 0004 por esa vía (revisión del PR #18, N18); el registro de clientes OAuth (0032, a través de 0259) sigue condicionado a S2. Necesita la ejecución de 0300 (excepción de orden, ver 0272).
- Detalle para el aprobador (N5): el principal resuelto con `userName` y `displayName`, o «no existe»; `share` y `admin` destacados si están en `allow`. A la IA, un principal inexistente le llega como `execution_failed`.
- El resumen dice «Dar a «Familia» (grupo) los permisos Ver y descargar sobre «Fotos»» con los nombres saneados; en la PWA se muestra además el principal resuelto.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
