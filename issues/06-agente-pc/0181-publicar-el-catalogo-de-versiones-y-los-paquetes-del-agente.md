---
id: 0181
titulo: Publicar el catálogo de versiones y los paquetes del agente desde el servidor
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0010, ADR-0018]
depende_de: [0108, 0180]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: como el APK de ADR-0010, el servidor sirve los instaladores de la versión compatible, el agente y la PWA avisan de versiones nuevas y la instalación la hace el usuario. Integridad: hash publicado por el servidor. Ver [backup.md §15.3](../../docs/modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente) y Q97, Q99.

## Alcance
- Puerto `IAgentReleaseCatalog` (`GetAsync`, `OpenPackageAsync(fileName)`) en `Backup.Application` y adaptador `FileSystemAgentReleaseCatalog` en `Backup.Infrastructure` sobre `Agent:PackagesPath` y su `release-manifest.json`; validación del manifiesto al arrancar y recálculo del SHA-256 de cada paquete en segundo plano; los que no existen o no coinciden se excluyen y se registran como error.
- `GET /api/agent-releases` (Sesión `Pwa` o `Device`, sin cabecera de protocolo) y `GET /api/agent-releases/packages/{fileName}` (fichero exacto del catálogo, `attachment`, `nosniff`, `ETag`, `Range`); `403 session_kind_not_allowed` a Tokens y Sesiones `OAuthClient`; `404 package_not_found`; límite `AgentPackageDownloadsPerMinute` (`429 rate_limited`).
- DTOs `AgentReleaseCatalog` y `AgentPackageDto` en `DeviceCloud.Contracts.Agent.V1`.
- `latestAgentVersion` y `updateAvailable` (comparación SemVer por producto, sistema y arquitectura) en `GET /api/backup/devices/{deviceId}/status`, `GetDeviceSummaryAsync` y `GET /api/admin/health/backup`; paquetes excluidos como aviso en el panel de salud.

## Fuera de alcance
- Construir los paquetes y meterlos en la imagen (0209). Pantalla de instalación (0210). Aviso en el agente (0206). El APK (E7, mismo catálogo con `kind: "apk"`).

## Criterios de aceptación
```gherkin
Escenario: catálogo con tres paquetes
  Dado Agent:PackagesPath con un release-manifest.json de la versión 1.5.0 y sus tres paquetes con el SHA-256 correcto
  Cuando "lucia" en Sesión Pwa pide GET /api/agent-releases
  Entonces responde 200 con version "1.5.0", los tres paquetes con size, sha256 y downloadUrl

Escenario: descarga de un paquete por rangos
  Dado el catálogo anterior
  Cuando la Sesión Device del "Portátil" pide GET /api/agent-releases/packages/devicecloud-agent-1.5.0-win-x64.msi con Range bytes=0-1023
  Entonces responde 206 con 1024 bytes, Content-Disposition attachment, X-Content-Type-Options nosniff y ETag con el hash del paquete

Escenario: paquete alterado en el disco
  Dado que el .deb del manifiesto no coincide con su sha256
  Cuando arranca el servidor y termina la validación
  Entonces el catálogo no incluye el .deb, el log tiene un error y GET /api/admin/health/backup lo muestra como aviso

Escenario: error, nombre fuera del catálogo o con ruta
  Dado el catálogo anterior
  Cuando se pide …/packages/..%2Frelease-manifest.json o …/packages/otro.msi
  Entonces responde 404 package_not_found en ambos casos

Escenario: hay versión nueva para el Dispositivo
  Dado el "Portátil" con agent version "1.4.2" (windows, x64) y el catálogo 1.5.0
  Cuando "lucia" pide GET /api/backup/devices/{id}/status
  Entonces devuelve latestAgentVersion "1.5.0" y updateAvailable true

Escenario: permiso denegado a un Token
  Dado un Token de API de "lucia"
  Cuando pide GET /api/agent-releases
  Entonces responde 403 session_kind_not_allowed

Escenario: sin sesión
  Dado una petición sin Authorization
  Cuando pide un paquete
  Entonces responde 401

Escenario: catálogo vacío
  Dado Agent:PackagesPath sin manifiesto
  Cuando se pide GET /api/agent-releases
  Entonces responde 200 con packages vacío y version null
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Comparación SemVer (prerelease, igualdad, mayor/menor) |
| Aplicación | Catálogo con un fake de `IAgentReleaseCatalog`: permisos por tipo de sesión, `updateAvailable` |
| Integración | Adaptador con ficheros reales en un directorio temporal (válido, sin manifiesto, hash que no coincide, fichero que falta); descarga con `Range`; límite por minuto |

## Notas de diseño
- `fileName` se busca en el diccionario del catálogo; nunca se combina con `Agent:PackagesPath` sin pasar por él.
- Sin auditoría (lectura). La descarga desde la PWA usa `fetch` con `Authorization` (Q97, confirmada por el usuario el 2026-11-09).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
