---
id: 0386
titulo: Publicar los eventos de Replication y detectar el export programado atrasado y el disco casi lleno
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0038]
depende_de: [0366, 0376]
estado: pendiente
---

## Contexto
Decisión del usuario: avisar del export fallido o con errores, del programado atrasado (disco sin conectar desde hace N días) y del disco casi lleno. Ver [replication.md §12.1](../../docs/modules/replication.md#121-eventos-devicecloudreplicationcontracts).

## Alcance
- Eventos `ExportTargetRegistered`, `ExportTargetRetired`, `ExportRunFinished`, `ExportOverdue` y `ExportDiskLow` en `Replication.Contracts`, publicados tras el commit.
- `DetectExportOverdue` (cada hora): Destinos programados con `ScheduleDueSince` más antiguo que `OverdueAfterDays` (7 por defecto) → `OverdueSince` y un evento por episodio; se cierra al completar.
- Disco casi lleno al terminar una Ejecución y al detectar el disco: libre < `DiskLowFreePercent` (10 %) abre episodio (`DiskLowSince`), cierra al superar el umbral más 5 puntos. `ExportDiskLow` lleva `DiskLowSince`, que Notifications usa como identificador del episodio (auditoría de coherencia, 2026-11-24, I10).
- `IReplicationQueries` (`ListFailedRunsAsync`, `ListOverdueTargetsAsync`, `ListDiskLowTargetsAsync`, `GetHealthAsync`).

## Fuera de alcance
- Los avisos (0387), el panel (0388).

## Criterios de aceptación
```gherkin
Escenario: atraso
  Dado un Destino programado a diario con ScheduleDueSince hace 8 días
  Cuando corre DetectExportOverdue
  Entonces se publica ExportOverdue una vez y no otra vez en la siguiente pasada

Escenario: histéresis del disco
  Dado un disco al 8 % libre con episodio abierto
  Cuando oscila entre el 9 % y el 12 %
  Entonces no se publica otra vez; al pasar del 15 % se cierra

Escenario: el evento lleva el episodio
  Dado un disco que baja al 8 % libre a las 10:00
  Cuando se abre el episodio
  Entonces se publica ExportDiskLow con DiskLowSince 10:00, y un episodio posterior lleva su propio DiskLowSince

Escenario: permiso denegado, Destino manual
  Dado un Destino de disparo manual sin Ejecuciones en 30 días
  Entonces nunca está atrasado

Escenario: error, Ejecución con errores
  Cuando una Ejecución acaba CompletedWithErrors
  Entonces se publica ExportRunFinished con ErrorCount y el estado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Episodios con reloj falso |
| Integración | Publicación tras el commit y consultas |

## Notas de diseño
- 7 días y 10 %: **propuestas locales** (ajustes de negocio).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
