---
id: 0326
titulo: Despachar la cola de entregas con lease, reintentos con espera creciente, caducidad y desactivación del canal
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0002]
depende_de: [0325]
estado: pendiente
---

## Contexto
Decisión del usuario: cola en BD que sobrevive a reinicios, reintentos con espera creciente durante unas horas y, tras muchos fallos seguidos, el canal se desactiva y se avisa en la PWA. Ver [notifications.md §8.1–§8.3](../../docs/modules/notifications.md#81-cola-y-despachador).

## Alcance
- Puerto `INotificationChannel` y `SendResult` (§4.1) con un canal falso para los tests.
- `DispatchNotifications` en `DeviceCloud.Jobs`: reclamo con *lease*, concurrencia 4 y 2 por host, relectura del canal antes de enviar, `Wake()` tras crear entregas.
- Reintentos (§8.2) con `Retry-After`, caducidad `DeliveryMaxAge` (6 h) y, en `approval.pending`, la de la solicitud; tope por canal y hora.
- Desactivación tras `ChannelDisableAfterFailures` (5) con `notifications.channel_disabled` en el centro de avisos y auditoría `notifications.channel.auto_disabled`.

## Fuera de alcance
- Adaptadores reales (0330, 0333). Canal Android (0334).

## Criterios de aceptación
```gherkin
Escenario: entrega correcta
  Dada una entrega Pending y un canal falso que responde Delivered
  Cuando corre el despachador
  Entonces queda Delivered y el contador de fallos del canal es 0

Escenario: reintento con espera creciente
  Dado un canal que responde Retry tres veces
  Cuando corre el despachador
  Entonces las esperas crecen (30 s, 1 min, 2 min ±20 %) y respeta un Retry-After de 10 min

Escenario: caducidad
  Dado un canal que nunca responde
  Cuando pasan 6 h
  Entonces la entrega queda Expired

Escenario: desactivación
  Dado un canal con 4 entregas fallidas seguidas
  Cuando la quinta acaba Failed
  Entonces el canal queda Disabled(too_many_failures), sus entregas Pending pasan a Dropped y "ana" ve notifications.channel_disabled en su centro de avisos y no por ese canal

Escenario: reinicio a mitad
  Dada una entrega Sending de un proceso que murió
  Cuando vence el lease
  Entonces vuelve a Pending y se envía otra vez con el mismo deliveryId

Escenario: permiso denegado, canal de un usuario desactivado
  Dado un canal Disabled(user_deactivated)
  Cuando el despachador lo relee
  Entonces la entrega pasa a Dropped sin enviarse

Escenario: error, el adaptador lanza
  Cuando el canal lanza una excepción no esperada
  Entonces se trata como Retry(unexpected) y el despachador sigue con las demás
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Calendario de reintentos con reloj falso; desactivación; topes |
| Integración | Despachador con PostgreSQL, dos instancias y reinicio del proceso |

## Notas de diseño
- Entrega al menos una vez; el receptor deduplica con el `deliveryId`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
