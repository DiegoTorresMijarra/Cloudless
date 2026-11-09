---
id: 0191
titulo: Definir los puertos de plataforma del agente con sus suites de contrato y sus fakes
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0017, ADR-0031, ADR-0002]
depende_de: [0186]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: suite de contrato para los puertos de plataforma (ADR-0017). El motor no toca el sistema operativo: todo pasa por puertos con un adaptador por plataforma. Ver [agente-pc.md §2.3](../../docs/modules/agente-pc.md#23-puertos-de-plataforma).

## Alcance
- Interfaces y tipos de §2.3 en `Agent.Pc.Core/Platform`: `IFileSystem` (con `SourceRootProbe` con la identidad del volumen, `VolumeInfo.FileIdentityStable`, `FsEntry`, `PathRules` y los manejadores de carpeta de la restauración, revisión del PR #14, B1 y N9), `ICredentialStore`, `IDeviceConditions`, `IStartupRegistration`, `IProcessEnvironment`, `ITrashBin`, `IChangeWatcher`, `LocalPath`.
- Suites abstractas en `tests/Contracts/Agent` (xUnit) para cada puerto, con los casos comunes: enlaces no seguidos, identidad estable de un fichero y de la raíz, `StatAsync` de lo que no existe, lectura de un fichero bloqueado (`FileLockedException`), escritura en temporal (`O_EXCL`, sin seguir enlaces) bajo un manejador de carpeta y movimiento atómico con `mtime`, carpeta hija que es un enlace rechazada, destino escribible por otros rechazado, `FileIdentityStable` según el sistema de ficheros, `MachineId` estable, credencial guardada y recuperada, permisos inseguros detectados, bloqueo de instancia exclusivo, papelera o `NotAvailable`, desbordamiento del observador.
- Fakes en memoria de cada puerto (con un sistema de ficheros en memoria) que también pasan sus suites; los usa el motor en `tests/Unit/Agent`.

## Fuera de alcance
- Adaptadores reales (0193–0195).

## Criterios de aceptación
```gherkin
Escenario: los fakes pasan las suites
  Dado las suites de contrato de los siete puertos
  Cuando se ejecutan contra los fakes en memoria
  Entonces todas pasan

Escenario: un enlace no se sigue
  Dado una carpeta con un enlace simbólico a otra carpeta con ficheros
  Cuando EnumerateAsync lista la primera
  Entonces el enlace aparece como enlace y no se listan los ficheros de su destino

Escenario: error, fichero bloqueado
  Dado un fichero abierto en exclusiva por otro manejador (o marcado como bloqueado en el fake)
  Cuando se llama a OpenReadAsync
  Entonces lanza FileLockedException

Escenario: permiso denegado, credencial legible por otros
  Dado un almacén cuya carpeta concede lectura a otros usuarios
  Cuando se llama a CheckAsync
  Entonces devuelve Insecure con el motivo

Escenario: error, enlace en una carpeta de la restauración (N9)
  Dado un manejador de la carpeta destino y una carpeta hija "Docs" que es un enlace simbólico
  Cuando se llama a OpenOrCreateChildDirectoryAsync con "Docs"
  Entonces falla sin seguir el enlace

Escenario: instancia única
  Dado un bloqueo de instancia ya tomado
  Cuando otro llamante intenta tomarlo
  Entonces TryAcquireInstanceLockAsync devuelve null
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Las suites contra los fakes (en este issue) y contra los adaptadores reales (0193–0195) |

## Notas de diseño
- Las suites se diseñan para ejecutarse en un directorio temporal propio y limpiarlo; las de `IStartupRegistration` en Linux usan una carpeta `XDG_CONFIG_HOME` temporal y un `systemctl` simulado cuando no hay *systemd* de usuario en la CI.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
