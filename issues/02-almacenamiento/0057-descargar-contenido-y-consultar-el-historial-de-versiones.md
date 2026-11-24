---
id: 0057
titulo: Descargar contenido con rangos y consultar el historial de Versiones
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0005, ADR-0007]
depende_de: [0055]
estado: pendiente
---

## Contexto
Arquitectura §5.2: `GET /nodes/{id}/content?version=` comprueba `read` o `history` y transmite desde el motor con soporte de rangos. Es la base de la restauración desde la PWA (E5) y del export (E10). Ver [storage.md §9.2](../../docs/modules/storage.md#92-nodos-y-contenido).

## Alcance
- `DownloadContent` (`GET /api/nodes/{id}/content`): Versión actual con `read`; `versionId` de una anterior con `history`; cabecera `Range` (un solo rango) con `206`, `416 range_not_satisfiable` fuera de tamaño; `ETag` = hash, `Content-Disposition` con el nombre original (RFC 6266, UTF-8).
- `400 not_a_file` si el Nodo no es un `File`.
- Transmisión en streaming desde `IBlobStore.OpenReadAsync` sin cargar el Blob en memoria.
- `ListVersions` (`GET /api/nodes/{id}/versions`) con autor, Dispositivo, tamaño, fechas, `isCurrent` y `restoredFromVersionId`.
- Blob referenciado ausente en el motor: `500 blob_missing`, error en el log y auditoría `storage.gc.blob_missing`.
- Lectura de un superadmin en un Espacio ajeno: auditoría `storage.superadmin.access` (de 0049).

## Fuera de alcance
- Descarga de carpetas como ZIP (no está en los requisitos). Miniaturas (0066). Restaurar y borrar Versiones (0058).

## Criterios de aceptación
```gherkin
Escenario: descargar la Versión actual
  Dado "a.jpg" de "lucia" con dos Versiones
  Cuando "lucia" llama a GET /api/nodes/{id}/content
  Entonces recibe 200 con el contenido de la Versión actual y ETag igual a su hash

Escenario: descarga por rango
  Dado un fichero de 10 MB
  Cuando pide Range bytes=1048576-2097151
  Entonces recibe 206 con exactamente esos bytes

Escenario: rango fuera del tamaño
  Dado un fichero de 10 MB
  Cuando pide Range bytes=20000000-
  Entonces recibe 416 range_not_satisfiable

Escenario: Versión anterior sin history
  Dado un Token de "lucia" con ScopeActions ["read"]
  Cuando pide una Versión anterior con versionId
  Entonces recibe 403 node_action_denied y se audita storage.access.denied, mientras que la actual sí se descarga

Escenario: historial
  Dado "doc.txt" con Versiones del "PC" y del "Móvil"
  Cuando "lucia" llama a GET /api/nodes/{id}/versions
  Entonces recibe ambas con su Dispositivo, tamaño, SourceMTime, UploadedAt e isCurrent

Escenario: historial denegado
  Dado "pablo" sin relación con el Espacio
  Cuando llama a GET /api/nodes/{id}/versions
  Entonces recibe 403 node_action_denied

Escenario: carpeta
  Dado una carpeta
  Cuando se pide su contenido
  Entonces recibe 400 not_a_file

Escenario: Blob ausente del motor
  Dado una Versión cuyo objeto se ha borrado del motor a mano
  Cuando se descarga
  Entonces recibe 500 blob_missing y se audita storage.gc.blob_missing
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos `read`/`history`, errores |
| Integración | Descarga completa y por rangos con PostgreSQL + FileSystem; ficheros de varios cientos de MB sin crecimiento de memoria |

## Notas de diseño
- Un solo rango por petición (sin `multipart/byteranges`): decisión local.
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: «historial denegado» pasa de `403` a `404 node_not_found` (sin `read`). «Versión anterior sin history» no cambia (el Token tiene `read`). Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
