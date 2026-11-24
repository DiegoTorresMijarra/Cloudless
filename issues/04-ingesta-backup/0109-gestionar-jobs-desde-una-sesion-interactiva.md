---
id: 0109
titulo: Gestionar Jobs de backup desde una sesión interactiva
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0011, ADR-0031, ADR-0013, ADR-0023, ADR-0025]
depende_de: [0054, 0078, 0103, 0106]
estado: pendiente
---

## Contexto
Decisiones del usuario: crear y editar Jobs (orígenes, destino, filtros, `DeleteMode`, pauta) exige una **sesión interactiva** del usuario con `backup.manage` sobre el destino (la PWA, también la empaquetada en el APK); la Sesión `Device` solo lee sus Jobs. El destino puede ser cualquier carpeta donde el usuario tenga `backup.manage`, incluso de un Espacio compartido; dentro se crea o reutiliza el `DeviceRoot` de ese Dispositivo en ese Espacio. Ver [backup.md §2.2](../../docs/modules/backup.md#22-reglas-de-los-jobs), [§5.1](../../docs/modules/backup.md#51-permisos), [§6.1](../../docs/modules/backup.md#61-crear-o-editar-un-job-pwa) y [§7.1](../../docs/modules/backup.md#71-pwa-sesión-interactiva).

## Alcance
- Casos de uso `CreateJob`, `UpdateJob` (con `If-Match` de la `Revision`), `DeleteJob` (lógico), `SetJobEnabled`, `RequestRunNow`, `ListJobs` y `GetJob` (para el propietario; la lectura de admins gestores llega en 0127).
- Solo el **propietario del Dispositivo** en sesión interactiva crea, edita, borra, activa o desactiva sus Jobs y pide «ejecutar ahora» (decisión del usuario en [Q74](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta); Dispositivo de otro usuario → `404 device_not_found` / `404 job_not_found`, también para el `superadmin` y el `admin` gestor, que solo leen (0127). La única excepción, que el `superadmin` cancele Ejecuciones ([Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), está en 0127.
- Destino: `backup.manage` **y** `write` del usuario sobre él al crear o cambiar el destino (decisión del usuario en [Q73](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta); después `IDeviceRootProvisioning.EnsureDeviceRootAsync`. Si el Dispositivo ya tiene `DeviceRoot` en ese Espacio, se reutiliza aunque esté fuera de la carpeta elegida y la respuesta lo avisa (`deviceRootReused`, `deviceRootPath`) (decisión del usuario en [Q72](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
- Validación con el dominio de 0104 y nombres con `IStorageIngestion.ValidateName` (0103); unicidad de orígenes bajo el mismo `DeviceRoot` entre los Jobs del Dispositivo; límites de Jobs por Dispositivo y de orígenes por Job; Dispositivo revocado → `409 device_not_active`.
- Endpoints de backup.md §7.1 para Jobs, con DTOs en `DeviceCloud.Api`: `GET /api/backup/jobs`, `POST /api/backup/jobs`, `GET /api/backup/jobs/{id}`, `PUT /api/backup/jobs/{id}`, `DELETE /api/backup/jobs/{id}`, `POST /api/backup/jobs/{id}/enable`, `POST /api/backup/jobs/{id}/disable` y `POST /api/backup/jobs/{id}/run-now`.
- Auditoría `backup.job.*` sin `ClientPath`; denegaciones con `backup.access.denied`.
- **Autorización con la semántica del Dispositivo** (revisión del PR #9, N5; confirmada en Q72): **antes** de `EnsureDeviceRootAsync`, `backup.manage` y `write` con la semántica del Dispositivo: sobre su `DeviceRoot` en ese Espacio si ya existe (principal de forma Dispositivo: `Type = Device`, `SessionKind = Device`, el usuario del Dispositivo), o sobre la carpeta destino con la ACL del usuario sin las bases `AdminAssignment` ni `Superadmin` (principal de usuario no interactivo; [ADR-0025](../../docs/adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)). Si falla, `403 node_action_denied` y **no se crea nada**. Tras crear el `DeviceRoot`, se repite con el principal de forma Dispositivo (R7).

## Fuera de alcance
- Lectura de Jobs por el agente (0110). Cancelar la Ejecución activa al borrar un Job (0111). Lectura por admins gestores (0127). Pantallas (E5).

## Criterios de aceptación
```gherkin
Escenario: Job en el Espacio personal reutiliza el DeviceRoot de la vinculación
  Dado "lucia" con su Dispositivo "Móvil" vinculado (DeviceRoot "Móvil" en la raíz de su Espacio personal, 0054) y una Sesión Pwa
  Cuando llama a POST /api/backup/jobs con destino la raíz de su Espacio personal, el origen "DCIM" y una pauta de 60 minutos
  Entonces responde 201 con deviceRootReused true, el DeviceRoot "Móvil" y Revision 1, y se audita backup.job.created sin clientPath

Escenario: destino en un Espacio compartido
  Dado el Espacio "Familia" de "pablo" con una ACE de "lucia" en "Familia/Copias" con backup.manage y write (insertada con el repositorio de 0076 desde el harness)
  Cuando "lucia" crea un Job de su "Móvil" con destino "Familia/Copias"
  Entonces responde 201 y existe el DeviceRoot "Móvil" bajo "Familia/Copias"

Escenario: el DeviceRoot del Espacio está fuera de la carpeta elegida (Q72)
  Dado que el "Móvil" de "lucia" ya tiene DeviceRoot en "Familia/Copias"
  Cuando crea otro Job con destino "Familia/Otros"
  Entonces responde 201 con deviceRootReused true y deviceRootPath "Familia/Copias/Móvil"

Escenario: error, origen repetido en el mismo DeviceRoot
  Dado un Job del "Móvil" con el origen "DCIM" en su DeviceRoot personal
  Cuando crea otro Job del "Móvil" con el origen "dcim" en el mismo Espacio
  Entonces responde 409 source_name_taken

Escenario: error, pauta inválida
  Dado una pauta cron "*/5 * * * *"
  Cuando crea el Job
  Entonces responde 400 invalid_schedule

Escenario: error, DeviceRoot en la papelera
  Dado el DeviceRoot del "Móvil" en "Familia" enviado a la papelera con DELETE /api/nodes/{id}
  Cuando crea un Job con destino en "Familia"
  Entonces responde 409 device_root_in_trash

Escenario: editar con una revisión antigua
  Dado un Job con Revision 3
  Cuando llama a PUT /api/backup/jobs/{id} con If-Match "2"
  Entonces responde 412 revision_mismatch y no cambia nada

Escenario: ejecutar ahora
  Dado un Job activo
  Cuando llama a POST /api/backup/jobs/{id}/run-now
  Entonces responde 202 con runRequestedAt y se audita backup.job.run_requested

Escenario: permiso denegado sin write sobre el destino (Q73)
  Dado una ACE de "lucia" en "Familia/Copias" solo con backup.manage
  Cuando crea un Job con ese destino
  Entonces responde 403 node_action_denied, no se crea ningún DeviceRoot y se audita backup.access.denied

Escenario: permiso denegado a una Sesión Device
  Dado el Dispositivo "Móvil" con su Sesión Device
  Cuando llama a POST /api/backup/jobs o a PUT /api/backup/jobs/{id}
  Entonces responde 403 session_kind_not_allowed y se audita backup.access.denied

Escenario: permiso denegado sobre el Dispositivo de otro usuario
  Dado "pablo" con una Sesión Pwa
  Cuando crea un Job para el "Móvil" de "lucia"
  Entonces responde 404 device_not_found

Escenario: permiso denegado, el superadmin y el admin gestor no gestionan Jobs ajenos (Q74)
  Dado el "Móvil" de "lucia" con el Job "Cámara", el superadmin y un admin con AdminAssignment(admin, "lucia"), ambos con Sesión Pwa
  Cuando cualquiera de los dos llama a POST /api/backup/jobs para el "Móvil", a PUT, DELETE, enable, disable o run-now sobre "Cámara"
  Entonces responden 404 device_not_found o 404 job_not_found, "Cámara" no cambia y se audita backup.access.denied

Escenario: permiso denegado, el Dispositivo del superadmin no usa su rol en un Espacio ajeno (Q70)
  Dado el superadmin con su Dispositivo "Servidor" y el Espacio "Familia" de "pablo" sin ACEs del superadmin
  Cuando crea con su Sesión Pwa un Job del "Servidor" con destino "Familia/Copias"
  Entonces responde 403 node_action_denied y no se crea ningún DeviceRoot en "Familia"

Escenario: permiso denegado, el destino solo se alcanza como admin asignado (N5)
  Dado "marta", admin con AdminAssignment(marta, "Familia") insertada con el repositorio de 0076 y sin ACEs en "Familia", y su propio Dispositivo "Portátil"
  Cuando crea con su Sesión Pwa un Job del "Portátil" con destino "Familia/Copias"
  Entonces responde 403 node_action_denied (su Dispositivo no tendría backup.manage ni write allí), no se guarda el Job y no se crea ningún DeviceRoot en "Familia"

Escenario: permiso denegado, el DeviceRoot reutilizado ya no admite escritura (Q72)
  Dado el DeviceRoot del "Móvil" en "Familia/Copias" y la ACE de "lucia" en "Familia/Copias" cambiada a solo read, mientras conserva backup.manage y write en "Familia/Otros"
  Cuando crea un Job con destino "Familia/Otros"
  Entonces responde 403 node_action_denied al autorizar el DeviceRoot reutilizado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: cada error, autorización (`backup.manage` y `write`), reutilización del `DeviceRoot`, auditoría |
| Integración | Endpoints con `WebApplicationFactory` + PostgreSQL + FileSystem y principales reales (Pwa, Device, Token); ACL de E3 en un Espacio compartido |

## Notas de diseño
- El Dispositivo escribe después como su usuario: la Versión solo se crea si el usuario sigue teniendo `write` (Storage lo vuelve a autorizar en cada alta).
- No se implementa `IDeviceReachContributor`: el destino siempre es un `DeviceRoot` del propio Dispositivo (backup.md §2.2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
