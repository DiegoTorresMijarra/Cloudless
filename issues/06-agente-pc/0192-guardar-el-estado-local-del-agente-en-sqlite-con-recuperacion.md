---
id: 0192
titulo: Guardar el estado local del agente en SQLite con comprobación de integridad y reconstrucción
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0013]
depende_de: [0186]
estado: pendiente
---

## Contexto
ADR-0031 (como ADR-0011): índice local en SQLite. Decisión del usuario: un índice corrupto o perdido se rehace **sin propagar borrados**. Ver [agente-pc.md §3](../../docs/modules/agente-pc.md#3-estado-local-sqlite).

## Alcance
- Puerto `IAgentStateStore` en `Core` (configuración, copia de Jobs, `SourceState`, `IndexEntry`, `LocalRun*`, `LocalCommand`, `RestoreItem`, `StatusNote`) y adaptador `State.Sqlite` con `Microsoft.Data.Sqlite` ([Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), aprobada; [agente-pc.md §2.5](../../docs/modules/agente-pc.md#25-dependencias-aprobadas-q94)), WAL, `synchronous=FULL`, `secure_delete=ON` (revisión del PR #14, B3) y migraciones numeradas. Tablas de agente-pc.md §3.2, incluidas `SourceState` con `DeviceRootNodeId`, `LastFullVerifyAt` y `FullVerifyRequired` (U4) y `LocalPendingPlan` (N7).
- Se conservan las 2 últimas bases corruptas (propuesta local).
- Al abrir: `PRAGMA quick_check`; base corrupta, ilegible o con migración fallida → se renombra a `state.db.corrupt-<fecha>` (se conservan dos), se crea otra, todas las fuentes quedan sin línea base y con `IndexGeneration + 1`.
- Esquema de una versión más nueva que el agente → no arranca y lo dice.
- Operaciones transaccionales que necesita el motor (resultado de una entrada + índice en la misma transacción).

## Fuera de alcance
- Reconstruir la configuración desde la credencial (lo hace el arranque, 0201). Lógica del motor.

## Criterios de aceptación
```gherkin
Escenario: base nueva y migraciones
  Dado una carpeta de estado vacía
  Cuando se abre el estado
  Entonces se crea state.db en modo WAL con la última versión del esquema

Escenario: base corrupta
  Dado un state.db con bytes alterados en mitad del fichero
  Cuando se abre el estado
  Entonces se renombra a state.db.corrupt-<fecha>, se crea otra y todas las SourceState quedan con Baseline None

Escenario: índice perdido no propaga borrados
  Dado un state.db borrado tras una Ejecución correcta con 100 ficheros confirmados
  Cuando se abre el estado y se piden los candidatos a borrado de cualquier origen
  Entonces la lista está vacía

Escenario: error, esquema más nuevo
  Dado un state.db con una versión de esquema mayor que la del agente
  Cuando se abre el estado
  Entonces falla con un error que dice que el agente es más antiguo que su estado y no modifica la base

Escenario: permiso denegado, carpeta de estado ajena
  Dado una carpeta de estado sin permiso de escritura para el usuario
  Cuando se abre el estado
  Entonces falla con un error claro y sin crear ficheros fuera de esa carpeta

Escenario: atomicidad del resultado y del índice
  Dado una entrada de un lote
  Cuando se guarda su resultado unchanged y el proceso muere antes del commit
  Entonces al volver ni el resultado ni la entrada del índice están cambiados
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | SQLite real en un directorio temporal: migraciones, corrupción simulada, esquema futuro, transacciones, concurrencia de lectura del CLI con escritura del proceso en segundo plano (WAL) |

## Notas de diseño
- Ningún secreto en `state.db`, salvo el código de vinculación mientras su orden está en cola (se borra al usarlo).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
