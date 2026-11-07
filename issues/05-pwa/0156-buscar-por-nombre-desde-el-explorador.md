---
id: 0156
titulo: Buscar por nombre desde el explorador
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0027, ADR-0007]
depende_de: [0140, 0154]
estado: pendiente
---

## Contexto
Decisión del usuario: búsqueda por nombre («contiene») dentro de un Espacio o de una carpeta, con resultados filtrados por `read` (0140). Ver [pwa.md §4](../../docs/modules/pwa.md#4-explorador).

## Alcance
- Campo de búsqueda en la barra de la carpeta: busca en la carpeta abierta (en todo el Espacio desde su raíz), con el mínimo de caracteres de `GET /api/storage/limits` (`searchMinChars`, 3 por defecto; revisión del PR #12, N10) y 300 ms de espera tras teclear; ruta `/files/:nodeId/search?q=`.
- Resultados en lista virtual con icono, nombre, ruta recortada (tramos ocultos como «…») y enlace a la carpeta que los contiene; carga por cursor con páginas incompletas.
- Mensajes para `search_query_too_short` y para «Sin resultados».

## Fuera de alcance
- Búsqueda de contenido (fuera del MVP).

## Criterios de aceptación
```gherkin
Escenario: buscar en el Espacio
  Dado "lucia" en la raíz de "Lucía" con "Viajes/Playa 2023.jpg" y "Docs/playa.txt"
  Cuando escribe "playa" en el buscador
  Entonces ve los dos resultados con su ruta y, al pulsar uno, llega a su carpeta con el fichero seleccionado

Escenario: error, consulta corta
  Dado "lucia" en el buscador
  Cuando escribe "pl"
  Entonces no se lanza la búsqueda y ve "Escribe al menos 3 caracteres"

Escenario: permiso denegado, lo que no se puede leer no aparece
  Dado "pablo" con read en "Familia" y Deny = read en "Familia/Privado/playa-secreta.jpg"
  Cuando busca "playa" en "Familia"
  Entonces no ve "playa-secreta.jpg" ni la palabra "Privado" en ninguna ruta

Escenario: accesibilidad del buscador
  Dado los resultados de una búsqueda
  Cuando se recorren con el teclado
  Entonces el número de resultados se anuncia al lector de pantalla y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Espera tras teclear, mínimo de caracteres, paginación |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- 300 ms de espera es decisión local; el mínimo no se fija en la PWA: lo lee de `GET /api/storage/limits` (0140).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
