---
id: 0054
titulo: Crear automáticamente el DeviceRoot de cada Dispositivo vinculado
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0010, ADR-0011, ADR-0031]
depende_de: [0029, 0051, 0052]
estado: pendiente
---

## Contexto
Decisión del usuario: el `DeviceRoot` se crea automáticamente al vincular un Dispositivo o al crear un Job, bajo el destino indicado. Al vincular, el destino es la raíz del Espacio personal del usuario, con el nombre del Dispositivo, y el usuario puede moverlo después dentro del mismo Espacio ([Q44](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Por [Q18](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): la credencial y el estado del Dispositivo son de Identity, lo operativo es de Backup (E4) y el `DeviceRoot` es un Nodo de Storage. Ver [storage.md §6.3](../../docs/modules/storage.md#63-deviceroot-automático).

## Alcance
- Caso de uso `EnsureDeviceRoot(deviceId, parentNodeId?)`, idempotente por (Espacio, Dispositivo) con independencia de dónde esté el `DeviceRoot` dentro del Espacio (se busca con `FindDeviceRootAsync`, no por ruta): sin destino, bajo el Nodo raíz del Espacio personal del usuario del Dispositivo; nombre del Dispositivo con sufijo ` (2)`, ` (3)`… si colisiona.
- Manejador de `DeviceLinked`: si el usuario (`Active`) aún no tiene Espacio personal, llama antes a `EnsurePersonalSpace`.
- Fachada `IDeviceRootProvisioning.EnsureDeviceRootAsync(principal, deviceId, parentNodeId)` para E4 (exige `backup.manage` sobre el padre y que el Dispositivo sea del usuario del principal).
- `ReconcileWithIdentity` ampliado: Dispositivos activos sin ningún `DeviceRoot` (un `DeviceRoot` en la papelera cuenta: no se crea otro).
- `DeviceRoot` en la papelera (storage.md §6.3): `EnsureDeviceRoot` en ese Espacio responde `409 device_root_in_trash`.
- Evento `DeviceRootCreated`; auditoría `storage.device_root.created`.

## Fuera de alcance
- Creación de Jobs (E4). Revincular un Dispositivo (0029): reutiliza el mismo `Device` y no publica `DeviceLinked`, así que no llega a Storage ([Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Criterios de aceptación
```gherkin
Escenario: vincular un Dispositivo
  Dado "lucia" con su Espacio personal
  Cuando vincula el Dispositivo "Móvil de Lucía"
  Entonces existe el DeviceRoot "Móvil de Lucía" con su DeviceId bajo la raíz del Espacio personal y se audita storage.device_root.created

Escenario: el Dispositivo solo escribe en su DeviceRoot
  Dado el Dispositivo vinculado
  Cuando crea una carpeta en su DeviceRoot y otra en la raíz del Espacio personal
  Entonces la primera responde 201 y la segunda 403 node_action_denied

Escenario: nombre ocupado
  Dado una carpeta "Móvil de Lucía" en la raíz del Espacio personal
  Cuando se vincula un Dispositivo con ese nombre
  Entonces el DeviceRoot se llama "Móvil de Lucía (2)"

Escenario: destino indicado por un Job
  Dado la carpeta "Familia/Backups" en la que "lucia" tiene backup.manage
  Cuando se llama a EnsureDeviceRootAsync con ese padre
  Entonces se crea un DeviceRoot del Dispositivo bajo "Backups", y una segunda llamada devuelve el mismo Nodo

Escenario: permiso denegado en el destino
  Dado una carpeta de un Espacio de "pablo" sin permisos para "lucia"
  Cuando se llama a EnsureDeviceRootAsync con esa carpeta
  Entonces el resultado es Denied y se audita storage.access.denied

Escenario: Dispositivo ajeno
  Dado un Dispositivo de "pablo"
  Cuando "lucia" llama a EnsureDeviceRootAsync con él
  Entonces el resultado es Denied

Escenario: evento perdido
  Dado un Dispositivo activo sin DeviceRoot
  Cuando se reinicia el Host
  Entonces la reconciliación lo crea

Escenario: DeviceRoot en la papelera
  Dado el DeviceRoot "Móvil de Lucía" enviado a la papelera con el protocolo completo de 0044 desde el harness (LockTreeAsync, LockSubtreeForUpdateAsync y después TrashSubtreeAsync)
  Cuando se ejecuta la reconciliación y después EnsureDeviceRootAsync en ese Espacio
  Entonces la reconciliación no crea otro DeviceRoot y EnsureDeviceRootAsync responde device_root_in_trash

Escenario: DeviceRoot movido dentro del Espacio (Q44)
  Dado el DeviceRoot "Móvil de Lucía" movido a "Backups/Móvil de Lucía" del Espacio personal con MoveAsync de 0044 desde el harness
  Cuando se ejecuta la reconciliación y después EnsureDeviceRoot sin destino para ese Dispositivo
  Entonces no se crea otro DeviceRoot, EnsureDeviceRoot devuelve el Nodo movido y no se audita storage.device_root.created

Escenario: revincular no duplica el DeviceRoot (Q34)
  Dado el Dispositivo "Móvil de Lucía" con su DeviceRoot, en relink_required tras una reutilización de su refresh token
  Cuando "lucia" lo revincula con un código de revinculación (0029) y después se ejecuta la reconciliación
  Entonces el device_id devuelto es el mismo, sigue habiendo un único DeviceRoot de ese Dispositivo en el Espacio personal, no se audita storage.device_root.created y el Dispositivo crea una carpeta en él con 201

Escenario: vincular sin Espacio personal
  Dado "lucia" Active sin Espacio personal (borrado con el harness)
  Cuando vincula un Dispositivo
  Entonces se crea su Espacio personal y después el DeviceRoot bajo su raíz
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Idempotencia, colisiones, permisos de la fachada |
| Integración | Vinculación real (0028) → `DeviceRoot`; revinculación real (0029) sin `DeviceRoot` nuevo; reconciliación tras reinicio |

## Notas de diseño
- Destino por defecto (raíz del Espacio personal), nombre del Dispositivo y movimiento posterior dentro del mismo Espacio: decisión del usuario en [Q44](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta). El sufijo ` (2)` ante colisión es decisión local.
- Renombrar o revocar el Dispositivo no cambia su `DeviceRoot` (decisión local). Revincularlo tampoco: conserva su `DeviceId` ([Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta), por lo que no hay `DeviceRoot` duplicados por revinculación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
