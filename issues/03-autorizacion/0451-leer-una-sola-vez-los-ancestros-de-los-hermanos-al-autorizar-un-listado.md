---
id: 0451
titulo: Leer una sola vez los ancestros de los hermanos al autorizar un listado
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0017]
depende_de: [0094, 0139, 0176]
estado: pendiente
---

## Contexto
[Q143](../../docs/research/05-preguntas-resueltas.md#q143): `ListChildren` de 500 hijos para quien accede por ACL queda al límite del objetivo (p95 154 y 140 ms frente a 150, medición de 0176). De una petición de 94 ms, 60 son `GetAncestorIdsManyAsync` sobre los 500 hijos, que `ReadPwaFactsManyAsync` ejecuta dos veces a propósito: antes y después de leer las ACLs, para detectar un movimiento entre las dos lecturas ([authorization.md §5.4](../../docs/modules/authorization.md)). Con un Token se ejecuta tres veces. Los hermanos comparten todos los ancestros salvo ellos mismos, así que se lee 500 veces el mismo camino.

## Alcance
- Leer el camino de cada padre distinto una sola vez por lectura y componer el de cada hijo anteponiéndolo.
- Conservar la recomprobación: un hijo que cambia de padre, o un ancestro que se mueve, entre las dos lecturas se detecta y se vuelve a leer, igual que hoy.
- El mismo resultado para Nodos de padres distintos (búsqueda, ZIP, papelera).

## Fuera de alcance
- Caché global o entre peticiones (Q56 sigue vigente: solo por petición).
- Cambiar los objetivos de 0094 o de 0176.

## Criterios de aceptación
```gherkin
Escenario: listado filtrado con margen
  Dado el banco de 0176 y un usuario con acceso solo por ACL
  Cuando se mide ListChildren de una carpeta de 500 hijos 200 veces, en dos ejecuciones
  Entonces el p95 es ≤ 150 ms en las dos y el informe compara las cifras con las de 0176

Escenario: permiso denegado, la decisión no cambia
  Dado un árbol con ACEs, denegaciones y cortes de herencia en distintos niveles
  Cuando se autorizan los mismos Nodos en lote y uno a uno
  Entonces las dos decisiones coinciden para cada Nodo, incluidos los denegados

Escenario: caso límite, movimiento entre las dos lecturas
  Dado un listado que ya ha leído los caminos
  Cuando un hijo cambia de carpeta, o se mueve un ancestro común, antes de la segunda lectura
  Entonces los Nodos afectados se vuelven a leer y ninguno se autoriza con el camino antiguo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Composición de caminos y repetición de los que cambian |
| Integración | Equivalencia entre lote y uno a uno, y los intercalados con un movimiento, con PostgreSQL real |
| Integración (rendimiento) | Bancos de 0094 y 0176, solo con `DC_RUN_PERFORMANCE=1` |

## Notas de diseño
- `IStorageQueries.GetAncestorIdsManyAsync` (Storage) y `AccessFactsReader.ReadPwaFactsManyAsync` (Authorization). Si basta con reescribir la consulta sin cambiar la firma, mejor.
- El padre de cada Nodo y el camino de ese padre tienen que salir de la misma instantánea; con dos sentencias sueltas podría componerse un camino que nunca existió.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
