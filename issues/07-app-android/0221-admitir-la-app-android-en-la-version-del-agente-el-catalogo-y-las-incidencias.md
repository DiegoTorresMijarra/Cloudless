---
id: 0221
titulo: Admitir la app Android en la versión del agente, en el catálogo de paquetes y en las incidencias del cliente
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0031, ADR-0033]
depende_de: [0180, 0181]
estado: pendiente
---

## Contexto
Decisión del usuario para E7: el servidor publica el APK de la versión compatible en el catálogo de E6 (0181), la app informa de su versión como el agente PC (0180) y la app avisa cuando pierde el permiso sobre un origen sin propagar borrados. Todo es aditivo en la versión 1 del protocolo. Ver [backup.md §16](../../docs/modules/backup.md#16-ampliaciones-de-e7) y [protocolo-backup.md §9](../../docs/modules/protocolo-backup.md#9-ampliaciones-de-e7).

## Alcance
- Parser de `DeviceCloud-Agent` (0180): producto `devicecloud-android`, sistema `android` y arquitecturas `arm` y `x86` además de `x64` y `arm64`.
- Catálogo (0181): entradas `kind: "apk"` con `arch: "universal"` y los campos opcionales `androidVersionCode`, `androidMinSdk` y `signingCertificateSha256` en `AgentPackageDto` (`DeviceCloud.Contracts.Agent.V1`) y en el `release-manifest.json`; una entrada `apk` sin `androidVersionCode` o sin `signingCertificateSha256` se excluye como inválida y se registra.
- `updateAvailable` y `latestAgentVersion`: por producto y sistema; `universal` vale para cualquier arquitectura.
- `ClientIssueCodes.ClientSourceAccessLost = "client_source_access_lost"` aceptado en `complete` con gravedad `error`.

## Fuera de alcance
- Construir y firmar el APK (0252). Textos de la PWA (0253). La app (0224 y siguientes).

## Criterios de aceptación
```gherkin
Escenario: la app informa de su versión
  Dado el Dispositivo Android "Pixel de Lucía" vinculado
  Cuando envía una petición del protocolo con DeviceCloud-Agent "devicecloud-android/1.0.0 (android; arm)"
  Entonces GET /api/backup/devices/{id}/status devuelve agent.product "devicecloud-android", os "android" y arch "arm"

Escenario: el catálogo lista el APK
  Dado un release-manifest.json de la versión 1.1.0 con un apk universal, androidVersionCode 10100, androidMinSdk 29 y signingCertificateSha256
  Cuando "lucia" en Sesión Pwa pide GET /api/agent-releases
  Entonces el paquete devicecloud-android aparece con kind "apk", arch "universal" y esos tres campos, además de sha256, downloadUrl y signatureUrl

Escenario: hay versión nueva para un Dispositivo Android
  Dado el Pixel con la app 1.0.0 en arm64 y el catálogo 1.1.0 con el apk universal
  Cuando "lucia" pide el estado del Dispositivo
  Entonces latestAgentVersion es "1.1.0" y updateAvailable es true

Escenario: error, entrada apk incompleta
  Dado un manifiesto con un apk sin signingCertificateSha256
  Cuando arranca el servidor y valida el catálogo
  Entonces el apk no aparece en GET /api/agent-releases, el log tiene un error y el panel de salud lo muestra como aviso

Escenario: incidencia de permiso perdido
  Dado una Ejecución del Pixel en fase uploading
  Cuando el agente completa con clientIssues [{source: "Cámara y galería", code: "client_source_access_lost"}]
  Entonces el informe la guarda con gravedad error, sin ruta, y la Ejecución termina completed_with_errors

Escenario: permiso denegado a un Token
  Dado un Token de API de "lucia"
  Cuando pide GET /api/agent-releases/packages/devicecloud-android-1.1.0.apk
  Entonces responde 403 session_kind_not_allowed

Escenario: cabecera con una arquitectura desconocida
  Dado DeviceCloud-Agent "devicecloud-android/1.0.0 (android; mips)"
  Cuando el Pixel hace una petición del protocolo
  Entonces la petición se atiende, la cabecera se ignora y se registra un aviso como mucho una vez por hora
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Parser de la cabecera con las arquitecturas nuevas; comparación por producto y sistema con `universal` |
| Aplicación | Catálogo con un fake: entrada `apk` válida e incompleta; `updateAvailable` para Android; `client_source_access_lost` en `complete` |
| Integración | Adaptador del catálogo con un manifiesto real con APK en un directorio temporal; muestras JSON de `AgentPackageDto` con los campos nuevos (las usa 0225) |

## Notas de diseño
- Los campos nuevos son opcionales: un agente PC que no los conoce los ignora (protocolo §2).
- El servidor no verifica la firma del APK ni es la fuente de confianza de `signingCertificateSha256` (como la clave de minisign de U3): la huella también está en la documentación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
