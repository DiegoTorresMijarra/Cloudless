---
id: 0176
titulo: Medir el rendimiento de los listados filtrados, las migas, la búsqueda y la preparación del ZIP
epica: E5 PWA
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0017]
depende_de: [0094, 0140, 0142]
estado: pendiente
---

## Contexto
Q55 se resolvió filtrando y recortando, con la advertencia de vigilar el rendimiento con la medición de 0094. Objetivo único del listado (revisión del PR #12, N9, **propuesta local**): `ListChildren` de 500 hijos p95 ≤ 150 ms de extremo a extremo, que incluye los ≤ 100 ms p95 de `AuthorizeManyAsync` de 0094 (objetivo de E3 sobre una parte del camino). E5 añade la búsqueda con índice trigram y la preparación del ZIP, que recorren subárboles autorizando por lotes. Si no se cumplen los objetivos se reabre [Q56](../../docs/research/05-preguntas-resueltas.md#q56) (caché global). Ver [storage.md §12.2](../../docs/modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55).

## Alcance
- Banco en `tests/Integration` con `Category=Performance` (omitido salvo `DC_RUN_PERFORMANCE=1`, como 0094) sobre los datos de 0094 (Espacio de 100 000 Nodos, profundidad 128, 10 000 ACEs, 50 grupos).
- Objetivos (**propuesta local**): `ListChildren` de 500 hijos con evaluación por hijo (usuario por ACL) p95 ≤ 150 ms y con el atajo por base p95 ≤ 50 ms; `GetNode` con migas de profundidad 64 p95 ≤ 50 ms; búsqueda de 3 caracteres en el Espacio entero, primera página, p95 ≤ 300 ms; preparación de un ZIP de 10 000 ficheros ≤ 5 s.
- Informe en el PR y en la fila de Q56.

## Fuera de alcance
- Caché global (solo si la medición lo justifica, Q56).

## Criterios de aceptación
```gherkin
Escenario: listado filtrado dentro del objetivo
  Dado el banco de datos de 0094 y un usuario con acceso solo por ACL
  Cuando se mide ListChildren de una carpeta de 500 hijos 200 veces
  Entonces el p95 es ≤ 150 ms o el test falla con el valor medido

Escenario: búsqueda con el índice
  Dado el mismo banco
  Cuando se mide la búsqueda "fot" en la raíz del Espacio
  Entonces el p95 de la primera página es ≤ 300 ms y el índice trigram es utilizable por la consulta (plan con `enable_seqscan = off`; Q143)

Escenario: error, objetivo incumplido
  Dado una medición que supera algún objetivo
  Cuando termina el banco
  Entonces el informe lo marca y se abre una pregunta en el handoff (reabrir Q56) en lugar de cambiar los objetivos

Escenario: permiso denegado, los atajos no saltan la autorización
  Dado un Token con scope en una subcarpeta
  Cuando se mide ListChildren de su carpeta raíz de scope
  Entonces todos los hijos devueltos están en su scope (comprobado en el propio banco)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración (rendimiento) | Los escenarios, solo con `DC_RUN_PERFORMANCE=1` |

## Notas de diseño
- Mismo criterio de omisión que 0094 para no alargar la CI.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
