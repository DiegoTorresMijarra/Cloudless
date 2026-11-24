---
id: 0184
titulo: Listar los DeviceRoot, su contenido y sus Versiones para restaurar desde el agente
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0013, ADR-0007]
depende_de: [0108, 0110, 0183]
estado: pendiente
---

## Contexto
Restauración por CLI solo desde los `DeviceRoot` del propio Dispositivo ([ADR-0032](../../docs/adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)). La autorización actual ya limita a la Sesión `Device` a sus `DeviceRoot`; E6 añade un contrato versionado y una comprobación explícita del `DeviceRoot` antes de autorizar. Ver [backup.md §15.4](../../docs/modules/backup.md#154-restauración-desde-el-agente) y [protocolo-backup.md §8.3](../../docs/modules/protocolo-backup.md#83-restauración-adr-0032).

## Alcance
- DTOs `DeviceRootDto`, `RestoreListingRequest`, `RestoreListingResponse`, `RestoreEntryDto`, `RestoreVersionsResponse` y `RestoreVersionDto` en `DeviceCloud.Contracts.Backup.V1`.
- Casos de uso `ListRestoreRoots`, `ListRestoreEntries` y `ListRestoreVersions` y sus endpoints `GET /api/backup/device/restore/roots`, `POST /api/backup/device/restore/listing` y `GET /api/backup/device/restore/files/{nodeId}/versions` (Sesión `Device`, cabecera de protocolo, límite de `/api/backup/*`).
- Comprobación de que `rootNodeId` o el `File` están bajo un `DeviceRoot` **activo** del Dispositivo antes de llamar a `IStorageRestoreReads`; si no, `404` y `backup.access.denied` agregado.
- Validación de `path` (segmentos con las reglas de E2, `400 invalid_path`), `at` (RFC 3339 no futura, `400 invalid_at`) y `limit` ≤ `RestoreListingPageMax` (1000 por defecto, rango 100–1000: el protocolo fija `limit` ≤ 1000 y el ajuste no puede superarlo; un valor mayor impide arrancar).
- `includeTrash` en el listado y en las Versiones: Nodos en la papelera que cuelgan de un `DeviceRoot` activo, marcados `trashed`, en solo lectura (decisión del usuario U2, 2026-11-09, revisión del PR #14; resuelve Q103).
- `GET /api/backup/protocol` publica `restoreRequestsPerMinute` y `maxConcurrentRestoreDownloads` (aditivo).

## Fuera de alcance
- Descarga del contenido (0185). Cliente .NET (0189) y CLI (0205).

## Criterios de aceptación
```gherkin
Escenario: raíces del Dispositivo
  Dado el "Portátil" con su DeviceRoot en el Espacio personal y otro en el Espacio compartido "Familia" (por un Job), y un tercero en la papelera
  Cuando su agente pide GET /api/backup/device/restore/roots
  Entonces responde 200 con los dos DeviceRoot activos y el nombre de su Espacio

Escenario: listar una carpeta y las Versiones de un fichero
  Dado el DeviceRoot personal con Docs/a.txt de tres Versiones
  Cuando el agente pide el listado de "Docs" sin recursive y después las Versiones de a.txt
  Entonces el listado trae a.txt con su Versión actual y versionCount 3, y las Versiones vienen las tres con isCurrent en la última

Escenario: papelera con includeTrash (U2)
  Dado Docs/viejo.txt enviado a la papelera en el DeviceRoot personal
  Cuando el agente pide el listado de "Docs" sin includeTrash y después con includeTrash
  Entonces la primera respuesta no trae viejo.txt y la segunda lo trae con trashed true, y viejo.txt sigue en la papelera

Escenario: error, ruta inválida
  Dado el mismo DeviceRoot
  Cuando el agente pide el listado de "Docs/../Otro"
  Entonces responde 400 invalid_path

Escenario: permiso denegado, raíz de otro Dispositivo
  Dado el DeviceRoot del "Móvil" de "lucia"
  Cuando el agente del "Portátil" pide el listado con ese rootNodeId
  Entonces responde 404 node_not_found y se audita backup.access.denied

Escenario: permiso denegado, fichero fuera de sus DeviceRoot
  Dado un File de la carpeta "Fotos" del Espacio personal de "lucia", fuera de los DeviceRoot del "Portátil"
  Cuando el agente pide sus Versiones
  Entonces responde 404 node_not_found aunque Authorization lo permitiera por otra vía

Escenario: permiso denegado a una Sesión Pwa
  Dado "lucia" en Sesión Pwa
  Cuando pide GET /api/backup/device/restore/roots
  Entonces responde 403 device_session_required

Escenario: error, fecha futura
  Dado el agente
  Cuando pide el listado con at en el futuro
  Entonces responde 400 invalid_at
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes de Storage: comprobación del `DeviceRoot` antes de autorizar, `DeviceRoot` en la papelera, validaciones |
| Integración | Endpoints con dos Dispositivos del mismo usuario y uno de otro usuario; Espacio compartido con ACL sin `history`; límite de peticiones |

## Notas de diseño
- Un `IDeviceReachContributor` de pruebas que añade otra raíz **no** amplía lo que devuelven estos endpoints (test explícito).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
