---
id: 0376
titulo: Abrir Ejecuciones de export del PC con un inventario filtrado por lectura
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0019, ADR-0007]
depende_de: [0362, 0375]
estado: pendiente
---

## Contexto
Decisión del usuario: lo que el usuario no puede leer no se exporta ni se revela, con el filtrado de E3 y E5. Ver [replication.md §9.4](../../docs/modules/replication.md#94-ejecución-de-export-en-el-pc-adr-0041).

## Alcance
- `POST /api/replication/device/runs` (idempotente por `requestId`; una activa por Destino; `MaxActiveDeviceExportRuns` → `429`), `GET …/runs/{id}` y `GET …/runs/{id}/items` por páginas (`409 export_run_not_ready` mientras se prepara).
- Inventario en un trabajo de `DeviceCloud.Jobs` con `IStorageExportReads` y un `IExportReadFilter` que usa `AuthorizeManyAsUserAsync` por niveles (una carpeta sin `read` corta su subárbol); Versiones anteriores solo con `history`; rutas recortadas; sin ACL.
- `POST …/progress`, `…/issues` y `…/cancel`; `DeviceRunInactivity` (0368).

## Fuera de alcance
- Contenido y `complete` (0377).

## Criterios de aceptación
```gherkin
Escenario: inventario filtrado
  Dada la carpeta compartida "Familia" con una subcarpeta "Regalos" con deny read para "ana"
  Cuando el portátil de "ana" abre una Ejecución de un Destino con "Familia"
  Entonces el inventario no contiene "Regalos" ni nada de su subárbol

Escenario: Versiones anteriores sin history
  Dado "ana" con read y sin history en "Familia" y un Destino con Versiones "todas"
  Entonces el inventario solo tiene las Versiones actuales de "Familia"

Escenario: Ejecución idempotente
  Cuando el agente repite POST /runs con el mismo requestId
  Entonces recibe la misma Ejecución

Escenario: permiso denegado, Ejecución de otro Dispositivo
  Cuando el sobremesa de "ana" pide los elementos de una Ejecución del portátil
  Entonces 404 run_not_found

Escenario: error, Destino desactivado
  Dado un Destino Disabled
  Cuando el agente abre una Ejecución
  Entonces 409 target_disabled
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Inventario filtrado (propietario, ACE de grupo, deny, sin history, carpeta sin read), páginas, idempotencia, con PostgreSQL y Sesiones `Device` |

## Notas de diseño
- El inventario sale de una instantánea propia (sin exportar su identificador: no hay volcado).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
