---
id: 0362
titulo: Construir el inventario de una Ejecución de export en una instantánea
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0040, ADR-0042]
depende_de: [0356, 0361]
estado: pendiente
---

## Contexto
Consistencia del export: lo que se copia y el volcado salen de la misma instantánea. Ver [replication.md §9.3](../../docs/modules/replication.md#93-ejecución-de-export-en-el-servidor), pasos 1–3.

## Alcance
- `StartExportRun` (estado `Preparing`) y el trabajo `ExportWorker` en `DeviceCloud.Jobs` que la toma (como mucho una a la vez en el servidor) y abre la sesión del Destino.
- Inventario con `IStorageExportReads` según el perfil (servidor completo, Espacios o selección; Versiones actuales y, con «todas», las anteriores y las de Nodos en la papelera, con `Placement = Cas`), guardado en `ExportRunItem` por lotes; `ConsistentAt` = hora de la instantánea; paso a `Running`.
- Gancho para el volcado: si el perfil lo lleva, la instantánea se abre con su identificador y queda abierta hasta que termine el volcado (0363).
- Error del inventario → `Failed(inventory_failed)`.

## Fuera de alcance
- Inventario filtrado del PC (0376).

## Criterios de aceptación
```gherkin
Escenario: cambios durante el inventario
  Dada una Ejecución que ha empezado su inventario
  Cuando un backup crea una Versión nueva de un fichero del alcance
  Entonces el inventario tiene la Versión anterior y la nueva queda para el siguiente export

Escenario: perfil solo Versión actual
  Dado un perfil de dos Espacios con Versiones "actual"
  Cuando se construye el inventario
  Entonces solo hay carpetas y Versiones actuales de Nodos activos de esos Espacios

Escenario: permiso denegado, Destino de otra ubicación
  Dado un Destino de un PC
  Cuando el ExportWorker del servidor intenta tomar su Ejecución
  Entonces no la toma: las del PC las construye 0376

Escenario: error, instantánea vencida
  Cuando la construcción del inventario dura más que InventoryMaxDuration (2 h)
  Entonces la Ejecución acaba Failed(inventory_failed) y la transacción se cierra

Escenario: el volcado no consume el tiempo del inventario
  Dado un inventario construido en 1 h 50 min y un volcado que tarda 1 h 30 min
  Cuando la Ejecución sigue con el volcado
  Entonces no falla por InventoryMaxDuration: el volcado tiene su propio DumpMaxDuration y la transacción de la instantánea vive hasta InventoryMaxDuration + DumpMaxDuration
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Inventario con escrituras concurrentes, perfiles y árbol grande con PostgreSQL |

## Notas de diseño
- La transacción es de solo lectura: no bloquea escrituras, pero retiene la limpieza de PostgreSQL mientras dura; por eso el límite de 2 h (**propuesta local**).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
