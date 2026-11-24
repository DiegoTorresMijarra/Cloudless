---
id: 0413
titulo: Editar Destinos S3 (conexión, credenciales y Object Lock) y deshabilitarlos o habilitarlos
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0037, ADR-0025, ADR-0049]
depende_de: [0412]
estado: pendiente
---

## Contexto
Sale de dividir el issue de alta de Destinos S3 en la revisión del PR #23. La edición, la rotación de credenciales y Object Lock (U1: `GOVERNANCE` por defecto, `COMPLIANCE` avanzado con tope, reautenticación para activarlo, cambiar de modo o alargar la papelera) van aquí. Ver [replication.md §18.4 y §18.9](../../docs/modules/replication.md#184-reglas-de-configuración).

## Alcance
- `UpdateReplicaTarget` (`If-Match`): nombre, papelera remota, ventana, ancho de banda, verificación; conexión o credenciales con prueba `replica_key`, test correcto (incluidas las reglas de ciclo de vida) y marcador remoto del propio Destino (`remote_marker_mismatch`).
- **Object Lock**: activar, cambiar de modo (`Governance` ↔ `Compliance`) o subir `RemoteTrashDays` con Object Lock activo exige prueba `replica_key`; `Compliance` con `RemoteTrashDays + ObjectLockRenewSlack` ≤ 90, es decir, `RemoteTrashDays` ≤ 83 (`compliance_retention_too_long`, ADR-0049, D4); la comprobación vale al activar `Compliance`, al pasar de `Governance` a `Compliance` y al subir `RemoteTrashDays` con `Compliance` activo; solo si el contenedor lo admite (`object_lock_not_supported`) y la función está disponible (`object_lock_unavailable`). La respuesta incluye la fecha de fin de la retención de lo subido (`retainUntilMax`) y la estimación de renovaciones.
- `DisableTarget` y `EnableTarget` ampliados: deshabilitar libera las retenciones (0420 lo consume con un evento interno); habilitar uno `server_restored`, `remote_taken_over` o `secrets_unreadable` → `target_requires_reconnect`; un `ReadOnly` se puede deshabilitar y habilitar.
- Auditoría `replication.replica.target.updated` (valores anterior y nuevo, nunca credenciales), `.disabled` y `.enabled`.

## Fuera de alcance
- Reconectar (0426). Baja (0427). Las pantallas (0437).

## Criterios de aceptación
```gherkin
Escenario: cambio de credenciales
  Dado un Destino Active
  Cuando el superadmin cambia las credenciales con prueba y test correcto
  Entonces se guardan protegidas y el valor anterior se descarta

Escenario: cambio de credenciales sin prueba
  Cuando las cambia sin reauthProof
  Entonces 403 reauthentication_required

Escenario: activar Object Lock
  Dado un contenedor con Object Lock y la función disponible
  Cuando el superadmin activa Object Lock Governance con una prueba replica_key
  Entonces el Destino queda en Governance y la respuesta trae la fecha de fin de la retención

Escenario: alargar la papelera con Object Lock sin prueba
  Dado un Destino con Object Lock
  Cuando sube RemoteTrashDays de 30 a 60 sin reauthProof
  Entonces 403 reauthentication_required

Escenario: Compliance demasiado largo
  Cuando cambia a Compliance con papelera de 120 días
  Entonces 400 invalid_replica_settings (compliance_retention_too_long)

Escenario: Compliance con la papelera en el límite de la retención total
  Dado un Destino con Compliance y papelera de 83 días
  Cuando sube RemoteTrashDays a 84
  Entonces 400 invalid_replica_settings (compliance_retention_too_long)
  Y con 83 se acepta

Escenario: bajar la papelera sin prueba
  Dado un Destino con Object Lock
  Cuando baja RemoteTrashDays de 30 a 20
  Entonces se acepta sin prueba (no alarga retenciones)

Escenario: habilitar tras restaurar
  Dado un Destino Disabled(server_restored)
  Cuando se intenta habilitar
  Entonces 409 target_requires_reconnect

Escenario: permiso denegado
  Dado un admin en su Sesión Pwa
  Cuando pide PATCH /api/replication/targets/{id}
  Entonces 403 superadmin_required

Escenario: conflicto de versión
  Cuando dos superadmins editan a la vez
  Entonces el segundo recibe 412 precondition_failed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Qué cambios piden prueba, reglas de Object Lock, permisos, `If-Match` |
| Integración | Rutas con PostgreSQL y el motor S3 local |

## Notas de diseño
- Desactivar Object Lock no acorta las retenciones puestas; la respuesta lo dice.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
