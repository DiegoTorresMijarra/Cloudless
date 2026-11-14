---
id: 0317
titulo: Avisar al dueño de las aprobaciones pendientes y de su resultado cuando no lo decidió él
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0020, ADR-0038]
depende_de: [0274, 0305, 0316]
estado: pendiente
---

## Contexto
Decisión del usuario: avisar de las aprobaciones pendientes y de su resultado; nunca aprobar desde el mensaje (ADR-0020). Ver [notifications.md §2.1](../../docs/modules/notifications.md#21-tipos) y [approvals.md §14](../../docs/modules/approvals.md#14-ampliaciones-de-e9).

## Alcance
- Manejadores `IApprovalsEventHandler<ApprovalRequested>` → `approval.pending` (agregado por usuario en ventanas de 5 min; caducidad de la entrega ≤ `ExpiresAt` de la solicitud; urgencia alta).
- `ApprovalDecided` con `DecidedBySuperadmin = true` o `Status = Interrupted`, y `ApprovalExpired` → `approval.result`. Los demás resultados no avisan.
- Cambio en Approvals: `MarkInterruptedApprovals` publica `ApprovalDecided` con `Status = Interrupted`.
- Etiqueta de la operación del catálogo cerrado; enlace `approval`.

## Fuera de alcance
- Bandeja de aprobaciones (0292, sin cambios).

## Criterios de aceptación
```gherkin
Escenario: solicitud pendiente
  Dado un Token de IA de "ana" que pide storage.trash_node
  Cuando se publica ApprovalRequested
  Entonces "ana" recibe «Una IA pide «enviar a la papelera»…» con enlace a /approvals/{id}, sin nombres de Nodos, sin RequesterLabel ni aiText

Escenario: el aviso no permite aprobar
  Cuando se envía por webhook o Web Push
  Entonces el mensaje no lleva acciones ni ningún token, y el enlace solo abre la PWA

Escenario: rechazo del superadmin
  Cuando el superadmin rechaza una solicitud de "ana" (Q113)
  Entonces "ana" recibe approval.result «El superadmin rechazó una solicitud de tu IA»

Escenario: la decisión propia no avisa
  Cuando "ana" rechaza o aprueba su solicitud
  Entonces no se crea ningún aviso

Escenario: interrumpida
  Dada una solicitud Executing de una instancia que murió
  Cuando MarkInterruptedApprovals la marca
  Entonces se publica ApprovalDecided(Interrupted) y "ana" recibe «No sabemos si se completó…»

Escenario: permiso denegado, solo al dueño
  Dado "luis", admin gestor de "ana", y el superadmin
  Cuando se publica ApprovalRequested de "ana"
  Entonces ninguno de los dos recibe aviso

Escenario: error, operación sin etiqueta
  Dado una operación nueva sin etiqueta en el catálogo
  Cuando se avisa
  Entonces el texto dice «una operación» y el manejador no falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla evento × estado × quién decidió → aviso o nada |
| Integración | Publicación de `Interrupted` al arrancar con una fila `Executing` de otra instancia |

## Notas de diseño
- Agregado: «Tienes {n} solicitudes de aprobación pendientes» con enlace `approvals`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
