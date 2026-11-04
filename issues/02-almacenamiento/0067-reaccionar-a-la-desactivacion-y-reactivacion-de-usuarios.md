---
id: 0067
titulo: Reaccionar a la desactivación y reactivación de usuarios marcando sus Espacios
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0002, ADR-0007]
depende_de: [0050, 0051]
estado: pendiente
---

## Contexto
E1 desactiva sin borrar y publica `UserDeactivated`; sus Espacios, Nodos y Versiones no se tocan (identity.md §6.9). E2 reacciona para que el admin sepa qué Espacios necesitan una decisión (reasignar o eliminar). Ver [storage.md §6.11](../../docs/modules/storage.md#611-usuarios-desactivados-reacción-y-reasignación).

## Alcance
- Manejadores de `UserDeactivated` y `UserReactivated`: marcan o limpian `OwnerInactiveSince` en los Espacios del usuario (idempotentes); al reactivar, además, `EnsurePersonalSpace` (0051), por si su Espacio personal se reasignó o eliminó.
- `GET /api/spaces?ownerInactive=true` para el admin (filtrado con las reglas de §5.1).
- `ReconcileWithIdentity` ampliado: corrige las marcas según el estado actual de cada propietario.
- Auditoría `storage.space.owner_inactive` (principal Sistema).

## Fuera de alcance
- Reasignación (0069). Cancelar Ejecuciones (E4). Borrado definitivo de usuarios (fuera del MVP, [Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Criterios de aceptación
```gherkin
Escenario: desactivar a la propietaria
  Dado "lucia" propietaria de su Espacio personal y de "Viajes"
  Cuando un admin la desactiva
  Entonces ambos Espacios tienen OwnerInactiveSince, su contenido no cambia y aparecen en GET /api/spaces?ownerInactive=true

Escenario: reactivar
  Dado "lucia" desactivada con sus Espacios marcados
  Cuando se reactiva
  Entonces las marcas desaparecen

Escenario: evento perdido
  Dado "lucia" desactivada sin marcas (el manejador falló)
  Cuando se ejecuta ReconcileWithIdentity
  Entonces sus Espacios quedan marcados

Escenario: permiso denegado en el listado
  Dado "pablo" con rol user
  Cuando llama a GET /api/spaces?ownerInactive=true
  Entonces solo recibe los Espacios en los que tiene read (ninguno de "lucia")

Escenario: una desactivada no opera
  Dado "lucia" desactivada
  Cuando su antiguo Token intenta listar su Espacio
  Entonces recibe 401 (de E1) y nada cambia en Storage

Escenario: reactivar sin Espacio personal
  Dado "lucia" desactivada sin Espacio personal (borrado con el harness)
  Cuando se reactiva
  Entonces su Espacio personal se crea en ese momento, sin esperar a la reconciliación
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejadores idempotentes con fakes |
| Integración | Desactivación y reactivación reales (0033) → marcas; reconciliación |

## Notas de diseño
- No se bloquea la escritura de otros usuarios en esos Espacios (relevante cuando E3 traiga ACL): decisión local.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
