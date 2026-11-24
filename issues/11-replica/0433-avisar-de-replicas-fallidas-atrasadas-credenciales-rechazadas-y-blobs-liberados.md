---
id: 0433
titulo: Avisar de réplicas fallidas o atrasadas, credenciales rechazadas y Blobs liberados
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0020, ADR-0038, ADR-0044]
depende_de: [0324, 0387, 0432]
estado: pendiente
---

## Contexto
Decisión del usuario: al catálogo de Notifications se añaden la pasada fallida o con errores, la réplica atrasada, las credenciales rechazadas y los Blobs liberados al vencer la retención. Ver [notifications.md §18](../../docs/modules/notifications.md#18-ampliaciones-de-e11).

## Alcance
- Tipos `replica.run_failed`, `replica.overdue`, `replica.credentials_rejected` y `replica.blobs_released` con destinatarios, gravedad, plantillas, enlaces (`replica-target`, `replica-run`), agregación y reconciliación de notifications.md §18.1–§18.2.
- **Un aviso por hecho** (auditoría de coherencia, 2026-11-24, I13, decisión del usuario): `replica.run_failed` excluye `remote_taken_over`, `secrets_unreadable`, `credentials_rejected` y `provider_behind`, que tienen su propio aviso; ya no es `Critical` con `remote_taken_over`.
- Revisión del PR #23: `replica.target_disabled` (`Critical`, secretos ilegibles o relevo), `replica.provider_behind`, y el aviso del sistema existente `system.maintenance_failed` con el trabajo `gc_holds_unavailable` (GC en modo seguro).
- Catálogo cerrado de motivos traducidos.
- Sin aviso de éxito; `window_closed` y `Cancelled` no avisan.

## Fuera de alcance
- Centro de avisos y canales (existen desde E9).

## Criterios de aceptación
```gherkin
Escenario: réplica fallida
  Dado dos superadmins activos y una Ejecución Failed(container_not_found)
  Cuando se publica ReplicaRunFinished
  Entonces cada uno recibe replica.run_failed con el motivo traducido y sin rutas ni endpoint

Escenario: un aviso por hecho
  Dado Ejecuciones Failed con remote_taken_over, secrets_unreadable, credentials_rejected y provider_behind, y sus eventos ReplicaTargetDisabled, ReplicaCredentialsRejected y ReplicaProviderBehind
  Cuando los procesa Notifications
  Entonces cada hecho crea un solo aviso (replica.target_disabled, replica.credentials_rejected o replica.provider_behind) y ninguno crea replica.run_failed

Escenario: agregación
  Dado tres Ejecuciones fallidas del mismo vínculo en 24 h
  Cuando se publican
  Entonces solo sale una entrega por canal

Escenario: secretos ilegibles
  Cuando se publica ReplicaTargetDisabled con secrets_unreadable
  Entonces los superadmins reciben replica.target_disabled con gravedad Critical

Escenario: GC en modo seguro
  Cuando Storage publica el fallo de mantenimiento gc_holds_unavailable
  Entonces los superadmins reciben system.maintenance_failed una vez por episodio

Escenario: ventana cerrada
  Cuando una Ejecución termina Interrupted(window_closed)
  Entonces no se crea ningún aviso

Escenario: Blobs liberados
  Cuando se publica ReplicaBlobsReleased(expired) con 12 Blobs
  Entonces los superadmins reciben replica.blobs_released con el recuento y el tamaño

Escenario: permiso denegado, usuario sin rol
  Dado un usuario user
  Cuando se publica cualquier evento de réplica
  Entonces no recibe aviso

Escenario: aviso perdido
  Dado un ReplicaOverdue cuyo manejador falló
  Cuando pasa la reconciliación de Notifications
  Entonces se crea el aviso una sola vez
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Destinatarios, plantillas, «Ocultar nombres», agregación |
| Integración | Reconciliación con `IReplicationQueries` |

## Notas de diseño
- `{destino}` saneado como `{canal}`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
