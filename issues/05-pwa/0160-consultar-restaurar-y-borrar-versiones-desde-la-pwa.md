---
id: 0160
titulo: Consultar, descargar, restaurar y borrar Versiones desde la PWA
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0021, ADR-0027]
depende_de: [0058, 0157]
estado: pendiente
---

## Contexto
El versionado vive en el dominio (ADR-0004) y E2 dejó la API de historial, restauración y borrado de Versiones (0057, 0058). E5 hace la pantalla. Ver [pwa.md §3](../../docs/modules/pwa.md#3-rutas-y-pantallas-por-rol).

## Alcance
- Panel «Versiones» de un fichero (`history`): lista de `GET /api/nodes/{id}/versions` con fecha de modificación, fecha de subida, tamaño, autor (usuario, Dispositivo o Token), marca de actual y de restaurada.
- Descargar una Versión anterior (ticket con `versionId`); vista previa si el tipo lo permite.
- «Restaurar» (`restore`): crea una Versión nueva actual; mensajes de `version_already_current`, `node_in_trash` y `quota_exceeded`.
- «Borrar» una Versión anterior (`delete` y `history`) con confirmación; la actual no se ofrece (`cannot_delete_current_version`).

## Fuera de alcance
- Política de versionado (0164).

## Criterios de aceptación
```gherkin
Escenario: restaurar una Versión anterior
  Dado "informe.pdf" con 3 Versiones
  Cuando "lucia" abre Versiones y restaura la primera
  Entonces aparece una cuarta Versión marcada como actual y restaurada desde la primera

Escenario: borrar una Versión anterior con confirmación
  Dado las mismas Versiones
  Cuando "lucia" borra la segunda y confirma
  Entonces desaparece de la lista; la actual no tiene botón de borrar

Escenario: error, sin cuota para restaurar
  Dado un Espacio lleno
  Cuando "lucia" restaura una Versión
  Entonces ve "No hay espacio en el Espacio: faltan X" y no cambia nada

Escenario: permiso denegado sin history
  Dado "pablo" con read y sin history sobre "informe.pdf"
  Cuando abre el menú del fichero
  Entonces no ve "Versiones", y la API responde 403 node_action_denied si la llama

Escenario: accesibilidad del panel
  Dado el panel de Versiones abierto con el teclado
  Cuando se recorre
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Presentación del autor y de las marcas; acciones según permisos |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- El autor se muestra con el nombre del usuario y, si lo hay, del Dispositivo o el prefijo del Token.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
