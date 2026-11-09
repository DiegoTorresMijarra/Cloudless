---
id: 0183
titulo: Exponer las lecturas de Storage para la restauración desde el agente
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0004, ADR-0007, ADR-0021]
depende_de: [0057, 0058, 0139]
estado: pendiente
---

## Contexto
El agente restaura por CLI desde los `DeviceRoot` de su Dispositivo, de cualquier Versión (decisión del usuario, [ADR-0032](../../docs/adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)). Backup expone los endpoints (0184, 0185); Storage, las lecturas autorizadas con el principal que llega. Ver [storage.md §13](../../docs/modules/storage.md#13-ampliaciones-de-e6).

## Alcance
- Fachada `IStorageRestoreReads` en `Storage.Contracts`: `ResolvePathAsync`, `ListAsync` (hijos o subárbol aplanado, `at`, cursor opaco con `IDataProtector`, `RestoreListingMaxScan`), `ListVersionsAsync` y `OpenVersionAsync`.
- `IStorageQueries.GetVersionNodeIdAsync` (aditivo, sin autorización).
- Reglas: Nodos activos y, con `includeTrash`, también los de la papelera en **solo lectura** (decisión del usuario U2, 2026-11-09, revisión del PR #14; resuelve Q103); `read` para la Versión actual y `history` para las anteriores; regla del `404` (Q90); una carpeta sin `read` corta su subárbol; «actual en `at`» = clave de orden mayor entre las Versiones con `UploadedAt ≤ at`.
- `storage.access.denied` en las denegaciones, como el resto de lecturas.

## Fuera de alcance
- Endpoints del protocolo y comprobación del `DeviceRoot` (0184, 0185). Sacar Nodos de la papelera (sigue siendo de la PWA, 0161). Cerrar la API REST a las Sesiones `Device` (0217).

## Criterios de aceptación
```gherkin
Escenario: resolver una ruta y listar un subárbol
  Dado el DeviceRoot "Portátil" de "lucia" con Docs/a.txt, Docs/2025/b.txt y la carpeta vacía Docs/vacía
  Cuando se llama a ResolvePathAsync con el principal del Dispositivo, base el DeviceRoot y ["Docs"], y después a ListAsync recursivo
  Entonces devuelve Docs, Docs/2025, Docs/vacía, Docs/a.txt y Docs/2025/b.txt con la Versión actual de cada File

Escenario: Versión actual en una fecha
  Dado a.txt con Versiones V1 (subida el día 1), V2 (día 5) y V3 (día 9)
  Cuando se lista con at = día 6
  Entonces a.txt aparece con V2; un File creado el día 8 no aparece

Escenario: Versión creada con MakeCurrent
  Dado c.txt cuya Versión actual se subió desde la PWA con MakeCurrent el día 7 con fecha de origen anterior
  Cuando se lista con at = día 8
  Entonces c.txt aparece con esa Versión

Escenario: error, Nodo en la papelera sin includeTrash
  Dado Docs/2025 en la papelera
  Cuando se resuelve ["Docs","2025"] sin includeTrash
  Entonces devuelve NotFound

Escenario: papelera en solo lectura con includeTrash (U2)
  Dado Docs/2025 en la papelera con b.txt dentro
  Cuando se lista Docs recursivo con includeTrash y se abre la Versión actual de b.txt
  Entonces aparecen Docs/2025 y Docs/2025/b.txt marcados trashed, el contenido se lee y Docs/2025 sigue en la papelera

Escenario: permiso denegado, Versión anterior sin history
  Dado un Espacio compartido donde "lucia" tiene read pero no history sobre a.txt
  Cuando se llama a OpenVersionAsync de V1 (no actual) con el principal de "lucia"
  Entonces devuelve NotFound y se audita storage.access.denied
  Y ListVersionsAsync devuelve solo la Versión actual

Escenario: permiso denegado, Dispositivo fuera de su alcance
  Dado un File del Espacio personal de "lucia" fuera de cualquier DeviceRoot del "Portátil"
  Cuando se llama a OpenVersionAsync con el principal del "Portátil"
  Entonces devuelve NotFound

Escenario: cursor manipulado
  Dado un cursor de una página anterior con un byte cambiado
  Cuando se llama a ListAsync
  Entonces responde invalid_cursor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de autorización (propietario, ACL con `read` sin `history`, Dispositivo dentro y fuera, Token), papelera, `at` con Versiones purgadas y con `MakeCurrent` |
| Integración | PostgreSQL y FileSystem: listado recursivo de varias páginas con orden estable, límite de examen con páginas incompletas, contenido con rangos, `BlobMissing` |

## Notas de diseño
- Orden del listado recursivo: por niveles y, dentro, por (`ParentId`, `NormalizedName`).
- Reutiliza `AuthorizeManyAsync` (0094) para filtrar por `read` sin una consulta por Nodo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
