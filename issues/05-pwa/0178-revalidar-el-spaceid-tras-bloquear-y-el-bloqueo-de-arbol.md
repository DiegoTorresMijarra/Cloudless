---
id: 0178
titulo: Leer el Espacio de un Nodo tras bloquearlo y revalidar el bloqueo de árbol
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0006, ADR-0017]
depende_de: [0053, 0061, 0062, 0068, 0101]
estado: pendiente
---

## Contexto
Hasta E5, el Espacio de un Nodo era inmutable, así que Storage leía su `SpaceId` sin bloquear y con él tomaba `LockTreeAsync` y elegía el contador de uso. Mover entre Espacios ([Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), 0143) lo hace mutable. Una operación que lea el `SpaceId` antiguo bloquearía el árbol del Espacio equivocado y no se serializaría con otra que ya trabaja en el Espacio nuevo, o cargaría el contador equivocado. La revisión independiente del PR #12 lo marcó como bloqueante (B5) y pidió separarlo de 0143 (N8). Ver [storage.md §12.11](../../docs/modules/storage.md#1211-revalidación-del-espacio-tras-bloquear-revisión-del-pr-12-b5) y el «Requisito» de [§12.1](../../docs/modules/storage.md#121-mover-nodos-entre-espacios-q38).

**Orden**: se creó en la revisión con el número siguiente libre, pero se implementa **antes que 0143** (fase B de `implementacion-local-e5.md`). 0143 y 0173 lo indican en sus notas, porque las dependencias declaradas solo apuntan a números menores.

## Alcance
- **Revalidación del bloqueo de árbol** (regla general de storage.md §12.11): leer el `SpaceId` sin bloquear, *savepoint*, `LockTreeAsync(spaceId)`, bloqueo de los Nodos, comprobación de que su `SpaceId` coincide; si no, vuelta al *savepoint* y reintento con el `SpaceId` nuevo, hasta `TreeLockRevalidationAttempts` (3); agotados, `Busy` reintentable (`503 storage_busy`). El bloqueo consultivo de `LockTreeAsync` se toma de forma que la vuelta al *savepoint* lo libere (o se libera explícitamente).
- Aplicarla en: mover dentro de un Espacio (origen y destino), enviar a la papelera (`TrashNode`, `TrashFileUnderAsync`), restaurar desde la papelera, purgar (manual, vaciado y caducidad) y la eliminación de un Espacio. Mover entre Espacios la usa en 0143.
- **Leer el `SpaceId` después de bloquear** en todo camino que carga o descarga un contador: `CommitVersion`, restaurar una Versión, borrar una Versión, retención, purga y `ReserveQuotaAsync`.
- Ganchos de prueba para pausar entre la lectura del `SpaceId` y los bloqueos.

## Fuera de alcance
- El movimiento entre Espacios en sí (0143). Los intercalados completos con el movimiento (0173).

## Criterios de aceptación
```gherkin
Escenario: la papelera revalida el Espacio
  Dado un envío a la papelera de "Viajes/2024" pausado tras leer su SpaceId (A) y una prueba que, entre medias, cambia el SpaceId de "Viajes" y su subárbol a B con una actualización directa del harness (simulando un movimiento entre Espacios)
  Cuando se reanuda
  Entonces la operación detecta que el SpaceId no es A, vuelve al savepoint, bloquea el árbol de B y termina con "2024" en la papelera

Escenario: un alta de Versión carga el contador del Espacio actual
  Dado un CommitVersion sobre "Viajes/a.jpg" pausado antes de bloquear el File y el subárbol pasado de A a B por el harness, con los contadores ajustados
  Cuando se reanuda
  Entonces los bytes se suman a UsageCounter(Space, B) y no a A, y RecomputeUsage no corrige nada

Escenario: error, el Espacio cambia en cada intento
  Dado un harness que cambia el SpaceId del Nodo antes de cada intento
  Cuando se envía a la papelera
  Entonces tras 3 intentos responde 503 storage_busy con Retry-After y nada cambia

Escenario: sin regresión dentro de un Espacio
  Dado las suites de 0053, 0061, 0062, 0068 y 0101
  Cuando se ejecutan con la revalidación activa
  Entonces siguen en verde

Escenario: permiso denegado, la autorización no cambia
  Dado "pablo" sin delete sobre "Viajes"
  Cuando intenta enviarlo a la papelera
  Entonces responde 403 node_action_denied (o 404 si no tiene read) antes de tomar ningún bloqueo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los escenarios con PostgreSQL, ganchos de pausa y un harness que cambia el `SpaceId`; las suites de E2 y E4 afectadas siguen en verde |

## Notas de diseño
- El harness simula el movimiento entre Espacios porque 0143 todavía no existe al implementar este issue; 0173 repite los casos con el movimiento real.
- `TreeLockRevalidationAttempts` es configuración (storage.md §12.9).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
