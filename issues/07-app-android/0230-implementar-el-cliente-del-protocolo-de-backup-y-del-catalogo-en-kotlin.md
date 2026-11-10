---
id: 0230
titulo: Implementar en Kotlin el cliente del protocolo de backup y del catálogo de versiones
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0033]
depende_de: [0110, 0119, 0226]
estado: pendiente
---

## Contexto
El motor usa el protocolo de E4 y sus ampliaciones de E6 y E7 como el agente PC ([cliente-dotnet.md §2](../../docs/modules/cliente-dotnet.md#2-api-pública), `IBackupProtocolClient` e `IAgentReleaseClient`). La app no restaura (decisión del usuario), así que no hay cliente de restauración.

## Alcance
- `BackupProtocolClient` en `:engine`: `getProtocol`, `getJobs(etag)` (con `304`), `openRun`, `getRun`, `submitBatch`, `closePlan` (resultados `Linking`, `Uploading`, `QuotaExceeded`, `Incomplete`), `listPendingUploads` (paginado), `replan`, `complete`, `cancel`, `getUpload`, `finalizeUpload`.
- `AgentReleaseClient.getCatalog()` sin cabecera de protocolo.
- Mapeo de los errores de [protocolo-backup.md §5](../../docs/modules/protocolo-backup.md#5-códigos-de-error-del-protocolo) a resultados tipados; un código desconocido se trata por su estado HTTP.

## Fuera de alcance
- Cliente tus (0231). Lógica del plan (0239).

## Criterios de aceptación
```gherkin
Escenario: Jobs con ETag
  Dado una consulta anterior con ETag "abc"
  Cuando el motor pide los Jobs con If-None-Match "abc" y no hay cambios
  Entonces recibe NotModified y conserva su copia

Escenario: cierre con 202 y después 200
  Dado un plan cerrado que responde 202 linking y después 200 uploading
  Cuando el motor llama a closePlan dos veces
  Entonces obtiene Linking con el progreso y después Uploading con pendingUploads

Escenario: error, cuota insuficiente
  Dado un cierre que responde 507 quota_exceeded con missingBytes
  Cuando el motor llama a closePlan
  Entonces obtiene QuotaExceeded con los scopes y no reintenta

Escenario: permiso denegado, Job sin autorización
  Dado un Job cuyo usuario perdió backup.manage sobre el destino
  Cuando el motor abre una Ejecución
  Entonces obtiene JobNotAuthorized (403 job_not_authorized) y no la reintenta

Escenario: catálogo sin cabecera de protocolo
  Dado una sesión en ProtocolUnsupported
  Cuando el motor pide el catálogo
  Entonces la petición sale sin DeviceCloud-Protocol y devuelve el APK disponible

Escenario: código de error desconocido
  Dado una respuesta 409 con un code que el cliente no conoce
  Cuando el motor la recibe
  Entonces la trata como un conflicto genérico según su estado HTTP
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Cada llamada contra `mockwebserver` con las muestras de 0225 |
| Integración | El protocolo completo contra el servidor en proceso (Sesión `Device` real) |

## Notas de diseño
- Interfaces equivalentes a las de `DeviceCloud.Client` para que las dos implementaciones se puedan comparar con las mismas muestras.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
