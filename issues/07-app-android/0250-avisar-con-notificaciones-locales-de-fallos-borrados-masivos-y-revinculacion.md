---
id: 0250
titulo: Avisar con notificaciones locales de Ejecuciones fallidas, borrados masivos pendientes y revinculación
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0020, ADR-0033]
depende_de: [0170, 0171, 0236, 0241, 0246]
estado: pendiente
---

## Contexto
Decisión del usuario: notificaciones locales cuando una Ejecución falla, cuando hay borrados masivos pendientes de confirmar o cuando hay que revincular, con canales configurables; el resto de avisos (Web Push, webhooks) son de E9. Ver [app-android.md §10](../../docs/modules/app-android.md#10-notificaciones).

## Alcance
- Reglas del motor (con `AlertState` para no repetir): Ejecución `failed` (incluida `quota_exceeded`), como mucho una por Job cada 24 h; `deletions.pendingConfirmation > 0` al cerrar el plan, una por Ejecución; `RelinkRequired`, una hasta que se resuelve; `426`, una por versión; se retiran al resolverse.
- Toque de la notificación → `navigate` con un identificador de la lista cerrada (`device-status`, `job-runs`, `pending-deletions`, `relink`, `update`) y parámetros validados; la PWA abre la pantalla (informe de 0170, confirmación de 0171, revinculación de 0247).
- Versión pública sin detalles en la pantalla bloqueada (0236).

## Fuera de alcance
- Notificación de actualización disponible (0251). Avisos del servidor (E9).

## Criterios de aceptación
```gherkin
Escenario: Ejecución fallida
  Dado una Ejecución del Job "Fotos" que termina failed por quota_exceeded
  Cuando el motor la cierra
  Entonces aparece una notificación en backup_alerts que abre el informe de esa Ejecución

Escenario: sin repetir
  Dado una notificación de fallo de "Fotos" hace 3 h
  Cuando falla otra Ejecución de "Fotos"
  Entonces no aparece otra notificación

Escenario: borrados masivos pendientes
  Dado un cierre con pendingConfirmation 150
  Cuando el motor lo recibe
  Entonces aparece «150 borrados esperan tu confirmación» que abre la pantalla de confirmación del Job

Escenario: revinculación
  Dado el motor que pasa a RelinkRequired
  Cuando ocurre
  Entonces aparece una notificación que abre «Revincular» y desaparece al revincular

Escenario: permiso denegado de notificaciones
  Dado POST_NOTIFICATIONS denegado
  Cuando falla una Ejecución
  Entonces no se muestra nada, el motor no falla y «Este móvil» muestra el fallo

Escenario: error, ruta de notificación manipulada
  Dado un Intent con una ruta que no está en la lista cerrada o con un jobId que no es un UUID
  Cuando llega a la concha
  Entonces se ignora y la app abre la pantalla de inicio
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Reglas de aviso y de repetición con `AlertState` |
| Unidad (Robolectric) | Construcción de las notificaciones, lista cerrada de rutas |
| Integración (emulador) | Toque de la notificación con UI Automator hasta la pantalla correcta |

## Notas de diseño
- E9 podrá reutilizar los canales.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
