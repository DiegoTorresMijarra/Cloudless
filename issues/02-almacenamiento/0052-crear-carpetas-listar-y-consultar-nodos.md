---
id: 0052
titulo: Crear carpetas, listar hijos y consultar Nodos con su ruta
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0006]
depende_de: [0050]
estado: pendiente
---

## Contexto
Operaciones básicas del árbol sobre la API, base del explorador de E5 y de la ingesta de E4. Ver [storage.md §6.4](../../docs/modules/storage.md#64-crear-mover-y-renombrar-nodos) y §9.2.

## Alcance
- Casos de uso `CreateFolder`, `GetNode` (con migas de pan desde `NodeClosure` y política efectiva) y `ListChildren` (paginación keyset por `NormalizedName`, `limit` hasta `ListPageMaxSize`, resumen de la Versión actual de los `File`).
- Endpoints `GET /api/nodes/{id}`, `GET /api/nodes/{id}/children`, `POST /api/nodes/{id}/folders`.
- Fachada `IStorageIngestion.EnsureFolderPathAsync` (crea las carpetas intermedias de una ruta relativa; `name_conflict` si un segmento es un `File`).
- Protocolo de bloqueo de storage.md §6.4 en `CreateFolder` y `EnsureFolderPathAsync` (`LockParentForInsertAsync` sobre cada padre).
- Evento `NodeCreated`; auditoría `storage.node.created`.

## Fuera de alcance
- Mover y renombrar (0053). Ficheros y Versiones (0055). Papelera (0061).

## Criterios de aceptación
```gherkin
Escenario: crear una carpeta
  Dado "lucia" propietaria del Espacio "Lucía"
  Cuando llama a POST /api/nodes/{raíz}/folders con nombre "Fotos"
  Entonces responde 201 y GET /api/nodes/{id} devuelve la ruta [Lucía, Fotos]

Escenario: nombre repetido con otras mayúsculas
  Dado la carpeta "Fotos"
  Cuando se crea "FOTOS" en el mismo padre
  Entonces responde 409 name_conflict

Escenario: carrera de creación
  Dado dos peticiones simultáneas que crean "Docs" en el mismo padre
  Cuando terminan
  Entonces una responde 201 y la otra 409 name_conflict

Escenario: listado paginado
  Dado una carpeta con 1.200 hijos
  Cuando se recorre GET /api/nodes/{id}/children con limit 500
  Entonces se obtienen 3 páginas, ordenadas por nombre normalizado, sin repetidos ni huecos

Escenario: crear bajo un fichero
  Dado un Nodo File (creado con el harness)
  Cuando se crea una carpeta bajo él
  Entonces responde 400 parent_not_folder

Escenario: permiso denegado
  Dado "pablo" sin relación con el Espacio "Lucía"
  Cuando crea una carpeta en su raíz o lista sus hijos
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: Token de solo lectura
  Dado un Token de "lucia" con ScopeActions ["read"] sobre la raíz
  Cuando lista hijos y después crea una carpeta
  Entonces el listado responde 200 y la creación 403 node_action_denied

Escenario: ruta de ingesta
  Dado la raíz del Espacio "Lucía"
  Cuando se llama a EnsureFolderPathAsync con "DCIM/Camera/2026"
  Entonces existen las tres carpetas y una segunda llamada no crea nada

Escenario: profundidad máxima
  Dado MaxNodeDepth 16 y una cadena de 16 carpetas
  Cuando se crea otra más profunda
  Entonces responde 400 max_depth_exceeded

# Pendiente de diseño (storage.md §6.14, N2): EnsureFolderPathAsync bloquea de arriba abajo y no por Id. Antes de cerrar el issue, un test reproduce el escenario de fallo y pasa con la solución elegida.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: validaciones, permisos y auditoría |
| Integración | Endpoints con PostgreSQL; concurrencia de nombres; paginación; `EnsureFolderPathAsync` |

## Notas de diseño
- Cursor opaco (base64url del último `NormalizedName` + `Id`): decisión local.
- **Pendiente de diseño**: N2 de [storage.md §6.14](../../docs/modules/storage.md#614-riesgos-de-concurrencia-detectados-en-revisión-pendientes-de-resolver-en-la-implementación); resolver al implementar, sin cambiar el contrato.
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: los escenarios «permiso denegado» (lectura y creación para quien no tiene ninguna relación con el Espacio) pasan de `403 node_action_denied` a `404 node_not_found` (o `404 space_not_found`), porque «pablo» no tiene `read`. «Token de solo lectura» no cambia (tiene `read`). Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
