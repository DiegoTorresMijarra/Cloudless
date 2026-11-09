---
id: 0193
titulo: Implementar los adaptadores de plataforma de Linux
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0017]
depende_de: [0191]
estado: pendiente
---

## Contexto
Decisiones del usuario para E6 en Linux: proceso del usuario con `systemd --user` y `linger` opcional; credencial en un fichero 0600 en `$XDG_CONFIG_HOME`; CPU y E/S en baja prioridad; «solo Wi-Fi» = conexión no medida y «solo cargando» = enchufado, cumplidas si el sistema no da el dato; enlaces no seguidos; unidades de red fuera del MVP. Ver [agente-pc.md §2.4](../../docs/modules/agente-pc.md#24-adaptadores-por-plataforma).

## Alcance
- `IFileSystem`: enumeración con `lstat` (sin seguir enlaces), identidad `st_dev`/`st_ino`, sonda de la raíz (inexistente, montaje de red por `/proc/self/mountinfo`, punto de montaje vacío), nombres no UTF-8 marcados, temporal y `rename` con `fsync`, comprobación de enlaces en una ruta.
- `ICredentialStore`: JSON 0600 creado así desde el principio (`UnixCreateMode`), carpeta 0700, temporal + `fsync` + `rename` + `fsync` de la carpeta; `CheckAsync` detecta modos más abiertos y los corrige si el usuario es el propietario.
- `IDeviceConditions`: `nmcli` para la conexión medida (`Unknown` sin NetworkManager) y `/sys/class/power_supply` (sin batería = enchufado).
- `IStartupRegistration`: unidad de usuario (`Nice=19`, `IOSchedulingClass=idle`, `CPUSchedulingPolicy=idle`, `Restart=on-failure`), `systemctl --user enable --now`, `loginctl enable-linger` opcional.
- `IProcessEnvironment`: `setpriority` e `ioprio_set` (`IOPRIO_CLASS_IDLE`), `flock` sobre `agent.lock`, rutas XDG, detección de `root`.
- `ITrashBin`: *FreeDesktop Trash* (`$XDG_DATA_HOME/Trash` o `$topdir/.Trash-$uid`) con su `.trashinfo`; `NotAvailable` si no se puede.
- `IChangeWatcher` sobre `FileSystemWatcher`, con el agotamiento de inotify tratado como desbordamiento.

## Fuera de alcance
- Paquetes `.deb`/`tar.gz` (0208).

## Criterios de aceptación
```gherkin
Escenario: los adaptadores pasan las suites de contrato
  Dado el runner Linux de la CI
  Cuando se ejecutan las suites de 0191 contra los adaptadores de Linux
  Entonces todas pasan (las de systemd con el systemctl simulado si no hay sesión de usuario)

Escenario: credencial con permisos 0600 desde el principio
  Dado un umask 022
  Cuando se guarda la credencial
  Entonces el fichero tiene modo 0600 y su carpeta 0700, y en ningún momento existió con otro modo

Escenario: unidad de red
  Dado un origen bajo un montaje cifs simulado en mountinfo
  Cuando se sondea su raíz
  Entonces el resultado es Unsupported

Escenario: punto de montaje vacío
  Dado un origen que es la carpeta de un punto de montaje sin volumen montado
  Cuando se sondea su raíz
  Entonces el resultado es SuspiciousEmpty

Escenario: error, sin NetworkManager
  Dado un sistema sin nmcli
  Cuando se pregunta si la red es no medida
  Entonces devuelve Unknown (la condición se considera cumplida)

Escenario: permiso denegado, credencial legible por el grupo
  Dado un credential.json con modo 0644 del propio usuario
  Cuando se llama a CheckAsync
  Entonces lo corrige a 0600 y lo anota; si el fichero es de otro usuario, devuelve Insecure

Escenario: segunda instancia
  Dado agent.lock tomado por un proceso
  Cuando otro proceso del mismo usuario intenta tomarlo
  Entonces no lo consigue
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 contra los adaptadores reales en la CI de Linux |
| Integración | `mountinfo` y `power_supply` con ficheros de prueba (rutas inyectables); `nmcli` simulado |

## Notas de diseño
- Las llamadas nativas (`ioprio_set`, `flock`) usan `LibraryImport`; sin paquetes nuevos.
- Las rutas de `/proc` y `/sys` son configurables para poder probarlas con ficheros falsos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
