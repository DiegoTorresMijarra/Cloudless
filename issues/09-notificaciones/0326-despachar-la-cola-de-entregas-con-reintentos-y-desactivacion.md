---
id: 0326
titulo: Despachar la cola de entregas con lease, reintentos con espera creciente, caducidad y desactivación del canal
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0002]
depende_de: [0319, 0325]
estado: pendiente
---

## Contexto
Decisión del usuario: cola en BD que sobrevive a reinicios, reintentos con espera creciente durante unas horas y, tras muchos fallos seguidos, el canal se desactiva y se avisa en la PWA. Ver [notifications.md §8.1–§8.3](../../docs/modules/notifications.md#81-cola-y-despachador).

## Alcance
- Puerto `INotificationChannel` y `SendResult` (§4.1) con un canal falso para los tests.
- `DispatchNotifications` en `DeviceCloud.Jobs`: reclamo con *lease*, concurrencia 4 y 2 por host, relectura del canal antes de enviar, `Wake()` tras crear entregas.
- Reintentos (§8.2) con `Retry-After`, caducidad `DeliveryMaxAge` (6 h) y, en `approval.pending`, la de la solicitud; tope por canal y hora.
- Desactivación tras `ChannelDisableAfterFailures` (5) con `notifications.channel_disabled` en el centro de avisos y auditoría `notifications.channel.auto_disabled`.
- **Cambios de la revisión del PR #20**:
  - **N3**: un `Expired` sin ninguna respuesta HTTP del destino, o durante un corte general (todos los destinos distintos de la última hora, al menos 3, fallando por red), no cuenta para la desactivación.
  - **N4**: lote reclamado por turnos entre destinatarios, `PerUserConcurrency` (2), y factor 4 en la espera si se repite el tiempo agotado.
  - **N7**: en Web Push, una entrega `security.*` se envía aunque la Sesión ya no esté activa si se revocó después de crearse el aviso (`GetSessionStateAsync`, de 0319); después se borra la suscripción.

## Fuera de alcance
- Adaptadores reales (0330, 0333). Canal Android (0334).

## Criterios de aceptación
```gherkin
Escenario: entrega correcta
  Dada una entrega Pending y un canal falso que responde Delivered
  Cuando corre el despachador
  Entonces queda Delivered y el contador de fallos del canal es 0

Escenario: tope por canal y hora
  Dado un canal con 60 entregas enviadas en la hora (MaxDeliveriesPerChannelPerHour) y 5 entregas Pending más
  Cuando el despachador las reclama
  Entonces las 5 se posponen a la hora siguiente, no se pierden ni cuentan como fallos y se audita el aplazamiento agregado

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

Escenario: caducidad sin respuesta no desactiva (N3)
  Dado un canal cuyo destino no responde nunca (solo tiempos agotados)
  Cuando caducan cinco entregas seguidas
  Entonces el canal sigue Active y su contador de fallos no cambia; con cinco respuestas 400 sí se desactiva

Escenario: reparto entre usuarios (N4)
  Dado 200 entregas Pending de "ana" y 3 de "pedro"
  Cuando el despachador reclama un lote de 50
  Entonces el lote incluye las 3 de "pedro" y como mucho 2 de "ana" están en Sending a la vez

Escenario: tiempos agotados repetidos (N4)
  Dado una entrega cuyo segundo intento también agota el tiempo
  Cuando se calcula el siguiente intento
  Entonces la espera crece con factor 4 en vez de 2

Escenario: aviso de seguridad tras revocar la Sesión (N7)
  Dado un security.password_reset creado a las 10:00 y la Sesión de la suscripción revocada a las 10:01
  Cuando se envía a las 10:02
  Entonces se entrega y después se borra la suscripción; un backup.run_failed en el mismo caso queda Dropped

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
