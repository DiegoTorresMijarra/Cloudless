---
id: 0041
titulo: Modelar el dominio del árbol con Espacios, Nodos y nombres normalizados
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0004, ADR-0006, ADR-0007]
depende_de: []
estado: pendiente
---

## Contexto
Primer issue de E2. Crea el dominio puro del árbol del módulo Storage descrito en [storage.md §2.1–§2.3](../../docs/modules/storage.md#2-modelo-de-datos): Espacios, Nodos, nombres normalizados y reglas del árbol, sin persistencia ni frameworks. Decisión del usuario: `NormalizedName` = NFC + comparación insensible a mayúsculas, conservando el nombre original; unicidad (ParentId, NormalizedName) entre Nodos activos; mover y renombrar son operaciones de metadatos.

## Alcance
- En `DeviceCloud.Storage.Domain`: `Space` (`SpaceKind` `Personal`/`Shared`, `SpaceState`, `RootNodeId`, `QuotaBytes?`, `TrashDays`, `OwnerInactiveSince?`), `Node` (`NodeKind` `Folder`/`File`/`DeviceRoot`, `NodeState` `Active`/`Trashed`, `TrashedAt`, `TrashedBy`, `TrashRootId`, `DeviceId?`).
- Objetos de valor: `SpaceId`, `NodeId`, `NodeName` (validación y `NormalizedName` según §2.3: NFC, `ToUpperInvariant`, 1–255 caracteres, sin `/`, NUL ni controles, distinto de `.` y `..`), `PrincipalRef` (tipo + id + usuario propietario).
- Fábrica del Espacio con su Nodo raíz (`Folder`, sin padre, mismo nombre que el Espacio).
- `TreePolicy`: servicio de dominio puro que valida crear, mover y renombrar a partir del Nodo, el destino y la lista de ancestros del destino (recibida como parámetro): destino `Folder`/`DeviceRoot` activo, mismo Espacio, sin ciclos, sin `DeviceRoot` dentro de `DeviceRoot`, profundidad máxima recibida como parámetro, Nodo raíz inmutable.
- Transiciones de papelera del Nodo (marcar como `Trashed` con raíz de papelera; restaurar) y la regla "un Nodo en la papelera no admite hijos, Versiones, mover ni renombrar".
- Errores de dominio tipados con los códigos de storage.md §5.2 (`invalid_name`, `name_conflict`, `invalid_move`, `parent_not_folder`, `cross_space_move_not_supported`, `root_node_immutable`, `device_root_nesting`, `max_depth_exceeded`, `node_in_trash`).

## Fuera de alcance
- Versiones, política de versionado y cuotas (0042). Persistencia y `NodeClosure` (0044). Casos de uso y API (0050 en adelante).
- Mover entre Espacios: se rechaza siempre en E2 (`cross_space_move_not_supported`); se permitirá y se especifica en E5 ([Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Criterios de aceptación
```gherkin
Escenario: normalización de nombres
  Dado los nombres "Foto.JPG" y "foto.jpg", y "Cafe\u0301" (NFD) y "Café" (NFC)
  Cuando se construye su NodeName
  Entonces cada pareja tiene el mismo NormalizedName y cada NodeName conserva su nombre original para mostrar

Escenario: nombre inválido
  Dado los nombres "", ".", "..", "a/b", un nombre con U+0007 y uno de 256 caracteres
  Cuando se construye su NodeName
  Entonces falla con invalid_name

Escenario: mover un Nodo dentro de su propio subárbol
  Dado una carpeta "A" con una subcarpeta "B"
  Cuando TreePolicy valida mover "A" dentro de "B"
  Entonces falla con invalid_move

Escenario: mover a otro Espacio
  Dado dos Espacios con una carpeta cada uno
  Cuando TreePolicy valida mover la carpeta del primero a la raíz del segundo
  Entonces falla con cross_space_move_not_supported

Escenario: Nodo raíz inmutable
  Dado el Nodo raíz de un Espacio
  Cuando se valida moverlo, renombrarlo como Nodo o enviarlo a la papelera
  Entonces falla con root_node_immutable

Escenario: DeviceRoot dentro de otro DeviceRoot
  Dado un DeviceRoot
  Cuando TreePolicy valida crear o mover otro DeviceRoot bajo él
  Entonces falla con device_root_nesting

Escenario: Nodo en la papelera
  Dado una carpeta en estado Trashed
  Cuando se valida crear un hijo, renombrarla o moverla
  Entonces falla con node_in_trash

# Sin principal: el caso de permiso denegado no aplica a este issue (lo cubren 0049 y siguientes).
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de casos de `NodeName` (NFC, mayúsculas, longitudes, caracteres prohibidos y admitidos como `<>:"|?*\`); propiedades: normalizar es idempotente y dos nombres con el mismo `NormalizedName` colisionan siempre; tabla de casos de `TreePolicy` |
| Arquitectura | `DeviceCloud.Storage.Domain` no depende de EF Core ni de ASP.NET Core (regla de tipos de ArchUnitNET) |

## Notas de diseño
- Reloj: los métodos reciben `DateTimeOffset now`, como en Identity.
- `ToUpperInvariant` (mapeo simple) en lugar de *case folding* completo: decisión local registrada en storage.md §2.3.
- `UserId` y `DeviceId` del dominio de Storage son objetos de valor propios sobre `Guid` (sin referencia a `Identity.Domain`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
