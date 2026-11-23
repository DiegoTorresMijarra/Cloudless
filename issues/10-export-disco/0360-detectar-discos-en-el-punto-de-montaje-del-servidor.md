---
id: 0360
titulo: Detectar discos en el punto de montaje del servidor sin escapar de él
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0018]
depende_de: [0007, 0355]
estado: pendiente
---

## Contexto
El contenedor monta `/media` con `rslave` (ADR-0019). La detección depende del spike **S4**: los tests usan el mecanismo de 0007 (`tmpfs` montado en caliente); la identidad del disco dentro del contenedor y el procedimiento real se **revisan con 0008**. Ver [replication.md §9.1](../../docs/modules/replication.md#91-detección-de-discos-en-el-servidor-a-revisar-con-s4).

## Alcance
- `IServerDiskScanner` en el adaptador LocalDisk: lee `/proc/self/mountinfo`, decodifica escapes, toma solo los **puntos de montaje** bajo `MountRoot` (prefijo con separador) de los tipos admitidos; abre cada uno por segmentos sin seguir enlaces; lee el marcador (fichero regular, ≤ 64 KiB).
- Identidad: `fsUuid` si se puede obtener en el contenedor; si no, la **identidad de reserva** (tipo y tamaño), decisión del usuario U3 (revisión del PR #22), con su **riesgo residual** documentado en replication.md §14 y §15. `hasFsUuid` en el candidato y en el Destino; mientras un Destino del servidor no tenga `fsUuid`, **no** se dispara «al conectar» (0366).
- Estado `RegisteredElsewhere` para un marcador `Valid` de otro Destino no `Retired` de esta instancia en otra ubicación.
- Trabajo `ScanServerDisks` (cada 30 s) que actualiza `ServerDiskCandidate`, el estado de conexión de los Destinos, `MarkerStatus` (tabla de §5.2) y audita `replication.target.marker_mismatch` (`IdentityMismatch`, `Duplicate`).
- `MountRoot` vacío → detección desactivada (`export_disks_not_configured`); `MountRoot = /` → el Host no arranca.

## Fuera de alcance
- Registrar (0361) y disparar (0366).

## Criterios de aceptación
```gherkin
Escenario: disco conectado en caliente
  Dado el contenedor con MountRoot montado con rslave
  Cuando se monta un tmpfs con un marcador válido bajo MountRoot
  Entonces en la siguiente pasada el Destino aparece conectado con su espacio libre

Escenario: carpeta vacía de un disco desmontado
  Dada la carpeta /media/usb sin nada montado
  Cuando corre la detección
  Entonces no es un candidato y nunca se escribe en ella

Escenario: permiso denegado, enlace que escapa
  Dado un punto de montaje cuyo DeviceCloud-Export es un enlace simbólico a /etc
  Cuando corre la detección
  Entonces el marcador se marca Invalid y no se sigue el enlace

Escenario: marcador copiado
  Dado un segundo disco con una copia del marcador de un Destino activo y otra identidad
  Cuando corre la detección
  Entonces MarkerStatus = IdentityMismatch, no se dispara nada y se audita replication.target.marker_mismatch

Escenario: sin UUID en el contenedor
  Dado un contenedor sin /dev/disk/by-uuid
  Cuando se detecta un disco con un marcador válido
  Entonces el Destino queda conectado con hasFsUuid = false y la identidad de reserva

Escenario: disco registrado en un PC
  Dado un disco con el marcador Valid de un Destino del portátil de "ana"
  Cuando se conecta al servidor
  Entonces el candidato queda RegisteredElsewhere y no se exporta

Escenario: error, spike inconcluyente
  Dado un entorno sin CAP_SYS_ADMIN
  Cuando corre el test de montaje en caliente
  Entonces se omite con Skip explícito, nunca en verde silencioso
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Análisis de `mountinfo` (escapes, prefijos parecidos como `/media2`, tipos) |
| Integración | Montaje en caliente con `tmpfs` y `rslave` (mecanismo de 0007), enlaces, marcador duplicado |

## Notas de diseño
- Al terminar 0008 (que probará montar `/dev/disk/by-uuid` en solo lectura), actualizar este issue y `replication.md §9.1` con la identidad real y el procedimiento; si S4 es inconcluyente, pregunta abierta sin tocar ADR-0019.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
