---
id: 0179
titulo: Guardar el límite de ancho de banda de subida de cada Dispositivo y entregarlo al agente
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0013, ADR-0007]
depende_de: [0106, 0110, 0127]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: límite de ancho de banda de subida **opcional por Dispositivo**, configurable desde la PWA. Lo operativo del Dispositivo vive en Backup (Q18). El agente lo recibe en su consulta de Jobs y lo aplica a sus subidas tus. Ver [backup.md §15.1](../../docs/modules/backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda) y [protocolo-backup.md §8.1](../../docs/modules/protocolo-backup.md#81-ajustes-del-dispositivo-en-la-respuesta-de-jobs).

## Alcance
- Tabla `DeviceBackupSettings` (migración del esquema `backup`) y caso de uso `GetDeviceSettings` / `UpdateDeviceSettings`.
- `GET` y `PUT /api/backup/devices/{deviceId}/settings` con `If-Match` (`412 revision_mismatch`, `428 revision_required`), rango de 64 KiB/s a 1 GiB/s o `null` (`400 invalid_bandwidth_limit`).
- Permisos: leer el propietario, el superadmin y el admin gestor en Sesión `Pwa`; cambiar solo el propietario; `403 device_settings_not_manageable` a quien lee sin ser propietario; `404 device_not_found` al resto; `409 device_not_active` si está revocado.
- `GET /api/backup/device/jobs` devuelve `device.uploadBandwidthLimitBytesPerSecond` (DTO aditivo en `DeviceCloud.Contracts.Backup.V1`) y su `ETag` incluye `DeviceBackupSettings.Version`.
- Auditoría `backup.device_settings.updated` con el valor anterior y el nuevo.

## Fuera de alcance
- Pantalla (0211). Aplicación del límite en el agente (0199).

## Criterios de aceptación
```gherkin
Escenario: el propietario fija un límite y el agente lo recibe
  Dado "lucia" con el Dispositivo "Portátil" y la ETag de su última consulta de Jobs
  Cuando "lucia" hace PUT /api/backup/devices/{id}/settings con If-Match "0" y 2097152
  Entonces responde 204, GET …/settings devuelve 2097152 con version 1 y se audita backup.device_settings.updated con old null y new 2097152
  Y el agente del "Portátil" con esa ETag recibe 200 con device.uploadBandwidthLimitBytesPerSecond 2097152

Escenario: quitar el límite
  Dado el límite anterior
  Cuando "lucia" lo cambia a null con If-Match "1"
  Entonces el agente recibe uploadBandwidthLimitBytesPerSecond null en su siguiente consulta

Escenario: error, fuera de rango
  Dado "lucia"
  Cuando envía 1000
  Entonces responde 400 invalid_bandwidth_limit y no cambia nada

Escenario: error, versión desfasada
  Dado que el límite está en la version 2
  Cuando "lucia" envía If-Match "1"
  Entonces responde 412 revision_mismatch

Escenario: permiso denegado al admin gestor
  Dado "ana", admin que gestiona a "lucia", en Sesión Pwa
  Cuando lee los ajustes del "Portátil" y después intenta cambiarlos
  Entonces la lectura responde 200 y el cambio 403 device_settings_not_manageable, auditado como backup.access.denied

Escenario: permiso denegado a otro usuario y a la Sesión Device
  Dado "pedro" sin relación con "lucia", y la Sesión Device del "Portátil"
  Cuando "pedro" hace GET …/settings y el agente hace PUT …/settings
  Entonces "pedro" recibe 404 device_not_found y el agente 403 interactive_session_required

Escenario: Dispositivo revocado
  Dado el "Portátil" revocado
  Cuando "lucia" cambia el límite
  Entonces responde 409 device_not_active
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Rango del límite (bordes) |
| Aplicación | Casos de uso con fakes: permisos por principal, `If-Match`, Dispositivo revocado, auditoría |
| Integración | Endpoints con PostgreSQL; `ETag` de `GET /api/backup/device/jobs` cambia al editar el límite y no cambia sin edición |

## Notas de diseño
- Sin fila = sin límite (`version` 0 en la respuesta). La `ETag` de los Jobs pasa a ser el hash del conjunto de Jobs de backup.md §6.2 más `DeviceBackupSettings.Version`.
- El servidor no limita el ancho de banda: solo guarda y entrega el valor (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
