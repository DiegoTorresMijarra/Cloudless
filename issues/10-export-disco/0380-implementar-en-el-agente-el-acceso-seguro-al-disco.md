---
id: 0380
titulo: Implementar en el agente el acceso seguro al disco de export con la suite de contrato
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0040, ADR-0032]
depende_de: [0354, 0379]
estado: pendiente
---

## Contexto
El agente escribe en el disco con la misma biblioteca que el servidor y sin escapar de `DeviceCloud-Export/`. Ver [agente-pc.md §20.5](../../docs/modules/agente-pc.md#205-seguridad).

## Alcance
- `IExportFileSystem` en `Platform.Windows` (manejadores con `FILE_FLAG_OPEN_REPARSE_POINT` mantenidos abiertos, rutas extendidas `\\?\`) y `Platform.Linux` (`openat` con `O_NOFOLLOW|O_DIRECTORY`), reutilizando lo de la restauración (0193, 0194).
- `IExportDiskAccess` en `Agent.Pc.Export`: marcador y sesión (mismas operaciones que `IReplicaSession`, sin volcado ni ACL).
- Suites `ReplicationTargetContract` (variante sin volcado) e `IExportFileSystem` en verde en Windows y Linux.
- Un disco escribible por otros usuarios se admite (FAT y exFAT no tienen permisos); la protección son los manejadores.

## Fuera de alcance
- El motor (0381).

## Criterios de aceptación
```gherkin
Escenario: suites en las dos plataformas
  Cuando corren las suites en Linux y en el runner de Windows
  Entonces pasan

Escenario: permiso denegado, junction en la ruta
  Dada una carpeta del árbol sustituida por una junction a C:\Windows
  Cuando el agente escribe debajo
  Entonces registra unsafe_path y no escribe fuera de DeviceCloud-Export

Escenario: ruta larga en Windows
  Dada una ruta relativa de 300 caracteres
  Cuando se escribe
  Entonces se escribe con \\?\ y el informe lleva path_long_for_windows

Escenario: error, carrera con un enlace
  Cuando otro proceso cambia una carpeta por un enlace entre la comprobación y la escritura
  Entonces la escritura sigue en el manejador abierto o falla, nunca fuera de la carpeta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Las dos suites en Windows y Linux |

## Notas de diseño
- A diferencia de la restauración, no se rechaza un destino escribible por otros (decisión del agente, en el PR).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
