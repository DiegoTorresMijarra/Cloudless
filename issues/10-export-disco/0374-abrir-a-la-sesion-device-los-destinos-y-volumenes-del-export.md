---
id: 0374
titulo: Abrir a la Sesión Device los endpoints de Destinos, volúmenes y marcador del export (ADR-0041)
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0032]
depende_de: [0217, 0350]
estado: pendiente
---

## Contexto
Decisión del usuario: el agente solo ejecuta y usa endpoints propios de la Sesión `Device`; amplía la lista de rutas de U1 de E6. Ver [protocolo-backup.md §10](../../docs/modules/protocolo-backup.md#10-ampliaciones-de-e10).

## Alcance
- `GET /api/replication/device/targets` (con `ETag`, Destinos del propio Dispositivo, marcador a escribir en `PendingMarker`), `PUT …/volumes` (reemplaza `DeviceExportVolume`, calcula `MarkerStatus` y la conexión de cada Destino) y `POST …/targets/{id}/marker` (`PendingMarker` → `Active` con la identidad).
- Política `DeviceSession` y cabecera `DeviceCloud-Protocol`; DTOs en `DeviceCloud.Contracts.Export.V1`.
- `/api/exports/*` cerrado a la Sesión `Device` (`403 session_kind_not_allowed`); ampliación de la prueba de tabla de rutas de 0217.
- `MarkerPendingTimeout` (24 h) → `Retired`.

## Fuera de alcance
- Ejecuciones (0376, 0377).

## Criterios de aceptación
```gherkin
Escenario: Destinos del Dispositivo
  Dado el portátil de "ana" con dos Destinos
  Cuando su agente pide los Destinos
  Entonces recibe los dos con su perfil y ETag, y nada de otros Dispositivos

Escenario: confirmación del marcador
  Dado un Destino PendingMarker y el volumen informado
  Cuando el agente confirma el marcador con su identidad
  Entonces el Destino pasa a Active con esa identidad

Escenario: permiso denegado, Destino de otro Dispositivo
  Cuando el agente del sobremesa de "ana" confirma el marcador de un Destino del portátil
  Entonces 404 target_not_found y se audita replication.access.denied

Escenario: permiso denegado, ruta de la PWA
  Cuando una Sesión Device pide GET /api/exports/targets
  Entonces 403 session_kind_not_allowed

Escenario: error, volúmenes demasiados
  Cuando el agente informa de 40 volúmenes
  Entonces 400 invalid_volumes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Rutas con Sesiones `Device` de dos Dispositivos y `Pwa`; tabla de rutas de 0217 ampliada |

## Notas de diseño
- Cuentan en las 60 peticiones por minuto de `/api/backup/*`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
