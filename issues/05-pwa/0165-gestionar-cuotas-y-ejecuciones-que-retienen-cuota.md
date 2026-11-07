---
id: 0165
titulo: Gestionar cuotas por Espacio y por usuario y liberar las Ejecuciones que retienen cuota (Q84)
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0025, ADR-0027]
depende_de: [0056, 0080, 0149, 0163]
estado: pendiente
---

## Contexto
Cuotas por Espacio y por usuario (Q3), con el uso reservado por los backups (E4). Decisión del usuario sobre [Q84](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): en la pantalla de cuotas, el superadmin consulta las Ejecuciones activas con reserva por Espacio y por usuario y puede cancelarlas ([Q82](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta) y [backup.md §14.1](../../docs/modules/backup.md#141-ejecuciones-activas-con-reserva-de-cuota-q84).

## Alcance
- `/admin/quotas` con dos pestañas: Espacios (uso, reservado, cuota, porcentaje; editar cuota con `PUT /api/spaces/{id}/quota`) y usuarios (`GET /api/admin/users/{id}/storage` de los usuarios gestionables; editar con `PUT /api/admin/users/{id}/quota`). Barras con aviso al 80 % y al 100 %.
- Solo superadmin: sección «Ejecuciones que retienen cuota» del Espacio o usuario elegido (`GET /api/admin/backup/active-reservations`), con total, reservas huérfanas sin acción y «Cancelar Ejecución» (`POST /api/backup/runs/{id}/cancel`) con una confirmación que recuerda que el agente puede abrir otra y enlaza a ajustar la cuota o a revocar el Dispositivo.

## Fuera de alcance
- Valores por defecto de cuota (ajustes, 0167).

## Criterios de aceptación
```gherkin
Escenario: cambiar la cuota de un usuario
  Dado el superadmin en /admin/quotas, pestaña usuarios
  Cuando fija a "pablo" 20 GB
  Entonces la fila muestra la cuota nueva y su porcentaje

Escenario: liberar cuota retenida por un backup
  Dado una Ejecución activa del Dispositivo de "lucia" con 3 GB reservados en "Fotos familia"
  Cuando el superadmin elige "Fotos familia", ve la Ejecución y la cancela confirmando
  Entonces la Ejecución desaparece de la sección, el reservado del Espacio baja 3 GB y la auditoría tiene backup.run.cancelled_by_superadmin

Escenario: error, cuota no válida
  Dado el formulario de cuota
  Cuando se escribe -1
  Entonces el formulario lo rechaza y, si se fuerza, se muestra el mensaje de invalid_quota

Escenario: permiso denegado, un admin no ve las reservas
  Dado "marta" (admin) con "Fotos familia" asignado
  Cuando abre /admin/quotas
  Entonces ve la cuota de "Fotos familia" pero no la sección de Ejecuciones, y la API responde 403 superadmin_required si la llama

Escenario: permiso denegado, un admin y usuarios no asignados
  Dado "marta" sin "ana" asignada
  Cuando intenta fijar la cuota de "ana" por la API
  Entonces responde 403 user_not_manageable y la PWA no muestra a "ana"

Escenario: accesibilidad
  Dado /admin/quotas con barras de uso
  Cuando se recorre con el teclado
  Entonces las barras tienen texto accesible con el porcentaje y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Cálculo y presentación del porcentaje con lo reservado; visibilidad por rol |
| E2E (Playwright) | Los escenarios, con una Ejecución activa creada por un agente simulado por HTTP (cliente de pruebas de E4) |

## Notas de diseño
- Cancelar solo libera la reserva de esa Ejecución (Q84); la pantalla lo dice antes de confirmar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
