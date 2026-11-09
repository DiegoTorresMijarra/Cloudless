---
id: 0185
titulo: Descargar el contenido de una Versión para restaurar desde el agente
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0018, ADR-0017]
depende_de: [0126, 0184]
estado: pendiente
---

## Contexto
El agente descarga el contenido de cualquier Versión de sus `DeviceRoot` con la cabecera `Authorization` (los tickets de descarga siguen siendo de la PWA). Ver [backup.md §15.4](../../docs/modules/backup.md#154-restauración-desde-el-agente) y [protocolo-backup.md §8.3](../../docs/modules/protocolo-backup.md#83-restauración-adr-0032).

## Alcance
- Caso de uso `OpenRestoreContent` y `GET /api/backup/device/restore/content/{versionId}`: `GetVersionNodeIdAsync`, comprobación del `DeviceRoot` activo, `OpenVersionAsync` con el principal del Dispositivo; `200`/`206`, `ETag: "sha256:<hex>"`, `Content-Length`, `application/octet-stream`, `attachment`, `nosniff`, `416`, `500 blob_missing`.
- Partición `RestoreRequestsPerMinute` del limitador de 0126 y puerta en memoria `MaxConcurrentRestoreDownloadsPerDevice` (`429 too_many_downloads` con `Retry-After`).
- Auditoría agregada `backup.restore.content_read` por Dispositivo, `DeviceRoot` y ventana (número de descargas y bytes).
- Ajustes de [backup.md §15.5](../../docs/modules/backup.md#155-ajustes-de-e6).

## Fuera de alcance
- Escritura en el equipo y verificación del hash (0204).

## Criterios de aceptación
```gherkin
Escenario: descarga completa y reanudada
  Dado a.txt de 10 MiB en el DeviceRoot del "Portátil"
  Cuando el agente pide su Versión actual sin Range y después con Range bytes=5242880-
  Entonces la primera responde 200 con 10 MiB y la segunda 206 con el resto; el ETag es el hash de la Versión en ambas

Escenario: Versión anterior con history
  Dado la Versión V1 (no actual) de a.txt
  Cuando el agente la pide
  Entonces responde 200 con el contenido de V1

Escenario: error, rango fuera del fichero
  Dado a.txt de 10 MiB
  Cuando se pide Range bytes=20000000-
  Entonces responde 416 range_not_satisfiable

Escenario: límite de descargas simultáneas
  Dado MaxConcurrentRestoreDownloadsPerDevice 4 y cuatro descargas en curso del "Portátil"
  Cuando pide una quinta
  Entonces responde 429 too_many_downloads con Retry-After

Escenario: permiso denegado, Versión de otro Dispositivo
  Dado una Versión del DeviceRoot del "Móvil"
  Cuando el agente del "Portátil" la pide
  Entonces responde 404 version_not_found y se audita backup.access.denied

Escenario: fichero en la papelera en solo lectura (U2)
  Dado a.txt enviado a la papelera dentro del DeviceRoot del "Portátil"
  Cuando el agente pide su Versión actual (obtenida de un listado con includeTrash)
  Entonces responde 200 con el contenido y a.txt sigue en la papelera

Escenario: permiso denegado, DeviceRoot en la papelera
  Dado el DeviceRoot del "Portátil" en el Espacio "Familia" enviado entero a la papelera
  Cuando el agente pide una Versión de un fichero que cuelga de él
  Entonces responde 404 version_not_found (solo cuentan los DeviceRoot activos)

Escenario: auditoría agregada
  Dado el agente
  Cuando descarga 50 Versiones del mismo DeviceRoot en un minuto
  Entonces la auditoría tiene una entrada backup.restore.content_read con count 50 y la suma de bytes, no 50 entradas
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Comprobación del `DeviceRoot`, Versión anterior, papelera, `BlobMissing` |
| Integración | Endpoint con FileSystem y PostgreSQL: rangos, límites (minuto y simultáneas), auditoría agregada, cabeceras |

## Notas de diseño
- Las peticiones con `Range` de una misma descarga cuentan cada una en `RestoreRequestsPerMinute`; el agente pide trozos grandes (normalmente una sola petición por fichero).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
