---
id: 0092
titulo: Probar el contrato de IAuthorizationService y sus propiedades contra PostgreSQL
epica: E3 Autorización
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0007, ADR-0002, ADR-0025]
depende_de: [0001, 0078, 0085, 0086]
estado: pendiente
---

## Contexto
ADR-0017 pide suites de contrato por puerto y tablas de verdad para la autorización. `IAuthorizationService` lo usan todos los módulos y sus fakes aparecen en los tests de E1, E2 y siguientes: una suite común garantiza que la implementación real y los fakes se comportan igual. Ver [authorization.md §11](../../docs/modules/authorization.md#11-estrategia-de-tests-adr-0017).

## Alcance
- Suite abstracta `AuthorizationServiceContract` en `tests/Contracts`, el proyecto xUnit que crea el spike 0001 (dependencia): tablas A–D de §5.2, comportamiento de E2 que se conserva (tabla de 0049 salvo la regla 6 y la base `Superadmin` de los Tokens, Sesiones `OAuthClient` y Dispositivos del superadmin, que E3 retira por [Q70](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) y contrato aditivo (`Basis` y los métodos de `IAuthorizationQueries` coherentes con `AuthorizeAsync`). La hereda la implementación real con PostgreSQL; los fakes compartidos de tests heredan una versión reducida (solo propietario, Token y denegado por defecto).
- Test de propiedades de integración: árboles reales en Storage (hasta 128 de profundidad), grupos, ACEs y marcas generados al azar; para cada (principal, acción, Nodo) muestreado, `AuthorizeAsync` coincide con el oráculo de 0075. Los principales muestreados incluyen admins con asignaciones de Espacio y de usuario (Q53), superadmins, y los Tokens, Sesiones `OAuthClient` y Dispositivos de ambos; propiedades adicionales: estos tres nunca obtienen base `AdminAssignment` (revisión del PR #8, ADR-0023) ni base `Superadmin` (Q70, [ADR-0025](../../docs/adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)).
- Test de arquitectura: las implementaciones de `IIdentityQueries` e `IStorageQueries` no dependen de fachadas de Authorization (sin ciclos de constructores en DI); el Host resuelve todos los servicios sin ciclos.

## Fuera de alcance
- Concurrencia (0093). Rendimiento y el caso de contrato de `AuthorizeManyAsync` (0094, que depende de este issue).

## Criterios de aceptación
```gherkin
Escenario: la implementación real cumple el contrato
  Dado la suite AuthorizationServiceContract
  Cuando se ejecuta contra la implementación con PostgreSQL (Testcontainers)
  Entonces todas las filas de las tablas A a D pasan

Escenario: los fakes compartidos no mienten
  Dado el fake de IAuthorizationService que usan los tests de otros módulos
  Cuando se ejecuta la versión reducida de la suite
  Entonces pasa

Escenario: coincidencia con el oráculo
  Dado 200 escenarios aleatorios con semilla registrada
  Cuando se compara AuthorizeAsync con el oráculo para 50 consultas por escenario
  Entonces todas coinciden; si alguna falla, el test imprime la semilla y el contraejemplo reducido

Escenario: contrato aditivo coherente
  Dado cualquier principal y Nodo de los escenarios
  Cuando se llama a GetEffectiveActionsAsync de IAuthorizationQueries
  Entonces su resultado coincide con AuthorizeAsync acción a acción

Escenario: permiso denegado por defecto en el contrato
  Dado un principal sin ACEs, sin propiedad y sin asignación
  Cuando se ejecuta cualquier fila de la suite para él
  Entonces la decisión es Denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | `AuthorizationServiceContract` |
| Integración (propiedades) | CsCheck o FsCheck contra PostgreSQL con el oráculo |
| Arquitectura | Sin ciclos de DI entre Identity, Storage y Authorization |

## Notas de diseño
- `AuthorizeManyAsync` lo implementa 0094, que depende de este issue (número mayor, misma fase C) y añade su caso a esta suite. La suite se ejecuta con `dotnet test tests/Contracts`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
