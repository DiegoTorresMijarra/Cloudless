---
id: 0375
titulo: Registrar Destinos de export en un PC desde la PWA con lectura como el usuario
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0019, ADR-0025, ADR-0049]
depende_de: [0357, 0361, 0374]
estado: pendiente
---

## Contexto
Decisión del usuario: el dueño de un Dispositivo PC registra el export a un disco de su PC, solo de lo que puede leer; los admins no tienen permiso especial. Ver [replication.md §6](../../docs/modules/replication.md#6-casos-de-uso).

## Alcance
- `ListDeviceDiskCandidates` y `RegisterDeviceTarget` (`PendingMarker`), y la ubicación PC en `UpdateTarget`, `UnregisterTarget`, `Disable`/`Enable`, `AdoptDisk` y `ListExportTargets`.
- Validación: Dispositivo propio, `Active`, Windows o Linux (`device_not_eligible`); como mucho `MaxTargetsPerDevice` (5, **propuesta local**) Destinos no `Retired` por Dispositivo (`409 too_many_targets`); volumen `RegisteredElsewhere` → `409 disk_registered_elsewhere`; perfil sin volcado ni servidor completo; cada raíz con `AuthorizeAsUserAsync(read)` (si no, `404 node_not_found`); `acknowledgePlaintext`.
- `AdoptDisk` también para un volumen del PC con marcador `InstanceChanged` de un Destino `Disabled(server_restored)` (ADR-0049): el dueño lo confirma, el agente reescribe el `instanceId` del marcador en su siguiente consulta, se conservan el export y la papelera y el Destino sigue `Disabled(server_restored)` hasta que el dueño lo reactiva.
- Rutas de las raíces recortadas para la PWA y el agente según las migas de E5 (`Compartido/…`).

## Fuera de alcance
- Escribir el marcador (0379), PWA (0389), MCP (0385).

## Criterios de aceptación
```gherkin
Escenario: alta de un disco del PC
  Dado "ana" en su Sesión Pwa con el volumen "USB-ANA" informado por su portátil
  Cuando registra el export de su Espacio "Fotos" con Versiones "actual"
  Entonces el Destino queda PendingMarker y aparece en GET /api/replication/device/targets del portátil

Escenario: readoptar un volumen del PC tras --new-instance-id
  Dado un Destino del PC Disabled(server_restored) y su volumen informado con el marcador InstanceChanged
  Cuando "ana" llama a AdoptDisk con confirm = true
  Entonces el agente recibe la orden de reescribir el instanceId del marcador, el export y la papelera siguen intactos y el Destino sigue Disabled(server_restored)

Escenario: edición con una versión antigua
  Cuando "ana" edita un Destino con un If-Match desfasado
  Entonces 412 precondition_failed

Escenario: permiso denegado, readopción por otro usuario
  Cuando "luis" llama a AdoptDisk sobre un Destino del PC de "ana"
  Entonces 404 target_not_found

Escenario: permiso denegado, carpeta ajena
  Cuando "ana" incluye una carpeta de "luis" que no puede leer
  Entonces 404 node_not_found

Escenario: permiso denegado, admin sobre su usuario asignado
  Dada "marta" admin asignada de "ana"
  Cuando registra un export en el portátil de "ana"
  Entonces 404 device_not_found

Escenario: permiso denegado, volcado en un PC
  Cuando "ana" pide volcado o servidor completo
  Entonces 400 invalid_profile

Escenario: demasiados Destinos
  Dado el portátil de "ana" con 5 Destinos
  Cuando registra otro
  Entonces 409 too_many_targets

Escenario: error, Dispositivo Android
  Cuando se elige el móvil de "ana"
  Entonces 409 device_not_eligible
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (dueño, admin, superadmin sobre un PC ajeno, Token) y de elegibilidad |
| Integración | Alta y consulta por el agente con PostgreSQL |

## Notas de diseño
- El superadmin gestiona los Destinos de sus propios PCs como cualquier usuario; los de otros solo los ve en el panel de salud.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
