---
id: 0415
titulo: Ampliar FileVersionPurged con los antepasados, el nombre y si era la Versión actual en todos los puntos que lo publican
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0004, ADR-0002]
depende_de: [0055, 0058, 0060, 0062, 0068]
estado: pendiente
---

## Contexto
La revisión del PR #23 cambió la retención en el GC de «por Espacio» a «por vínculo»: Replication solo retiene un Blob purgado si la raíz de un vínculo era antepasada de su Nodo y el modo del vínculo incluía esa Versión. Tras una purga el Nodo puede no existir, así que el evento tiene que llevar esos datos. Ver [storage.md §17.2](../../docs/modules/storage.md#172-evento-fileversionpurged) y [replication-s3.md §12](../../docs/modules/replication-s3.md#12-retención-en-el-gc).

## Alcance
- `FileVersionPurged` gana, de forma aditiva: `SpaceId`, `AncestorIds` (del padre al Nodo raíz del Espacio, leídos de `NodeClosure` en la misma transacción que la purga), `Name` (del `File`) y `WasCurrent`.
- Los rellenan **todos** los puntos que publican el evento:
  - reemplazo con el versionado desactivado (0055);
  - borrar Versiones anteriores (0058);
  - retención (0060);
  - papelera (0062);
  - eliminación de un Espacio (0068).
- Lectura de los antepasados por lotes (una consulta por lote de purga, no una por Versión).
- Test de catálogo: recorre todos los motivos (`Retention`, `Manual`, `Trash`, `Replaced`, `SpaceDeleted`) y falla si alguno publica el evento sin los campos nuevos.

## Fuera de alcance
- El manejador de Replication y la retención (0420).

## Criterios de aceptación
```gherkin
Escenario: purga por la papelera
  Dado /Familia/Fotos/2025/a.jpg en la papelera con dos Versiones
  Cuando la papelera lo purga
  Entonces se publican dos FileVersionPurged con AncestorIds [2025, Fotos, raíz de Familia], Name a.jpg y WasCurrent cierto solo en la actual

Escenario: Espacio eliminado
  Dado un Espacio con 10 000 Versiones
  Cuando se elimina
  Entonces cada evento lleva sus antepasados y la lectura se hace por lotes

Escenario: catálogo completo
  Dado un nuevo punto de purga que publica el evento sin AncestorIds
  Cuando se ejecutan los tests
  Entonces el test de catálogo falla

Escenario: consumidores existentes
  Cuando se publican los eventos ampliados
  Entonces los manejadores anteriores siguen funcionando sin cambios
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cada motivo de purga con PostgreSQL; antepasados leídos en la misma transacción; número de consultas por lote |

## Notas de diseño
- Sin principal: es un evento interno tras el commit (Q36). Ningún escenario de permisos aplica.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
