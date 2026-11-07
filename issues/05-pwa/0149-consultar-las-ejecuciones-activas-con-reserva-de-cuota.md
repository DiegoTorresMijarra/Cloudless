---
id: 0149
titulo: Consultar las Ejecuciones activas que retienen cuota por Espacio y por usuario (Q84)
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0025, ADR-0007]
depende_de: [0102, 0127]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q84](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): consulta de las Ejecuciones activas con reserva de cuota por Espacio y por usuario, solo del superadmin en Sesión `Pwa`, en la pantalla de cuotas, con acceso a cancelar ([Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [backup.md §14.1](../../docs/modules/backup.md#141-ejecuciones-activas-con-reserva-de-cuota-q84).

## Alcance
- `IStorageQueries.ListActiveQuotaReservationsByScopeAsync(spaceId?, userId?)` (aditivo) con el nombre del Espacio.
- Caso de uso `ListActiveReservations` en Backup y `GET /api/admin/backup/active-reservations?spaceId=&userId=` con la respuesta de backup.md §14.1 (sin `clientPath`), las reservas huérfanas como `runState: "orphan"` y el total.
- Política: superadmin en Sesión `Pwa`; si no, `403 interactive_session_required` o `403 superadmin_required`, auditado como `backup.access.denied`.

## Fuera de alcance
- Cancelar (ya existe: `POST /api/backup/runs/{id}/cancel`, 0127). Pantalla (0165).

## Criterios de aceptación
```gherkin
Escenario: Ejecuciones que retienen cuota en un Espacio
  Dado dos Ejecuciones activas con reservas de 3 GB y 1 GB en el Espacio "Lucía" y una de 2 GB en "Fotos familia"
  Cuando el superadmin llama a GET /api/admin/backup/active-reservations?spaceId={Lucía}
  Entonces obtiene las dos de "Lucía", ordenadas por remainingBytes, con Job, Dispositivo, usuario, inicio y última actividad, sin clientPath, y totals.remainingBytes 4 GB

Escenario: por usuario
  Dado las mismas reservas, todas de Dispositivos de "lucia"
  Cuando el superadmin filtra por userId de "lucia"
  Entonces obtiene las tres

Escenario: reserva huérfana
  Dado una reserva Active cuya Ejecución ya terminó y aún no ha pasado ReconcileReservations
  Cuando el superadmin consulta
  Entonces aparece con runState "orphan"

Escenario: error, los dos filtros a la vez
  Dado el superadmin
  Cuando pasa spaceId y userId
  Entonces responde 400 invalid_query

Escenario: permiso denegado a un admin
  Dado "marta" (admin) con el Espacio "Lucía" asignado
  Cuando llama a la consulta con spaceId de "Lucía"
  Entonces responde 403 superadmin_required y se audita backup.access.denied

Escenario: permiso denegado a un Token del superadmin
  Dado un Token del superadmin
  Cuando llama a la consulta
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Unión de reservas y Ejecuciones (reserva sin Ejecución, Ejecución terminal); permisos |
| Integración | Los escenarios con PostgreSQL; tras cancelar con `POST /api/backup/runs/{id}/cancel`, la reserva deja de aparecer |

## Notas de diseño
- Consultar no se audita (lectura).
- `400 invalid_query` es un código nuevo de esta consulta (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
