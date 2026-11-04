---
id: 0044
titulo: Persistir Espacios y Nodos con NodeClosure en PostgreSQL
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0007]
depende_de: [0017, 0041]
estado: pendiente
---

## Contexto
ADR-0006 fija PostgreSQL con EF Core, un esquema por módulo, una tabla de clausura `NodeClosure` para herencia y subárboles y restricciones únicas para los nombres por carpeta. Este issue crea el esquema `storage` y los repositorios del árbol. Sigue la convención de migraciones que introduce 0017. Ver [storage.md §2.1 y §3.1](../../docs/modules/storage.md#31-puertos-de-salida-en-devicecloudstorageapplication).

## Alcance
- Puertos `ISpaceRepository`, `INodeRepository` e `IStorageUnitOfWork` en `Storage.Application` (firmas de §3.1).
- `StorageDbContext` en `Storage.Infrastructure`, esquema `storage`, historial de migraciones propio, migración inicial con `Space`, `Node` y `NodeClosure`.
- Restricciones: único `Space.NormalizedName`; único Espacio `Personal` por propietario; índice único parcial (`ParentId`, `NormalizedName`) donde `State = Active`; un único Nodo raíz por Espacio; único (`SpaceId`, `DeviceId`) entre `DeviceRoot` activos; concurrencia optimista por `xmin`.
- `NodeClosure`: inserción al crear (copia de la del padre + `(n, n, 0)`), reescritura del subárbol al mover (borrar ancestros externos e insertar el producto cartesiano), consultas de ancestros por `Depth` y de pertenencia a subárbol.
- `LockTreeAsync` con `pg_advisory_xact_lock` sobre el Espacio.
- Operaciones de papelera sobre el subárbol (`TrashSubtreeAsync`, `RestoreSubtreeAsync`) y listado paginado por `NormalizedName` (keyset).
- Registro del módulo en el Host (`AddStorageModule`) y aplicación de migraciones al arrancar (mismo criterio que 0017).

## Fuera de alcance
- Versiones, Blobs, overrides y contadores (0045). Casos de uso (0050 en adelante).

## Criterios de aceptación
```gherkin
Escenario: crear un Espacio con su raíz
  Dado una base vacía con las migraciones aplicadas
  Cuando se guarda un Espacio con su Nodo raíz
  Entonces existe la fila de NodeClosure (raíz, raíz, 0) y el Espacio se recupera con su RootNodeId

Escenario: nombres duplicados entre Nodos activos
  Dado una carpeta con un hijo activo "Fotos"
  Cuando se inserta otro hijo "FOTOS"
  Entonces el repositorio informa name_conflict por la restricción única

Escenario: un Nodo en la papelera no bloquea el nombre
  Dado un hijo "Fotos" en estado Trashed
  Cuando se inserta otro hijo "Fotos" activo
  Entonces se guarda sin error

Escenario: mover reescribe la clausura
  Dado el árbol /A/B/C y la carpeta /D
  Cuando se mueve B bajo D
  Entonces los ancestros de C son C, B, D y la raíz, con profundidades 0, 1, 2 y 3, y A ya no es ancestro de C

Escenario: movimientos cruzados concurrentes
  Dado las carpetas hermanas X e Y
  Cuando dos transacciones mueven a la vez X bajo Y e Y bajo X
  Entonces una termina y la otra falla con invalid_move, y no queda ningún ciclo

Escenario: conflicto de concurrencia optimista
  Dado dos cargas del mismo Espacio
  Cuando ambas lo actualizan
  Entonces la segunda falla con un error de concurrencia

# Sin principal: el caso de permiso denegado no aplica a este issue.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Repositorios y migraciones con PostgreSQL (Testcontainers); restricciones únicas; clausura tras secuencias de mover; concurrencia de movimientos |
| Dominio | Propiedad: tras una secuencia aleatoria de crear y mover, `NodeClosure` coincide con la calculada desde `ParentId` (se ejecuta contra PostgreSQL con una semilla fija en CI) |
| Arquitectura | `Storage.Application` no referencia EF Core; `Storage.Infrastructure` solo referencia su módulo y los `Contracts` permitidos |

## Notas de diseño
- SQL explícito para la reescritura de `NodeClosure` (EF Core no expresa bien el producto de ancestros por descendientes).
- Sin claves foráneas hacia el esquema `identity` (decisión local, storage.md §2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
