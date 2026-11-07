---
id: 0161
titulo: Gestionar la papelera de un Espacio desde la PWA
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0027]
depende_de: [0062, 0154]
estado: pendiente
---

## Contexto
E2 dejó la papelera por Espacio con restauración, purga, vaciado y caducidad (0061, 0062). E5 hace la pantalla, con la ruta original recortada por Q55 (0139). Ver [pwa.md §3](../../docs/modules/pwa.md#3-rutas-y-pantallas-por-rol).

## Alcance
- `/files/:nodeId/trash`: raíces de papelera del Espacio (`GET /api/spaces/{id}/trash`, filtradas por `read`) con ruta original recortada, fecha, autor, tamaño y caducidad; carga por cursor.
- «Restaurar» (con `newName` si `name_conflict`), «Eliminar definitivamente» con confirmación y «Vaciar papelera» (`admin` sobre la raíz) con confirmación que muestra cuántas raíces se purgarán.
- Mensajes de `parent_in_trash`, `purge_in_progress`, `device_root_conflict` y `confirmation_required`.

## Fuera de alcance
- Política de `TrashDays` del Espacio (0164).

## Criterios de aceptación
```gherkin
Escenario: restaurar con otro nombre
  Dado "lucia" con "a.txt" en la papelera y otro "a.txt" activo en su carpeta original
  Cuando restaura el de la papelera
  Entonces la PWA pide un nombre nuevo, restaura como "a (restaurado).txt" (el que escriba) y desaparece de la papelera

Escenario: vaciar la papelera
  Dado "lucia", propietaria, con 5 raíces en la papelera
  Cuando pulsa "Vaciar papelera" y confirma
  Entonces la lista queda vacía

Escenario: error, el padre también está en la papelera
  Dado "Viajes/2024" en la papelera y después "Viajes"
  Cuando "lucia" intenta restaurar "2024" primero
  Entonces ve el mensaje de parent_in_trash que pide restaurar antes "Viajes"

Escenario: permiso denegado al vaciar
  Dado "pablo" con read y delete en una carpeta del Espacio, sin admin sobre la raíz
  Cuando abre la papelera
  Entonces no ve "Vaciar papelera" y la API responde 403 si la llama

Escenario: accesibilidad
  Dado la papelera con elementos
  Cuando se recorre con el teclado
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Acciones según permisos; formulario de nombre nuevo |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- Sin decisiones nuevas: usa la API de E2.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
