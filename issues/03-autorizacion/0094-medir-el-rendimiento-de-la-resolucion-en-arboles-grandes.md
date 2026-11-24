---
id: 0094
titulo: Medir el rendimiento de la resolución en árboles grandes y autorizar en lote
epica: E3 Autorización
tipo: test
tamaño: M
adrs: [ADR-0007, ADR-0017]
depende_de: [0078, 0085, 0086, 0092]
estado: pendiente
---

## Contexto
ADR-0007 avisa de que hay que cuidar el rendimiento en árboles grandes. Decisión del usuario: caché solo por petición; una caché global solo si la medición no cumple los objetivos ([Q56](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Este issue mide y añade la autorización en lote que necesitan los listados (E5). Ver [authorization.md §11](../../docs/modules/authorization.md#11-estrategia-de-tests-adr-0017).

## Alcance
- `IAuthorizationQueries.AuthorizeManyAsync` (interfaz de 0086) con implementación real: comparte grupos, asignación y caché, y lee los ancestros de todos los Nodos con una sola llamada a `IStorageQueries.GetAncestorIdsManyAsync` (método nuevo y aditivo en `Storage.Contracts`, implementado en Storage) y la ACL con una sola consulta.
- Banco de pruebas en `tests/Integration` con el rasgo `Category=Performance`. **Criterio para la implementación**: estos tests se **omiten** (skip) salvo que exista la variable de entorno `DC_RUN_PERFORMANCE=1`, porque la CI actual ejecuta `tests/Integration` sin filtro y no se edita `ci.yml` aquí. En local: `DC_RUN_PERFORMANCE=1 dotnet test tests/Integration --filter Category=Performance`. Datos: Espacio con 100 000 Nodos, profundidad 128, 10 000 ACEs y 50 grupos.
- Objetivos de [Q56](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (**decisión del usuario**): `AuthorizeAsync` p95 ≤ 10 ms; `AuthorizeManyAsync` de 500 hijos p95 ≤ 100 ms. Número de consultas SQL por evaluación sin caché ≤ 6 (decisión local).
- Informe con las mediciones en el PR y en la fila de Q56.

## Fuera de alcance
- Caché global (solo si las mediciones la justifican, decisión del usuario). Filtrar listados (Q55, E5).

## Criterios de aceptación
```gherkin
Escenario: el lote coincide con las decisiones individuales
  Dado 500 hijos de una carpeta con ACEs y marcas variadas
  Cuando se llama a AuthorizeManyAsync con read para "pablo"
  Entonces cada decisión coincide con AuthorizeAsync para ese Nodo

Escenario: rendimiento de una evaluación
  Dado el árbol de prueba
  Cuando se evalúan 10 000 decisiones aleatorias sin caché
  Entonces el p95 es de 10 ms o menos y ninguna evaluación hace más de 6 consultas SQL

Escenario: rendimiento del lote
  Dado el árbol de prueba
  Cuando se autorizan en lote 500 hijos de una carpeta a profundidad 120
  Entonces el p95 es de 100 ms o menos

Escenario: la caché por petición evita consultas repetidas
  Dado una petición que autoriza dos veces la misma acción sobre el mismo Nodo
  Cuando se cuentan las consultas
  Entonces la segunda no hace ninguna

Escenario: fuera de la CI por defecto
  Dado la variable DC_RUN_PERFORMANCE sin definir
  Cuando se ejecuta dotnet test tests/Integration
  Entonces los tests de rendimiento aparecen como omitidos

Escenario: permiso denegado en lote
  Dado un Token de "pablo" con ScopeNodeIds ["Fotos"]
  Cuando se autorizan en lote Nodos de "Fotos" y de "Docs"
  Entonces los de "Docs" son Denied con OutOfTokenScope sin consultar la ACL
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Caso de `AuthorizeManyAsync` añadido a la suite `AuthorizationServiceContract` de 0092 (dependencia), coherente con `AuthorizeAsync` Nodo a Nodo |
| Integración | Lote frente a individual; `GetAncestorIdsManyAsync` frente a `GetAncestorIdsAsync` |
| Integración (rendimiento) | Mediciones con percentiles y recuento de consultas (interceptor de EF Core o `pg_stat_statements`) |

## Notas de diseño
- Si un objetivo no se cumple, no se añade caché global en este issue: se anota la medición en Q56 y se propone la opción al usuario.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
