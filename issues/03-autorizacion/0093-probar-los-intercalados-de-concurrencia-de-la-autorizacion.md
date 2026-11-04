---
id: 0093
titulo: Probar los intercalados de concurrencia de la autorización
epica: E3 Autorización
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0007, ADR-0006]
depende_de: [0082, 0083, 0085]
estado: pendiente
---

## Contexto
Una decisión de autorización combina datos de tres módulos leídos en transacciones distintas. authorization.md §5.4 y §7.10 fijan las garantías: la decisión corresponde a un estado que existió, una revocación se aplica en la siguiente evaluación y Authorization no participa en el orden de bloqueos de Storage. Este issue las prueba con intercalados deterministas. Ver [authorization.md §7.10](../../docs/modules/authorization.md#710-concurrencia-y-orden-de-bloqueos).

## Alcance
- Ganchos de prueba (solo en tests) en el evaluador para detenerse entre la primera lectura de ancestros, la instantánea de la ACL y la segunda lectura, y en los casos de uso mutadores entre la lectura previa y el commit.
- Escenarios de la tabla de §7.10: conceder/revocar durante la evaluación; mover durante la evaluación (reintento y agotamiento con `503 authorization_busy`); mover un Nodo con la marca mientras se corta o restablece otra; quitar de un grupo mientras se concede con ese grupo; borrar un grupo mientras se añade un miembro; retirar una asignación mientras el admin opera; cambiar el propietario durante la evaluación. Los intercalados propios de la edición de la ACL (dos `SetAce`, borrar un grupo mientras se le concede una ACE, mover durante `SetAce`) los prueba 0097.
- Comprobación de que ninguna operación de Authorization deja una transacción abierta mientras llama a `IStorageQueries` o `IIdentityQueries`, salvo la doble lectura antes del commit de §7.1 (paso 4).

## Fuera de alcance
- Rendimiento (0094). Riesgo residual ABA (documentado, sin test).

## Criterios de aceptación
```gherkin
Escenario: mover durante la evaluación no mezcla estados
  Dado "Fotos/2026", una ACE de "pablo" en "Fotos" con Deny = read, la carpeta "Privado" sin ACEs y la evaluación de read de "pablo" sobre "Fotos/2026" detenida tras la primera lectura de ancestros
  Cuando "lucia" mueve "2026" bajo "Privado", cambia la ACE de "pablo" en "Fotos" a Allow = read y la evaluación continúa
  Entonces la evaluación detecta el cambio de ancestros, repite con el camino nuevo y devuelve Denied (nunca Allowed: "2026" no estuvo bajo "Fotos" con esa ACE)

Escenario: el movimiento continuo agota los reintentos
  Dado AncestorRecheckAttempts = 3 y un Nodo que se mueve entre cada lectura
  Cuando se evalúa con GET /api/nodes/{id}
  Entonces responde 503 authorization_busy con Retry-After

Escenario: revocar mientras se evalúa
  Dado la evaluación de "pablo" detenida antes de la instantánea y una revocación confirmada en ese momento
  Cuando la evaluación continúa
  Entonces devuelve Denied, y si la revocación se confirma después de la instantánea, Allowed, sin estados intermedios

Escenario: quitar de un grupo mientras se concede con él
  Dado "pablo" con share en "Fotos" solo por "Familia", detenido dentro de SetAce
  Cuando el superadmin lo quita de "Familia" y SetAce continúa
  Entonces una de las dos transacciones se repite y el resultado final equivale a un orden serie válido

Escenario: borrar un grupo mientras se añade un miembro
  Dado el superadmin detenido dentro de AddGroupMember para "Primos"
  Cuando otro superadmin borra "Primos" con confirm y AddGroupMember continúa
  Entonces AddGroupMember responde 404 group_not_found y no queda ningún miembro de "Primos"

Escenario: permiso denegado tras retirar la asignación a mitad de una secuencia
  Dado "marta" asignada al Espacio "Lucía" que lee "Fotos" con éxito
  Cuando el superadmin retira la asignación y "marta" repite la lectura
  Entonces la segunda lectura responde 403 node_action_denied

Escenario: sin transacciones abiertas durante las llamadas a otros módulos
  Dado un fake de IStorageQueries que comprueba si hay una transacción de Authorization abierta en el ámbito
  Cuando se ejecutan todos los casos de uso mutadores
  Entonces ninguna llamada ocurre con la transacción abierta salvo la doble lectura de ancestros y propietario antes del commit
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Intercalados con barreras (`SemaphoreSlim`) y PostgreSQL real; cada escenario repetido 20 veces sin `500` |

## Notas de diseño
- Los ganchos se registran solo en el ensamblado de tests (interfaz interna con implementación vacía en producción).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
