---
id: 0164
titulo: Configurar el versionado y la papelera por Espacio y por carpeta desde la PWA
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0021, ADR-0004, ADR-0027]
depende_de: [0059, 0154, 0163]
estado: pendiente
---

## Contexto
[ADR-0021](../../docs/adr/0021-politica-de-versionado-por-espacio-con-override.md): política de versionado por Espacio con override por carpeta; endurecerla exige confirmación con el número de Versiones afectadas. `TrashDays` solo por Espacio. E2 dejó la API (0059); E5 hace la pantalla.

## Alcance
- En el detalle de un Espacio (`/admin/spaces/:id`, `admin` sobre la raíz): versionado (activado, máximo de Versiones, máximo de días) y días de papelera (`PATCH /api/spaces/{id}`, `PUT …/versioning`).
- En el menú de una carpeta del explorador (`admin` sobre ella): «Política de versionado» con la propia, la efectiva y de dónde se hereda (`GET /api/nodes/{id}/versioning`); fijar y quitar el override.
- Diálogo de `409 confirmation_required` con `affectedVersions` y reenvío con `confirm: true`.

## Fuera de alcance
- Valores por defecto para Espacios nuevos (ajustes, 0167).

## Criterios de aceptación
```gherkin
Escenario: override por carpeta
  Dado "lucia" con admin sobre "Lucía/Docs" y la política del Espacio de 10 Versiones
  Cuando fija en "Docs" un override de 3 Versiones
  Entonces el panel muestra la política propia y la efectiva de 3 Versiones, y sus subcarpetas la heredan de "Docs"

Escenario: endurecer con confirmación
  Dado ficheros de "Docs" con 8 Versiones anteriores cada uno
  Cuando "lucia" baja el máximo a 2
  Entonces ve "Se eliminarán N Versiones en la próxima pasada" y solo se guarda si confirma

Escenario: error, valores fuera de rango
  Dado el formulario del Espacio
  Cuando "lucia" escribe 5000 en máximo de Versiones
  Entonces el formulario muestra el rango 1–1000 y, si se fuerza, el mensaje de invalid_policy

Escenario: permiso denegado sin admin
  Dado "pablo" con write y sin admin sobre "Docs"
  Cuando abre el menú de "Docs"
  Entonces no ve "Política de versionado" y la API responde 403 si la llama

Escenario: accesibilidad
  Dado el panel de la política
  Cuando se recorre con el teclado
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formulario y validación de rangos; presentación de la herencia |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- Sin decisiones nuevas: usa la API de E2.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
