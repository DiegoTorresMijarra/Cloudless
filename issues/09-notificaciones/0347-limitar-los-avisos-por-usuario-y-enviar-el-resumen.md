---
id: 0347
titulo: Limitar los avisos con entregas externas por usuario y hora y enviar el resumen de los retenidos
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0038]
depende_de: [0316]
estado: pendiente
---

## Contexto
Sale de dividir 0316 en la revisión independiente del PR #20 (N12). Contra las tormentas de eventos, un usuario recibe como mucho un número de avisos por sus canales cada hora; el resto queda en el centro de avisos y se resume. Ver [notifications.md §7.4](../../docs/modules/notifications.md#74-deduplicación-agregación-y-límites).

## Alcance
- Tope `MaxExternalDeliveriesPerUserPerHour` (30, propuesta local) en `RecordNotice`: pasado el tope, el aviso entra en el centro de avisos sin entregas y suma `UserNotificationState.SuppressedCount`.
- `SendDigests` cada 15 min: si hay retenidos y vuelve a haber margen, un único `notifications.digest` por los canales con el recuento.
- Los obligatorios (`security.*`) no cuentan para el tope ni se retienen **(decisión local)**.

## Fuera de alcance
- Tope por canal y reparto entre usuarios del despachador (0326).

## Criterios de aceptación
```gherkin
Escenario: tope por hora
  Dado "ana" con 30 avisos con entregas en la última hora
  Cuando se registra el 31
  Entonces queda solo en el centro de avisos y SendDigests envía después un notifications.digest «Tienes 1 avisos nuevos en Device Cloud»

Escenario: un solo resumen
  Dado 200 avisos retenidos de "ana"
  Cuando corre SendDigests dos veces
  Entonces sale un único digest con el recuento y SuppressedCount vuelve a 0

Escenario: los avisos de seguridad no se retienen
  Dado "ana" en el tope
  Cuando se registra security.password_reset
  Entonces sale por sus canales

Escenario: permiso denegado, el tope de otro usuario no afecta
  Dado "pedro" en el tope
  Cuando se registra un aviso para "ana"
  Entonces "ana" lo recibe por sus canales

Escenario: error, canal desactivado al resumir
  Dado el único canal de "ana" desactivado
  Cuando corre SendDigests
  Entonces el digest queda en el centro de avisos sin entregas y el trabajo no falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tope y resumen con reloj falso |

## Notas de diseño
- El resumen nunca enumera los avisos retenidos: solo el recuento y el enlace `inbox`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
