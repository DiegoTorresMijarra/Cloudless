---
id: 0372
titulo: Definir el contrato de los pasos de reinicio tras restaurar y reiniciar Identity y Approvals
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0008, ADR-0036]
depende_de: [0040, 0371]
estado: pendiente
---

## Contexto
Decisión del usuario: al restaurar se regeneran las claves, con estas consecuencias: Sesiones, refresh tokens y Tokens revocados o inválidos; Dispositivos que se revinculan; cursores inválidos. En la revisión del PR #22 (U1, Q127) las contraseñas tampoco viajan. Ver [replication.md §8.1](../../docs/modules/replication.md#81-comando), paso 6, e [identity.md §17.2](../../docs/modules/identity.md#172-reinicio-tras-reconstruir). Este issue sale de dividir el 0372 original (revisión del PR #22); los pasos del resto de módulos están en 0398.

## Alcance
- Contrato `IPostRestoreStep` (`Name`, `Order`, `RunAsync`) en `Replication.Contracts`, su ejecución ordenada desde el comando con el progreso de 0370 (cada paso terminado se anota) y la auditoría `replication.restore.completed` / `.failed` con el paso que falló.
- Paso de **Identity** (orden 10): Tokens revocados con motivo `restored_from_export`; Dispositivos no revocados con `CredentialId = null`, `RelinkRequiredAt = ahora` y `RelinkRequiredReason = restored_from_export` (resuelve la referencia `Device.CredentialId` del catálogo de 0359); Invitaciones vigentes invalidadas; usuarios sin credencial (no viajan, U1); auditoría `identity.restore.reset`.
- Que `identity recover --user <superadmin>` (0040) funcione sin `UserCredential` y que después el superadmin pueda emitir Invitaciones `PasswordReset` al resto.
- Paso de **Approvals** (orden 20): `Pending` → `Expired`, `Executing` → `Interrupted`; auditoría `approvals.restore.reset`.

## Fuera de alcance
- Pasos de Backup, Ingest, Notifications, Replication y Storage (0398); la prueba de extremo a extremo (0373).

## Criterios de aceptación
```gherkin
Escenario: credenciales tras restaurar
  Dado un servidor reconstruido
  Cuando arranca
  Entonces ningún refresh token ni Token anterior vale (401), los Dispositivos están en relink_required con motivo restored_from_export y la reconciliación de avisos crea device.relink_required

Escenario: contraseñas tras restaurar
  Dado un servidor reconstruido
  Cuando "ana" intenta iniciar sesión con su contraseña antigua
  Entonces 401 invalid_credentials; tras identity recover del superadmin y una Invitación PasswordReset, "ana" fija una nueva y entra

Escenario: repetir el comando
  Dado un comando interrumpido después del paso de Identity
  Cuando se repite
  Entonces el paso de Identity no se vuelve a ejecutar y sigue el de Approvals

Escenario: permiso denegado, Token antiguo
  Dado un Token dc_ai_ emitido antes del export
  Cuando se usa en /mcp tras restaurar
  Entonces 401 invalid_token

Escenario: error, un paso falla
  Cuando el paso de Approvals lanza una excepción
  Entonces se audita replication.restore.failed con el paso y el comando sale con error, listo para reanudarse
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Orden y progreso de los pasos con *fakes*; idempotencia de cada paso |
| Integración | Identity y Approvals sobre una base restaurada con PostgreSQL; `identity recover` sin credencial |

## Notas de diseño
- Los pasos no publican eventos uno a uno: la reconciliación de Notifications recrea los avisos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
