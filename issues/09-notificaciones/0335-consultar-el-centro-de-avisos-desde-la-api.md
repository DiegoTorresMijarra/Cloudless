---
id: 0335
titulo: Consultar el centro de avisos desde la API con contador, marcar leído y retención de 30 días
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0038, ADR-0025]
depende_de: [0316]
estado: pendiente
---

## Contexto
Decisión del usuario: centro de avisos en la PWA con contador de no leídas, marcar como leído e historial de 30 días (propuesta local). Ver [notifications.md §10](../../docs/modules/notifications.md#10-centro-de-avisos).

## Alcance
- `GET /api/notifications/inbox` (cursor, `unreadOnly`), `…/summary`, `…/{id}` (para el enlace de Web Push, N6), `POST …/{id}/read`, `POST …/read-all {upTo}`; solo Sesión `Pwa` y solo los propios.
- `PurgeNotices` diario (30 días y 1000 por usuario) y purga de entregas terminadas a los 7 días.

## Fuera de alcance
- Pantalla (0336).

## Criterios de aceptación
```gherkin
Escenario: contador
  Dado "ana" con 3 avisos sin leer
  Cuando pide summary y marca uno como leído
  Entonces unread pasa de 3 a 2; repetir read responde 204 sin cambios

Escenario: permiso denegado, aviso de otro
  Cuando "pedro" marca como leído un aviso de "ana"
  Entonces responde 404 notice_not_found y se audita notifications.access.denied

Escenario: permiso denegado fuera de Pwa
  Dado una API key o una Sesión OAuthClient de "ana"
  Cuando piden el centro de avisos
  Entonces reciben 403 interactive_session_required; una Sesión Device recibe 403 session_kind_not_allowed (U3)

Escenario: un aviso concreto (N6)
  Cuando "ana" pide GET /api/notifications/inbox/{id} de un aviso suyo
  Entonces responde 200 con su enlace; con el id de un aviso de "pedro", 404 notice_not_found

Escenario: retención
  Dado un aviso de hace 31 días
  Cuando corre PurgeNotices
  Entonces desaparece

Escenario: error, cursor manipulado
  Cuando envía un cursor inválido
  Entonces responde 400 invalid_cursor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos y paginación |
| Integración | Endpoints y purga con PostgreSQL |

## Notas de diseño
- Cursor opaco como el de los listados de E5.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
