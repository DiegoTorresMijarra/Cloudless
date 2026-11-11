---
id: 0291
titulo: Preparar la aprobación de la réplica para E10/E11 y blindar el catálogo de tools sensibles
epica: E8 MCP
tipo: test
tamaño: S
adrs: [ADR-0024, ADR-0036, ADR-0015]
depende_de: [0287, 0288, 0289, 0290]
estado: pendiente
---

## Contexto
`configure_replication` depende de E10/E11: E8 deja el hueco y la aprobación preparados, pero la tool la añaden esas épicas (decisión del usuario). Además, ninguna tool sensible puede tener un camino de ejecución directa (ADR-0024). Ver [mcp.md §4.5](../../docs/modules/mcp.md#45-solo-con-aprobación-fuera-de-banda).

## Alcance
- Constante `replication.configure` reservada en `Approvals.Contracts` y documentación en el código de cómo la registrará el módulo Replication (sin implementación).
- Test de arquitectura y de catálogo: toda tool marcada `[ApprovalOnly]` y las de la lista cerrada (`manage_user`, `set_acl`, `issue_token`, `configure_replication`, `create_backup_job`, `update_backup_job`, `delete_backup_job`, `cancel_backup_run`) solo llama a `IApprovalsFacade.RequestAsync`; ninguna llama a casos de uso de otros módulos.
- Test de registro: cada operación `ApprovalOnly` registrada tiene su tool, y viceversa (salvo `replication.configure`, que no tiene ninguna de las dos en E8).

## Fuera de alcance
- La tool y la operación de réplica (E10/E11).

## Criterios de aceptación
```gherkin
Escenario: catálogo blindado
  Dado el catálogo de E8
  Cuando se ejecutan los tests
  Entonces pasan y ninguna tool sensible referencia un caso de uso distinto de RequestAsync

Escenario: una tool sensible con ejecución directa
  Dado una tool [ApprovalOnly] de prueba que llama a SetAce (fixture)
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan nombrando la tool

Escenario: configure_replication aún no existe
  Cuando un cliente llama a configure_replication
  Entonces recibe el error JSON-RPC de tool desconocida y no se crea ninguna solicitud

Escenario: permiso denegado: una tool sensible no ejecuta aunque la IA tenga el permiso
  Dado una Sesión OAuthClient de "ana", propietaria de "Casa", con concesión [Casa] y [read, write, delete]
  Cuando llama a set_acl, issue_token, manage_user, create_backup_job, update_backup_job, delete_backup_job o cancel_backup_run con argumentos válidos
  Entonces cada una devuelve approval_required, ninguna cambia nada y ninguna entrada de auditoría de los módulos aparece antes de aprobar

Escenario: operación sin tool
  Dado una operación ApprovalOnly registrada sin tool (fixture)
  Cuando se ejecuta el test de registro
  Entonces falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Arquitectura | Reglas de dependencia de las tools sensibles |
| Integración | Catálogo y registro de operaciones |

## Notas de diseño
- E10/E11 solo tendrán que registrar su `IApprovalOperation` y añadir la tool con `[ApprovalOnly]`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
