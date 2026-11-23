---
id: 0372
titulo: Reiniciar credenciales y estados vivos de cada módulo tras restaurar
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0008, ADR-0038]
depende_de: [0371]
estado: pendiente
---

## Contexto
Decisión del usuario: al restaurar se regeneran las claves, con estas consecuencias: Sesiones, refresh tokens y Tokens revocados o inválidos; Dispositivos que se revinculan; secretos de canales y suscripciones Web Push que se reintroducen o renuevan; cursores inválidos. Ver [replication.md §8.1](../../docs/modules/replication.md#81-comando), pasos 6–7.

## Alcance
- `IPostRestoreStep` en `Replication.Contracts` y los pasos de cada módulo, en orden: Identity (10: Tokens revocados, Dispositivos en `relink_required` con motivo `restored_from_export`, Invitaciones invalidadas), Approvals (20), Backup (30: Ejecuciones `Abandoned(server_restored)`, reservas liberadas), Ingest (40: subidas caducadas), Notifications (50: webhooks `Disabled(secret_unreadable)`, Web Push borrados, entregas descartadas), Replication (60: Ejecuciones `Interrupted(server_restored)`), Storage (70: miniaturas reencoladas).
- Cada paso idempotente y auditado con sus recuentos; `replication.restore.completed` al final (o `.failed` con el paso que falló; el comando se puede repetir).
- Primer arranque normal tras restaurar: se generan el anillo, las claves de OpenIddict y las VAPID.

## Fuera de alcance
- La prueba de extremo a extremo (0373).

## Criterios de aceptación
```gherkin
Escenario: credenciales tras restaurar
  Dado un servidor reconstruido
  Cuando arranca
  Entonces ningún refresh token ni Token anterior vale (401), los Dispositivos están en relink_required y la reconciliación de avisos crea device.relink_required para sus dueños

Escenario: canales de avisos
  Dado un webhook y una suscripción Web Push antes del export
  Cuando se restaura
  Entonces el webhook queda Disabled(secret_unreadable) y la suscripción ya no existe

Escenario: repetir el comando
  Dado un comando interrumpido en el paso de Backup
  Cuando se repite
  Entonces los pasos ya hechos no cambian nada y termina

Escenario: permiso denegado, Token antiguo
  Dado un Token dc_ai_ emitido antes del export
  Cuando se usa en /mcp tras restaurar
  Entonces 401 invalid_token

Escenario: error, un paso falla
  Cuando el paso de Notifications lanza una excepción
  Entonces se audita replication.restore.failed con el paso y el comando sale con error
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada paso con *fakes* e idempotencia |
| Integración | Todos los pasos con PostgreSQL sobre una base restaurada |

## Notas de diseño
- Las contraseñas siguen valiendo (sus hashes viajan, provisional [Q127](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
