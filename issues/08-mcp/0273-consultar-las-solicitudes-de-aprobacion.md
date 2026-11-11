---
id: 0273
titulo: Consultar las solicitudes de aprobación: bandeja del dueño, contador y vista del superadmin
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0025]
depende_de: [0139, 0271]
estado: pendiente
---

## Contexto
La bandeja de la PWA lista las solicitudes del usuario con un contador; el superadmin ve las de todos sin poder decidir. El detalle muestra el estado **actual** de los objetivos con los permisos del aprobador, para que vea lo que va a pasar. Ver [approvals.md §5 y §10](../../docs/modules/approvals.md#10-api-rest).

## Alcance
- `GET /api/approvals` (`status`, `scope=mine|all`, cursor opaco con `IDataProtector` como los de E5), `GET /api/approvals/summary` y `GET /api/approvals/{id}` con `ETag`.
- El detalle llama a `DescribeAsync` de la operación con el principal del aprobador (rutas recortadas como las migas, Q55) y devuelve `paramsHash`, `version` y `canDecide`.
- Solo Sesión `Pwa`; `scope=all` solo superadmin. La lectura por el superadmin de solicitudes ajenas se audita `approvals.superadmin.access`, agregado (N17).
- El detalle devuelve `viewHash`, `aiText` y `similarInterrupted` (N5, N6, N7).
- Lectura de una solicitud caducada al vuelo: se muestra como `Expired` aunque el trabajo de 0274 no haya pasado.

## Fuera de alcance
- Pantalla (0292). Consulta desde la IA (0286).

## Criterios de aceptación
```gherkin
Escenario: bandeja del dueño
  Dado 2 solicitudes pendientes y 1 rechazada de la IA de "ana" y 1 pendiente de la de "luis"
  Cuando "ana" pide GET /api/approvals?status=pending
  Entonces recibe sus 2 pendientes ordenadas por caducidad, y GET /api/approvals/summary devuelve {pending: 2}

Escenario: detalle con el estado actual
  Dado una solicitud de enviar a la papelera "Fotos/2024" y que después se añadieron 3 ficheros
  Cuando "ana" pide el detalle
  Entonces view muestra la carpeta con su recuento actual, y la respuesta trae paramsHash, version en ETag y canDecide true

Escenario: solicitud ajena
  Cuando "ana" pide el detalle de una solicitud de "luis"
  Entonces responde 404 approval_not_found

Escenario: superadmin
  Cuando el superadmin pide GET /api/approvals?scope=all y el detalle de una de "luis"
  Entonces las ve con el dueño y canDecide false, y se audita approvals.superadmin.access (agregado)

Escenario: texto de la IA aparte
  Dado una solicitud cuyo PrepareAsync devolvió aiText [{label: "Nombre del Job", value: "Copia «urgente»"}]
  Cuando "ana" pide el detalle
  Entonces aiText viene aparte del summary, y el summary no contiene "urgente"

Escenario: scope=all sin ser superadmin
  Cuando "ana" pide GET /api/approvals?scope=all
  Entonces responde 403 superadmin_required

Escenario: Token de IA
  Dado un Token de IA de "ana"
  Cuando pide GET /api/approvals
  Entonces responde 403 interactive_session_required

Escenario: caducada sin trabajo
  Dado una solicitud Pending vencida hace 1 minuto y el trabajo de caducidad parado
  Cuando "ana" pide el detalle
  Entonces aparece con status expired y canDecide false

Escenario: cursor manipulado
  Cuando "ana" envía un cursor modificado
  Entonces responde 400 invalid_cursor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Visibilidad (dueño, otro usuario, admin, superadmin), `canDecide`, caducidad al vuelo |
| Integración | Endpoints con PostgreSQL, paginación y cursor |

## Notas de diseño
- El detalle no ejecuta nada: `DescribeAsync` solo lee.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
