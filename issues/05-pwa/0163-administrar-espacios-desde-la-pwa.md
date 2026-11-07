---
id: 0163
titulo: Administrar Espacios desde la PWA: alta, edición, cuota, propietario, eliminación y reasignación
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0023, ADR-0025, ADR-0027]
depende_de: [0036, 0068, 0069, 0081, 0082, 0153]
estado: pendiente
---

## Contexto
Administración por rol de los Espacios sobre la API de E2 con las reglas de E3 (0050, 0068, 0069, 0081, 0082): el superadmin gestiona todos; un admin, los asignados (también los de sus usuarios asignados, Q53); el Espacio personal de un usuario desactivado lo elimina o reasigna solo el superadmin (Q67). Ver [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta).

## Alcance
- `/admin/spaces`: listado con uso, cuota, propietario, tipo y marca de propietario desactivado (`ownerInactive`); filtro por propietario.
- Alta (`POST /api/spaces`) con propietario elegido entre los usuarios gestionables, cuota y valores por defecto de los ajustes; renombrado (`PATCH`); cuota (`PUT …/quota`); cambio de propietario (`PUT …/owner`) con los mensajes de `cannot_take_ownership`, `owner_change_requires_superadmin`, `personal_space_owner_fixed` y `space_owner_changed`; eliminación con el nombre escrito (`confirmation_mismatch`, `personal_space_in_use`).
- Reasignación de los Espacios de un usuario desactivado desde su detalle (`POST /api/admin/users/{id}/spaces/reassign`), solo con los destinos permitidos.

## Fuera de alcance
- Política de versionado y papelera (0164). Cuotas de usuario (0165).

## Criterios de aceptación
```gherkin
Escenario: el superadmin crea un Espacio compartido
  Dado el superadmin en /admin/spaces
  Cuando crea "Fotos familia" con propietaria "lucia" y cuota 50 GB
  Entonces aparece en la lista con su uso a 0 y "lucia" lo ve en /files

Escenario: eliminar con el nombre escrito
  Dado el Espacio "Pruebas"
  Cuando el superadmin pulsa eliminar y escribe "Prueba" (mal)
  Entonces el botón sigue desactivado; al escribir "Pruebas" y confirmar, el Espacio pasa a "eliminándose" y desaparece después

Escenario: error, cambio de propietario concurrente
  Dado dos sesiones del superadmin con el detalle de "Fotos familia"
  Cuando la primera cambia el propietario y la segunda también
  Entonces la segunda ve el mensaje de space_owner_changed y recarga

Escenario: permiso denegado, un admin no se nombra propietario
  Dado "marta" (admin) con "Viajes Pablo" asignado
  Cuando intenta nombrarse propietaria
  Entonces ve el mensaje de cannot_take_ownership y nada cambia

Escenario: permiso denegado, un admin no ve Espacios no asignados
  Dado "marta" con solo "Viajes Pablo" asignado
  Cuando abre /admin/spaces
  Entonces solo ve "Viajes Pablo" (y los de sus usuarios asignados)

Escenario: reasignar los Espacios de un usuario desactivado
  Dado "ana" desactivada con dos Espacios
  Cuando el superadmin los reasigna a "lucia" desde el detalle de "ana"
  Entonces los dos Espacios aparecen con propietaria "lucia"

Escenario: accesibilidad
  Dado /admin/spaces y el formulario de alta
  Cuando se recorren con el teclado
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formularios y validación del nombre escrito; acciones por rol |
| E2E (Playwright) | Los escenarios con superadmin, admin y user |

## Notas de diseño
- Las acciones no permitidas no se muestran; si el servidor responde `403` o `409`, se muestra el mensaje de su `code`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
