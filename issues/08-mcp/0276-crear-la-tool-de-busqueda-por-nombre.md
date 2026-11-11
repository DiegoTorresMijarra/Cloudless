---
id: 0276
titulo: Crear la tool search_files sobre la búsqueda por nombre con límites de coste
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0009, ADR-0007]
depende_de: [0140, 0275]
estado: pendiente
---

## Contexto
La búsqueda por nombre de E5 ([storage.md §12.3](../../docs/modules/storage.md#123-búsqueda-por-nombre)) es la base de `search_files`. Es una tool cara: lleva el límite de coste de 0266 y una página más pequeña. Ver [mcp.md §4.1](../../docs/modules/mcp.md#41-consulta).

## Alcance
- Tool `search_files(nodeId, query, cursor?, limit?)` con `limit` ≤ 50, sobre el caso de uso de búsqueda de E5 (`SearchMaxScan`, filtrado por `read`, rutas recortadas, cursor opaco).
- Clase de coste «cara».

## Fuera de alcance
- Búsqueda por contenido (no existe en el MVP).

## Criterios de aceptación
```gherkin
Escenario: buscar en el alcance
  Dado un Token de "ana" con alcance [Casa/Fotos] y los ficheros "playa.jpg" y "playa2.jpg" bajo "Fotos/2024"
  Cuando llama a search_files sobre "Fotos" con query "playa"
  Entonces recibe los dos con su ruta desde "Fotos"

Escenario: no aparece lo que no puede leer
  Dado "Fotos/Privado/playa3.jpg" sin read para "ana"
  Cuando busca "playa"
  Entonces "playa3.jpg" no aparece

Escenario: base fuera del alcance
  Cuando busca sobre "Casa" (fuera de su alcance)
  Entonces devuelve node_not_found

Escenario: consulta demasiado corta
  Cuando busca "pl"
  Entonces devuelve search_query_too_short con minChars 3

Escenario: límite de página
  Cuando pide limit 500
  Entonces la respuesta tiene como mucho 50 resultados y nextCursor si hay más

Escenario: límite de coste
  Dado ExpensiveCallsPerMinute 1
  Cuando busca dos veces en un minuto
  Entonces la segunda devuelve rate_limited
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Tool con el cliente del SDK, índice trigram real y filtrado |

## Notas de diseño
- Sin cambios en Storage.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
