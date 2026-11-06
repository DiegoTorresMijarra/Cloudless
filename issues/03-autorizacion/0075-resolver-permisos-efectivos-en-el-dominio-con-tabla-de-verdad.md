---
id: 0075
titulo: Resolver los permisos efectivos en el dominio con tablas de verdad y un oráculo
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0017, ADR-0023, ADR-0025]
depende_de: [0074]
estado: pendiente
---

## Contexto
El corazón de E3 es el algoritmo de ADR-0007 con las decisiones del usuario: filtros de Tokens, Dispositivos y clientes OAuth; superadmin; propietario inmune a `deny`; admin asignado; ACL heredable con «lo individual sobrescribe a lo de grupo», unión de grupos con «`deny` gana» y marca «sin herencia». Este issue lo implementa como función pura del dominio, sin E/S, para probarlo con tablas de verdad y propiedades (ADR-0017). Ver [authorization.md §5.1 y §5.2](../../docs/modules/authorization.md#51-pasos).

## Alcance
- `AccessEvaluator.Evaluate(EvaluationInput) → EvaluationResult` en `Authorization.Domain`. La entrada trae hechos ya leídos: tipo de principal, `SessionKind`, rol, scope del Token, si el Nodo está en el alcance del Token o del Dispositivo, propietario del Espacio, si existe la asignación del admin al Espacio y si existe una asignación vigente del admin al propietario actual (rol `user`; Q53, [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)), camino de ancestros (del Nodo a la raíz), marcas «sin herencia» y ACEs del usuario y de sus grupos en ese camino.
- Resultado: `Allowed(Basis)` con `Basis` ∈ `Owner`, `Superadmin`, `AdminAssignment`, `Acl`, o `Denied(Reason)` con `Reason` ∈ `SensitiveActionNotAllowed`, `OutOfTokenScope`, `OutOfDeviceReach`, `NoAce`, `DeniedByAce`, `NotGrantedByAce`, más una **traza** (Nodo de corte, Nodo decisor, ACEs que deciden, si decidió la individual o los grupos) que reutiliza la explicación de 0086.
- `EvaluateAll` que devuelve la decisión de cada acción del catálogo para un mismo Nodo sin repetir el recorrido.
- **Oráculo** de tests: implementación ingenua y literal de ADR-0007 (sube Nodo a Nodo comparando conjuntos), solo en el proyecto de tests.

## Fuera de alcance
- Leer de PostgreSQL, de `IStorageQueries` o de `IIdentityQueries` (0077, 0078). Caché (0077).

## Criterios de aceptación
```gherkin
Escenario: lo individual sobrescribe a lo de grupo en el mismo Nodo
  Dado en "Fotos" una ACE de "pablo" con Allow = read y una de "Familia" (grupo de "pablo") con Deny = read
  Cuando se evalúa read de "pablo" sobre "Fotos"
  Entonces es Allowed con Basis = Acl y la traza indica que decidió la individual

Escenario: entre grupos deny gana
  Dado en "Fotos" una ACE de "Familia" con Allow = read y otra de "Primos" con Deny = read, y "pablo" en ambos
  Cuando se evalúa read de "pablo" sobre "Fotos/2026"
  Entonces es Denied con DeniedByAce

Escenario: el Nodo más cercano decide todas las acciones
  Dado una ACE de "pablo" en "Fotos" con Allow = read y write, y otra en "Fotos/2026" con Allow = read
  Cuando se evalúa write de "pablo" sobre "Fotos/2026/a.jpg"
  Entonces es Denied con NotGrantedByAce

Escenario: la marca sin herencia detiene la búsqueda
  Dado una ACE de "pablo" en la raíz con Allow = read y la marca «sin herencia» en "Fotos" sin ACEs propias
  Cuando se evalúa read de "pablo" sobre "Fotos/2026"
  Entonces es Denied con NoAce y la traza indica el corte en "Fotos"

Escenario: el propietario es inmune a deny
  Dado "lucia" propietaria del Espacio y una ACE de "lucia" en "Fotos" con Deny = todas
  Cuando se evalúa delete de "lucia" sobre "Fotos"
  Entonces es Allowed con Basis = Owner

Escenario: permiso denegado a un Token con una acción sensible
  Dado un Token de "lucia" (propietaria) cuyo scope incluye "Fotos"
  Cuando se evalúa share sobre "Fotos"
  Entonces es Denied con SensitiveActionNotAllowed

Escenario: el Token del superadmin no usa la base Superadmin (Q70)
  Dado el superadmin, sin ACEs en el Espacio "Lucía" del que no es propietario, y un Token suyo con ScopeNodeIds ["Fotos"] y ScopeActions read
  Cuando se evalúa read del Token, de una Sesión OAuthClient y de un Dispositivo del superadmin (con "Fotos" en su alcance) sobre "Fotos"
  Entonces las tres son Denied con NoAce; con una Sesión Pwa del superadmin es Allowed con Basis = Superadmin

Escenario: privado por defecto
  Dado un Espacio sin ACEs y "pablo" con rol user que no es su propietario
  Cuando se evalúa cualquier acción de "pablo" sobre cualquier Nodo del Espacio
  Entonces es Denied con NoAce
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Las cuatro tablas de verdad de authorization.md §5.2 como tests parametrizados, fila a fila, incluida la regla de la tabla A que limita las bases `Superadmin` y `AdminAssignment` a la Sesión `Pwa` |
| Dominio (propiedades) | CsCheck o FsCheck con árboles de hasta 20 niveles, 1–5 grupos y ACEs y marcas aleatorias: coincide con el oráculo; el propietario siempre tiene todo; añadir flags `deny` a una ACE existente, o una ACE sin `allow`, nunca concede; cortar la herencia nunca concede; Token ⊆ usuario ∩ scope; Dispositivo ⊆ usuario; las acciones sensibles nunca se conceden a Token, `OAuthClient` ni `Device`; un principal que no es un usuario en Sesión `Pwa` nunca obtiene base `AdminAssignment` ni `Superadmin` (Q70); el resultado no depende del orden de las ACEs |

## Notas de diseño
- El orden de los pasos es el de authorization.md §5.1: los filtros por tipo de principal van **antes** que el superadmin (como en E2), no después como en la arquitectura §4.
- **La base `AdminAssignment` solo en Sesión `Pwa`** (decisión del usuario en la revisión del PR #8, ADR-0023) es una regla del dominio: `AccessEvaluator` ya recibe el tipo de principal y el `SessionKind`, y el oráculo la aplica igual. Para un Token, una Sesión `OAuthClient` o un Dispositivo de un admin, el paso 6 se salta y decide la ACL.
- **La base `Superadmin` también solo en Sesión `Pwa`** (decisión del usuario en [Q70](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0025](../../docs/adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)): para un Token, una Sesión `OAuthClient` o un Dispositivo del superadmin, el paso 4 se salta y deciden la propiedad y la ACL, igual que para cualquier usuario. El oráculo la aplica igual.
- «Quitar a un usuario de un grupo nunca concede» **no** es una propiedad del modelo (authorization.md §5.3); hay un test que documenta el contraejemplo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
