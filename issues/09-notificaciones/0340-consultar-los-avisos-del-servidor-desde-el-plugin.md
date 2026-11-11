---
id: 0340
titulo: Consultar los avisos del servidor desde el plugin con el tick de WorkManager y al abrir la app
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0039, ADR-0010, ADR-0033]
depende_de: [0241, 0246, 0250, 0334]
estado: pendiente
---

## Contexto
Decisión del usuario: sin UnifiedPush; el plugin consulta periódicamente con WorkManager (mínimo 15 min) y al abrir la app. Ver [app-android.md §19](../../docs/modules/app-android.md#19-ampliaciones-de-e9).

## Alcance
- En el tick de 0241 y al pasar a primer plano, con credencial `active`: `GET /api/notifications/device-feed` con el canal HTTP del motor; `401` → flujo de refresco y revinculación de E7; `429` → `Retry-After`.
- Canal de Android `server_alerts` «Avisos del servidor» (importancia según gravedad), `VISIBILITY_PRIVATE` con versión pública «Device Cloud: tienes un aviso»; texto plano.
- Deduplicación por `deliveryId` en `ShownServerNotice` (purga a 7 días) y `ack` de lo mostrado (también con `POST_NOTIFICATIONS` denegado).
- Rutas nuevas en la lista cerrada de la concha (`approval`, `approvals`, `inbox`, `files`, `account`, `health`, `notification-settings`) con parámetros UUID.
- `getDeviceStatus()` con `serverNotices`.

## Fuera de alcance
- Crear el canal (0341).

## Criterios de aceptación
```gherkin
Escenario: aviso del servidor
  Dado una entrega approval.pending en el feed
  Cuando corre el tick
  Entonces aparece en server_alerts y se acusa; tocarla abre /approvals/{id} en la PWA

Escenario: sin duplicados
  Dado un ack perdido por un corte de red
  Cuando el siguiente tick recibe la misma entrega
  Entonces no se muestra otra vez y se vuelve a acusar

Escenario: pantalla bloqueada
  Cuando llega un aviso con el móvil bloqueado
  Entonces se ve solo «Device Cloud: tienes un aviso»

Escenario: permiso denegado de notificaciones
  Dado POST_NOTIFICATIONS denegado
  Cuando llega una entrega
  Entonces no se muestra, se acusa y «Este móvil» lo indica

Escenario: error, ruta manipulada
  Dado una entrega con route "javascript:" o params no UUID
  Cuando se toca
  Entonces se ignora y la app abre el inicio

Escenario: sin credencial
  Dado el estado relink_required
  Cuando corre el tick
  Entonces no se consulta el feed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Consulta, deduplicación y acuse con `mockwebserver` |
| Unidad (Robolectric) | Notificaciones del canal y lista cerrada de rutas |

## Notas de diseño
- No programa trabajos nuevos: va con el tick que ya existe.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
