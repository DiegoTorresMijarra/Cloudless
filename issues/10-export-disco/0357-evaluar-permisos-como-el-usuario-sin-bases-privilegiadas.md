---
id: 0357
titulo: Evaluar read e history como el usuario sin bases privilegiadas para el export del PC
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0041, ADR-0023, ADR-0025]
depende_de: [0077, 0094]
estado: pendiente
---

## Contexto
Decisión del usuario: el dueño de un PC exporta solo lo que puede leer; los admins no tienen permiso especial de export y las bases del superadmin solo valen en Sesión `Pwa`. Ver [authorization.md §17.1](../../docs/modules/authorization.md#171-evaluar-como-el-usuario-sin-bases-privilegiadas).

## Alcance
- `AuthorizeAsUserAsync` y `AuthorizeManyAsUserAsync` en `IAuthorizationQueries`: solo `read` e `history`; propiedad y ACL, sin `Superadmin` ni `AdminAssignment`; usuario no `Active` → `Denied(UserInactive)`.
- Valor nuevo `Denied(UserInactive)` en `DenialReason` (aditivo).
- Evaluación en lote con la de 0094. La clave de la caché lleva el **modo** (`AsUserWithoutBases`), así que nunca se mezcla con la evaluación de la Sesión `Pwa` del mismo usuario; en trabajos sin petición HTTP, el ámbito de la caché es un nivel del recorrido.
- Test de arquitectura: solo Replication la usa.

## Fuera de alcance
- Los endpoints que la usan (0375–0377).

## Criterios de aceptación
```gherkin
Escenario: propietario
  Dado "ana" propietaria del Espacio "Fotos"
  Cuando se evalúa read como ana sobre una carpeta de "Fotos"
  Entonces Allowed

Escenario: permiso denegado, admin asignado
  Dado "marta" admin asignada del Espacio de "ana", sin ACE
  Cuando se evalúa read como marta sobre una carpeta de ese Espacio
  Entonces Denied, aunque en su Sesión Pwa sí pudiera leerla

Escenario: permiso denegado, superadmin
  Dado el superadmin sin ACE en el Espacio de "ana"
  Cuando se evalúa read como él
  Entonces Denied y no se audita storage.superadmin.access

Escenario: deny en una subcarpeta
  Dada una ACE de "luis" con allow read en "Compartida" y deny read en "Compartida/Privado"
  Cuando se evalúan en lote las dos carpetas como luis
  Entonces la primera Allowed y la segunda Denied

Escenario: caché separada por modo
  Dado el superadmin, que en su Sesión Pwa puede leer el Espacio de "ana"
  Cuando en la misma petición se evalúa antes su Sesión Pwa y después AuthorizeAsUserAsync
  Entonces la segunda devuelve Denied sin reutilizar la decisión cacheada

Escenario: usuario desactivado
  Cuando se evalúa como un usuario desactivado
  Entonces Denied(UserInactive)

Escenario: error, acción no admitida
  Cuando se pide write
  Entonces lanza ArgumentException
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Filas nuevas en la tabla de verdad (usuario sin bases) y propiedad: AuthorizeAsUser ⊆ evaluación del mismo usuario en Pwa |
| Arquitectura | Solo Replication la referencia |

## Notas de diseño
- Equivale a la evaluación de un Dispositivo del usuario dentro de sus `DeviceRoot`, sin el filtro de alcance.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
