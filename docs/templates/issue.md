---
id: NNNN
titulo: <verbo en infinitivo + objeto, p. ej. "Crear versión de fichero al completar una subida">
epica: E<N> <nombre de la épica>
tipo: feature | spike | chore | test | docs
tamaño: S | M        # L no se admite: divídelo
adrs: [ADR-00XX]
depende_de: [NNNN]
estado: pendiente
---

## Contexto
Por qué existe este issue y qué parte de la arquitectura toca. Enlaza la sección de `docs/modules/<modulo>.md` o de la arquitectura.

## Alcance
- Qué se hace.

## Fuera de alcance
- Qué no se hace aquí (y en qué issue se hace, si existe).

## Criterios de aceptación
```gherkin
Escenario: <camino feliz>
  Dado ...
  Cuando ...
  Entonces ...

Escenario: <permiso denegado>
  Dado un principal sin la acción "<acción>" sobre el nodo
  Cuando ...
  Entonces la operación se rechaza con 403 y se registra en auditoría

Escenario: <error o caso límite>
  ...
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio / Aplicación / Contrato / Integración / E2E | ... |

## Notas de diseño
Puertos, firmas, tablas o endpoints implicados. Decisiones locales tomadas al especificar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
