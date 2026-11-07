---
id: 0167
titulo: Editar los ajustes de negocio desde la PWA mostrando su origen
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0029, ADR-0025, ADR-0027]
depende_de: [0138, 0153]
estado: pendiente
---

## Contexto
Decisión del usuario ([ADR-0029](../../docs/adr/0029-ajustes-de-negocio-en-base-de-datos.md)): los ajustes de negocio se editan desde la PWA, solo el superadmin en Sesión `Pwa`; la PWA muestra el origen del valor. Ver [settings.md §9](../../docs/modules/settings.md#9-api-rest) y [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta).

## Alcance
- `/admin/settings`: ajustes agrupados por módulo con nombre legible y descripción (fichero de traducción), valor, valor por defecto, origen (por defecto, entorno, editado por quién y cuándo), aviso si la configuración difiere (`envDiffers`) y si el valor guardado es inválido (`invalid`).
- Edición con el control del tipo (número, bytes con unidad, duración, porcentaje, interruptor, compuesto), validación con el esquema (`min`, `max`, `nullable`), `If-Match` y mensajes de `invalid_setting_value` (reglas incumplidas) y `412`.
- «Volver al valor del entorno» (`POST …/reset`).

## Fuera de alcance
- Ajustes de infraestructura (no se muestran).

## Criterios de aceptación
```gherkin
Escenario: editar un valor y ver su origen
  Dado el superadmin y Storage:DefaultTrashDays = 30 sembrado desde el entorno
  Cuando lo cambia a 14
  Entonces la fila muestra 14 con el origen "editado por {superadmin} el {fecha}" y un aviso de que la configuración dice 30

Escenario: error, regla entre ajustes
  Dado Ingest:MaxFileBytes = 10 GiB
  Cuando el superadmin fija Ingest:MaxPatchBytes a 20 GiB
  Entonces ve "El tamaño de trozo no puede superar el tamaño máximo de fichero" y nada cambia

Escenario: error, otro superadmin cambió el valor
  Dado dos superadmins con la pantalla abierta
  Cuando el segundo guarda tras el primero
  Entonces ve "Otra persona lo cambió; revisa los datos" con el valor actual

Escenario: volver al valor del entorno
  Dado el ajuste editado
  Cuando el superadmin pulsa "Volver al valor del entorno"
  Entonces el valor vuelve a 30 con origen "entorno"

Escenario: permiso denegado a un admin
  Dado "marta" (admin)
  Cuando navega a /admin/settings
  Entonces vuelve a /files con el aviso de permiso denegado y la API responde 403 superadmin_required

Escenario: accesibilidad
  Dado la pantalla de ajustes
  Cuando se recorre con el teclado
  Entonces cada control tiene etiqueta y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Controles por tipo y conversión de unidades; validación con el esquema |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- Los nombres legibles y descripciones de cada clave van en el fichero de traducción, no en la API (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
