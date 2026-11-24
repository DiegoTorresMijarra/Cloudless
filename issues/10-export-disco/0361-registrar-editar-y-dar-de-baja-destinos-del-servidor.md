---
id: 0361
titulo: Registrar, editar y dar de baja Destinos del servidor con aviso de export en claro y reautenticación para el volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0025, ADR-0042, ADR-0029, ADR-0049]
depende_de: [0138, 0350, 0357, 0358, 0360]
estado: pendiente
---

## Contexto
Decisión del usuario: el superadmin registra y lanza el export a discos conectados al servidor y el export completo con volcado; sus bases solo valen en Sesión `Pwa`. Ver [replication.md §6 y §9.2](../../docs/modules/replication.md#6-casos-de-uso).

## Alcance
- `ListServerDiskCandidates`, `RegisterServerTarget`, `UpdateTarget`, `UnregisterTarget`, `DisableTarget`/`EnableTarget`, `AdoptDisk` y `ListExportTargets` para la ubicación servidor, con sus rutas de `/api/exports/*`.
- Escritura atómica del marcador y del manifiesto vacío; sustitución de un marcador `Unknown`/`Stale` solo con confirmación (`foreign_marker_not_confirmed`); un candidato `RegisteredElsewhere` → `409 disk_registered_elsewhere`.
- Nunca se reutiliza un manifiesto de otro `targetId`: un `DeviceCloud-Export/` ajeno se renombra a `DeviceCloud-Export.previo-<aaaammdd-hhmmss>/` y no se purga de forma automática.
- `AdoptDisk` admite dos casos: marcador `IdentityMismatch` y marcador `InstanceChanged` de un Destino `Disabled(server_restored)` (mismo `targetId`, `registrationId` y `fsUuid`, otro `instanceId`; ADR-0049). En el segundo se pide confirmación (`adoption_not_confirmed`), se reescribe el `instanceId` del marcador, se conservan el export y la papelera, el Destino **sigue** `Disabled(server_restored)` y, con volcado, hace falta la prueba `export_dump`.
- Escrituras con `If-Match` (`412 precondition_failed`) y `marker_write_failed` como error síncrono (sin aviso).
- `registeredTargetName` en los candidatos solo si quien llama puede ver ese Destino.
- `Trigger = OnConnect` en un Destino del servidor sin `fsUuid` → `invalid_profile` (`on_connect_requires_fs_uuid`), decisión del usuario U3.
- `GET /api/exports/targets` filtra las raíces con `AuthorizeManyAsUserAsync` (0357) y muestra «sin acceso» las ilegibles.
- `acknowledgePlaintext` obligatorio; reautenticación `export_dump` al registrar con volcado, activarlo o adoptar un disco con volcado.
- Valores por defecto desde los ajustes de negocio nuevos (`Replication:Export:*`, aportados con `ISettingCatalogContribution`).
- Rutas cerradas a la Sesión `Device` (`403 session_kind_not_allowed`) y a Tokens y Sesiones `OAuthClient` (`403 interactive_session_required`); auditoría `replication.target.*`.

## Fuera de alcance
- Destinos del PC (0375), PWA (0389).

## Criterios de aceptación
```gherkin
Escenario: alta con volcado
  Dado el superadmin en su Sesión Pwa con una prueba export_dump válida para el candidato
  Cuando registra el candidato con servidor completo, Versiones todas, volcado y acknowledgePlaintext
  Entonces el Destino queda Active, el marcador está en el disco y se audita con reauthenticated = true

Escenario: volcado sin contraseña
  Cuando el superadmin registra con volcado sin reauthProof
  Entonces 403 reauthentication_required y no se escribe nada en el disco

Escenario: permiso denegado, admin
  Dada "marta" admin en su Sesión Pwa
  Cuando pide los candidatos del servidor
  Entonces 403 superadmin_required

Escenario: permiso denegado, Token del superadmin
  Cuando un Token del superadmin pide POST /api/exports/targets
  Entonces 403 interactive_session_required

Escenario: sin aviso aceptado
  Cuando se registra sin acknowledgePlaintext
  Entonces 400 plaintext_not_acknowledged

Escenario: error, disco ya registrado
  Dado un candidato con el marcador Valid de otro Destino
  Cuando se registra
  Entonces 409 disk_already_registered

Escenario: disco registrado en otro sitio
  Dado un candidato RegisteredElsewhere por un Destino del portátil de "ana"
  Cuando el superadmin lo registra
  Entonces 409 disk_registered_elsewhere, sin el nombre del Destino si no puede verlo

Escenario: carpeta ajena
  Dado un disco con un DeviceCloud-Export de otra instancia
  Cuando el superadmin confirma el registro
  Entonces la carpeta se renombra a DeviceCloud-Export.previo-<fecha> y se crea una nueva

Escenario: al conectar sin UUID
  Dado un candidato con hasFsUuid = false
  Cuando se registra con Trigger OnConnect
  Entonces 400 invalid_profile con on_connect_requires_fs_uuid

Escenario: readoptar un disco tras --new-instance-id
  Dado un Destino del servidor Disabled(server_restored) con perfil sin volcado y su disco con el marcador InstanceChanged
  Cuando el superadmin llama a AdoptDisk con confirm = true
  Entonces el marcador del disco lleva el instanceId actual, el export y la papelera siguen intactos, el Destino sigue Disabled(server_restored) y se audita

Escenario: readopción con volcado sin contraseña
  Dado un Destino con volcado y su disco InstanceChanged
  Cuando el superadmin llama a AdoptDisk con confirm = true y sin reauthProof
  Entonces 403 reauthentication_required y el marcador no cambia (con una prueba no válida, reauthentication_invalid)

Escenario: readopción sin confirmar
  Cuando el superadmin llama a AdoptDisk con un marcador InstanceChanged y confirm = false
  Entonces 400 adoption_not_confirmed

Escenario: readopción de un Destino que no está restaurado
  Dado un Destino Active cuyo marcador no coincide en la instancia
  Cuando se llama a AdoptDisk por el camino de InstanceChanged
  Entonces 409 target_not_restored

Escenario: permiso denegado, readopción sin ser superadmin
  Cuando "marta" admin en su Sesión Pwa llama a AdoptDisk sobre un Destino del servidor
  Entonces 403 superadmin_required

Escenario: edición con una versión antigua
  Cuando se edita un Destino con un If-Match desfasado
  Entonces 412 precondition_failed

Escenario: error, no se puede escribir el marcador
  Dado un disco de solo lectura
  Cuando se registra el Destino
  Entonces 409 marker_write_failed al momento, sin aviso, y el Destino no se crea

Escenario: baja sin tocar el disco
  Cuando se da de baja un Destino sin Ejecución activa
  Entonces pasa a Retired, el disco no cambia y su marcador queda Stale en la siguiente detección
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticación, aviso, edición con `If-Match` |
| Integración | Rutas con un `tmpfs` como disco y PostgreSQL |

## Notas de diseño
- Los Destinos del servidor son de la instancia: cualquier superadmin los gestiona.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
