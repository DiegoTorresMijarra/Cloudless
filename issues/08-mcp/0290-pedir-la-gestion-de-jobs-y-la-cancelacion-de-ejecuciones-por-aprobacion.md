---
id: 0290
titulo: Pedir la gestión de Jobs y la cancelación de Ejecuciones por aprobación
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0013, ADR-0023]
depende_de: [0109, 0127, 0272, 0280]
estado: pendiente
---

## Contexto
Decisión del usuario: crear, editar y borrar Jobs pasa por aprobación del dueño, coherente con Q74. Cancelar Ejecuciones, solo por aprobación del dueño (opción conservadora elegida por el agente y confirmada por el usuario el 2026-11-11, [Q109](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [backup.md §17.2](../../docs/modules/backup.md#172-operaciones-aprobables-de-backup).

## Alcance
- Operaciones aprobables `backup.create_job`, `backup.update_job`, `backup.delete_job` y `backup.cancel_run` (`ApprovalOnly`) en `Backup.Application`, con las comprobaciones y huellas de backup.md §17.2.
- Tools `create_backup_job`, `update_backup_job`, `delete_backup_job` y `cancel_backup_run`.
- Resumen con el Dispositivo, el Job, los orígenes con su `clientPath` (lo ve solo el aprobador, dueño del equipo) y la pauta.

## Fuera de alcance
- Confirmar o rechazar borrados masivos (no se exponen a la IA).

## Criterios de aceptación
```gherkin
Escenario: crear un Job por aprobación
  Dado un Token de IA de "ana" con [read] sobre "Casa" y su Dispositivo "Portátil"
  Cuando pide create_backup_job con destino "Casa/Portátil", el origen "Documentos" con clientPath "C:\\Users\\ana\\Documents" y pauta diaria
  Entonces recibe approval_required; al aprobar "ana", el Job existe y backup.job.created tiene principal "ana" y Details.approvalId

Escenario: avisos del resumen
  Dado un Token de IA de "ana" con [read] sobre "Casa", destino del Job
  Cuando pide create_backup_job con el origen "C:\\Users\\ana\\.ssh"
  Entonces el resumen destaca «La IA que lo pide podrá leer lo que copie este Job» y avisa de que ese origen suele contener credenciales

Escenario: Dispositivo de otro usuario
  Cuando pide create_backup_job para un Dispositivo de "luis"
  Entonces devuelve device_not_found y no se crea solicitud

Escenario: destino fuera del alcance
  Cuando el destino está fuera del alcance del Token
  Entonces devuelve node_not_found

Escenario: ruta UNC
  Cuando pide un origen con clientPath "\\\\nas\\fotos"
  Entonces devuelve invalid_client_path con reason network_path_not_supported y no se crea solicitud

Escenario: revisión cambiada antes de aprobar
  Dado una solicitud update_backup_job con revision 3 y que "ana" edita el Job en la PWA (revision 4)
  Cuando aprueba la solicitud
  Entonces termina failed con approval_target_changed y el Job no cambia

Escenario: cancelar una Ejecución
  Dado una Ejecución activa del Job
  Cuando la IA pide cancel_backup_run y "ana" lo aprueba
  Entonces la Ejecución termina cancelada como si la cancelara "ana" y se libera su reserva

Escenario: la Ejecución ya terminó
  Dado esa solicitud y que la Ejecución termina antes de aprobarla
  Cuando "ana" la aprueba
  Entonces termina failed con approval_target_changed

Escenario: nunca directo
  Dado un cliente con MRTR
  Cuando llama a delete_backup_job
  Entonces recibe approval_required, nunca input_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Las cuatro operaciones: preparación con la IA y ejecución con el aprobador |
| Integración | Aprobación de extremo a extremo con el agente simulado de E4 |

## Notas de diseño
- **Cambio de la revisión del PR #19** (decisión del usuario D1, 2026-11-11, [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): aprobar `backup.create_job` y `backup.update_job` exige reautenticación con la contraseña; `backup.delete_job` y `backup.cancel_run`, no. La marca `RequiresReauthentication` y su comprobación las añade [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md), sin cambiar los escenarios de este issue.
- No usa MRTR: depende de 0272 y 0280 (que trae 0275), no de 0284 (N18). Necesita la ejecución de 0300 (excepción de orden, ver 0272).
- `UpdateJob` gana `enabled?` para que `backup.update_job` sea un único caso de uso en una transacción (N7). El nombre del Job y de los orígenes van en `aiText` (N5). Avisos de N4 según [backup.md §17.2](../../docs/modules/backup.md#172-operaciones-aprobables-de-backup).
- La API REST de Jobs no cambia; las operaciones llaman a los casos de uso de E4 con el aprobador en Sesión `Pwa`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
