---
id: 0379
titulo: Detectar volúmenes y marcadores en el agente, informar al servidor y escribir el marcador
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0031, ADR-0019]
depende_de: [0193, 0194, 0352, 0378]
estado: pendiente
---

## Contexto
El agente detecta el marcador y consulta la configuración. Ver [agente-pc.md §20.1–§20.3](../../docs/modules/agente-pc.md#20-ampliaciones-de-e10).

## Alcance
- Proyecto `DeviceCloud.Agent.Pc.Export` (adaptador sobre `DeviceCloud.Export.LocalDisk`) y reglas de arquitectura nuevas.
- Puerto `IVolumeWatcher` en `Core` y sus adaptadores: Windows (`DriveInfo` extraíbles y fijas que no son la del sistema, GUID del volumen) y Linux (`/proc/self/mountinfo` bajo `/media`, `/run/media`, `/mnt`; UUID de `/dev/disk/by-uuid`); sin unidades de red; sondeo cada 30 s.
- Ciclo: consulta de Destinos con la de Jobs, informe de volúmenes cuando cambian, escritura atómica del marcador de un Destino `PendingMarker` y confirmación.
- Validación local del marcador con la tabla de [replication.md §5.2](../../docs/modules/replication.md#52-marcador).

## Fuera de alcance
- Ejecutar el export (0381).

## Criterios de aceptación
```gherkin
Escenario: disco nuevo
  Dado un USB conectado sin marcador
  Cuando pasa el sondeo
  Entonces el agente lo informa al servidor con su identidad, tipo, tamaño y libre

Escenario: escribir el marcador
  Dado un Destino PendingMarker para ese volumen
  Cuando el agente consulta sus Destinos
  Entonces escribe DeviceCloud-Export/.devicecloud-target.json y confirma; el Destino pasa a Active

Escenario: permiso denegado, unidad de red
  Dada una unidad de red montada
  Entonces no se informa como volumen

Escenario: marcador copiado
  Dado un disco con el marcador de un Destino del Dispositivo pero otra identidad
  Entonces el agente lo informa como IdentityMismatch y no lo usa

Escenario: error, sin permiso de escritura
  Dado un volumen de solo lectura
  Cuando el agente intenta escribir el marcador
  Entonces no lo confirma y lo informa como marker_write_failed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | `IVolumeWatcher` en Windows (runner) y Linux (con `tmpfs`) |
| Integración | Ciclo contra el servidor en proceso |
| Arquitectura | Referencias del proyecto nuevo |

## Notas de diseño
- Sondeo cada 30 s: **propuesta local**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
