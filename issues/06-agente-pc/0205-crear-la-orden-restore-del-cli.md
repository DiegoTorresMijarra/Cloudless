---
id: 0205
titulo: Crear la orden restore del CLI con listado, Versión concreta, fecha y destino
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0031]
depende_de: [0203, 0204]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar por CLI desde los `DeviceRoot` del Dispositivo, de cualquier Versión. Ver [agente-pc.md §9](../../docs/modules/agente-pc.md#9-restauración).

## Alcance
- `devicecloud-agent restore <ruta> [--root] [--version] [--at] [--include-trash] [--to | --in-place] [--overwrite] [--dry-run] [--list]` con las reglas de §9 (`--include-trash`: decisión del usuario U2, 2026-11-09, revisión del PR #14; lista y descarga en solo lectura lo que está en la papelera de sus `DeviceRoot`): ruta relativa al `DeviceRoot`, elección del `DeviceRoot` (error de uso con la lista si hay varios), carpeta nueva por defecto, `--in-place` con el `ClientPath` del origen, `--list` de carpetas y de Versiones, `--at` RFC 3339 o fecha local.
- Ejecución por la cola o en primer plano (0203), progreso, resumen (restaurados, ya iguales, saltados, sobrescritos, renombrados, fallidos) y código de salida 6 si hay fallidos u omitidos por error.

## Fuera de alcance
- Motor de escritura (0204).

## Criterios de aceptación
```gherkin
Escenario: listar y restaurar una Versión anterior
  Dado "Docs/informe.pdf" con tres Versiones
  Cuando ejecuta restore Docs/informe.pdf --list y después restore Docs/informe.pdf --version <id de la primera> --to ./r
  Entonces la primera orden muestra las tres Versiones y la segunda escribe ./r/informe.pdf con el contenido de la primera

Escenario: restaurar una carpeta en una fecha
  Dado "Docs" con cambios a lo largo de un mes
  Cuando ejecuta restore Docs --at 2026-10-15 --to ./r
  Entonces cada fichero tiene la Versión que era la actual el 15 de octubre y los creados después no aparecen

Escenario: restaurar desde la papelera en solo lectura (U2)
  Dado "Docs/viejo.txt" en la papelera del servidor dentro del DeviceRoot
  Cuando ejecuta restore Docs --list --include-trash y después restore Docs/viejo.txt --include-trash --to ./r
  Entonces el listado marca viejo.txt como en la papelera, ./r/viejo.txt tiene su contenido y en el servidor sigue en la papelera

Escenario: destino por defecto
  Dado ningún --to
  Cuando ejecuta restore Docs
  Entonces crea DeviceCloud-Restore-<aaaammdd-hhmmss> en la carpeta actual

Escenario: error, varios DeviceRoot
  Dado el Dispositivo con DeviceRoot en dos Espacios
  Cuando ejecuta restore Docs sin --root
  Entonces sale con 1 y lista los DeviceRoot disponibles

Escenario: permiso denegado, ruta fuera de sus DeviceRoot
  Dado una ruta que no existe en sus DeviceRoot (aunque exista en otro Espacio del usuario)
  Cuando ejecuta restore con esa ruta
  Entonces sale con 2 y "no encontrado", sin pistas sobre otros Espacios

Escenario: dry-run
  Dado un destino con ficheros existentes
  Cuando ejecuta restore Docs --to ./r --overwrite --dry-run
  Entonces muestra qué sobrescribiría y no escribe nada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Análisis de argumentos con `System.CommandLine` (Q94, base de 0203) y combinaciones incompatibles (`--version` con una carpeta, `--to` con `--in-place`) |
| Integración | CLI real contra el servidor en proceso en Linux |

## Notas de diseño
- `--at` acepta una fecha local sin hora (inicio del día siguiente en la zona del equipo menos 1 ms, es decir, «al final de ese día») (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
