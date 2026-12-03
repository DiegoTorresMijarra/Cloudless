# ADR-0049: Tope de retención total con `COMPLIANCE` y readopción de discos tras una instancia nueva

- Estado: Aceptado (decisiones del usuario D4 y D5 del 2026-11-24, auditoría de coherencia del proyecto: el tope de 90 días se aplica a la retención total y `AdoptDisk` admite un marcador con el mismo `targetId` y otro `instanceId` en un Destino `server_restored`, conservando el export y la papelera, con confirmación y reautenticación si el perfil lleva volcado; la fórmula con `ObjectLockRenewSlack` y las condiciones de detalle de la readopción son propuesta del agente)
- Fecha: 2026-11-24
- Complementa a [ADR-0044](0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (punto 8, Object Lock) y a [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (punto 5, identificador de instancia). No los sustituye ni cambia su decisión

## Contexto y problema
La auditoría de coherencia del 2026-11-24 encontró dos huecos.

**Tope de `COMPLIANCE`** (M12, E11). [ADR-0044](0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) limita a 90 días la retención con Object Lock en modo `COMPLIANCE`; el usuario fijó ese tope en la revisión del PR #23 (U1) y ADR-0044 lo etiqueta como «propuesta local». Cada objeto se sube con retención hasta `ahora + RemoteTrashDays + ObjectLockRenewSlack` (7 días, propuesta local; [replication-s3.md §11](../modules/replication-s3.md#11-papelera-remota-y-object-lock)). Sin embargo, la validación de [replication.md](../modules/replication.md) solo limita `RemoteTrashDays` a 90. Con `RemoteTrashDays = 90`, la retención real llegaría a 97 días, por encima del tope que nadie, ni el superadmin, podría acortar.

**Readopción tras `--new-instance-id`** (I18, E10). [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) dice que `restore-from-export --new-instance-id` regenera el `InstanceId` «y los discos se adoptan de nuevo». Pero el marcador de cada disco conserva el `instanceId` antiguo, así que la validación de [replication.md §5.2](../modules/replication.md#52-marcador) lo clasifica como `Unknown` («otra instancia»). `AdoptDisk` solo admite marcadores en `IdentityMismatch`. El único camino era registrar el disco como nuevo, perdiendo la relación con el export y su papelera.

Decisiones del usuario (2026-11-24):
- **D4**: el tope de 90 días se aplica a la **retención total**: con `COMPLIANCE`, `RemoteTrashDays` ≤ 83, de modo que `RemoteTrashDays + 7` ≤ 90.
- **D5**: **`AdoptDisk` también admite un marcador con el mismo `targetId` y distinto `instanceId`** cuando el Destino está en `server_restored`. Conserva el export y la papelera, y pide confirmación, más la reautenticación si el perfil lleva volcado.

## Opciones consideradas
- **Tope**: (A) limitar solo `RemoteTrashDays` a 90, como estaba: la retención real supera el tope; (B) **limitar la suma** de la papelera remota y la holgura de renovación; (C) reducir la holgura con `COMPLIANCE`: cambia la renovación solo en un modo y deja menos margen ante relojes distintos.
- **Readopción**: (A) registrar el disco como nuevo: pierde el export y la papelera del disco; (B) **ampliar `AdoptDisk`** a ese caso concreto; (C) reescribir los marcadores en la reconstrucción: el comando no tiene los discos conectados y no debe escribir en ellos.

## Decisión
**Tope B y readopción B.**

1. **Retención total con `COMPLIANCE`** (D4). Con Object Lock en modo `COMPLIANCE`, la validación exige `RemoteTrashDays + ObjectLockRenewSlack ≤ ComplianceMaxRetentionDays` **(fórmula: propuesta del agente)**. Con los valores actuales (`ObjectLockRenewSlack` = 7 y `ComplianceMaxRetentionDays` = 90) da **`RemoteTrashDays` ≤ 83**. Si no se cumple: `invalid_replica_settings` con `compliance_retention_too_long`, el código que ya existe. Se aplica:
   - al activar Object Lock en `COMPLIANCE`;
   - al cambiar de `GOVERNANCE` a `COMPLIANCE`;
   - al cambiar `RemoteTrashDays` con `COMPLIANCE` activo.

   Como la renovación (`RenewObjectLock`) alarga la retención hasta `ahora + RemoteTrashDays + ObjectLockRenewSlack`, ningún objeto queda bloqueado más de 90 días desde cualquier momento. `GOVERNANCE` no cambia: su retención no tiene tope.
2. **Readopción de un disco tras una instancia nueva** (D5). `AdoptDisk` admite, además del caso `IdentityMismatch`, un marcador que cumpla todo esto:
   - mismo `targetId` que un Destino de esta instancia en **`Disabled(server_restored)`**;
   - `instanceId` distinto del actual;
   - mismo `registrationId` y misma identidad del sistema de ficheros (`fsUuid`, o tipo y tamaño si no hay UUID) que el Destino **(propuesta del agente)**. Si la identidad del sistema de ficheros no coincide, se sigue tratando como un marcador copiado y no se adopta por este camino.

   Efectos:
   - la adopción **reescribe el `instanceId` del marcador** con el de la instancia actual y **conserva** el contenido del disco: el export, el manifiesto del export y la papelera del disco **(lo de reescribir el marcador es propuesta del agente)**;
   - pide **confirmación** explícita en la PWA;
   - si el perfil del Destino lleva volcado, exige la **prueba de reautenticación** `export_dump`, como cualquier adopción con volcado (ADR-0042, punto 6);
   - la puede hacer el **dueño** del Destino en una Sesión `Pwa`: el superadmin para los Destinos del servidor y el dueño del PC para los de un PC **(propuesta del agente)**;
   - **no reactiva** el Destino: sigue en `Disabled(server_restored)` hasta que su dueño lo reactiva a mano, como dice ADR-0042 **(propuesta del agente)**;
   - se audita como cualquier `AdoptDisk`.

   El nombre del estado del marcador que identifica este caso (hoy cae en `Unknown`) y sus escenarios se fijan en [replication.md §5.2 y §6](../modules/replication.md#6-casos-de-uso), al propagar esta decisión.

## Consecuencias
- Positivas:
  - Con `COMPLIANCE`, ningún objeto de la réplica queda bloqueado más de 90 días, también contando la holgura de renovación.
  - Un servidor reconstruido con `--new-instance-id` recupera sus discos de export sin perder el export ni su papelera, y sin escribir en ellos durante la reconstrucción.
- Negativas:
  - La papelera remota máxima con `COMPLIANCE` baja a 83 días, y depende de la holgura configurada.
  - `AdoptDisk` gana un segundo caso, con sus propios escenarios y errores.
- Implementación: [replication.md §5.2 y §6](../modules/replication.md#52-marcador) y [replication-s3.md §11](../modules/replication-s3.md#11-papelera-remota-y-object-lock) e issues 0361, 0375 y 0398 (D5) y 0399 y 0413 (D4). Los propaga el PR 4 del plan de la auditoría de coherencia.
