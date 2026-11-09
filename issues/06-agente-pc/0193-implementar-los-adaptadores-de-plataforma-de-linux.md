---
id: 0193
titulo: Implementar en Linux el sistema de ficheros, la credencial y el entorno del proceso
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0017]
depende_de: [0191]
estado: pendiente
---

## Contexto
Decisiones del usuario para E6 en Linux: credencial en un fichero 0600 en `$XDG_CONFIG_HOME`; CPU y E/S en baja prioridad; enlaces no seguidos; unidades de red fuera del MVP; un origen cambiado nunca propaga borrados. Ver [agente-pc.md §2.4 y §3.1](../../docs/modules/agente-pc.md#24-adaptadores-por-plataforma).

En la revisión del PR #14 (N13) el issue original se dividió en tres: este (sistema de ficheros, observador, credencial y entorno del proceso), el arranque con `systemd --user`, que pasa a 0208 junto a la unidad que instala el paquete, y 0218 (condiciones de energía y red y papelera). Los issues nuevos llevan números mayores y no se renumera nada, así que el arranque va a un issue existente que ya lo necesitaba.

## Alcance
- `IFileSystem`: enumeración con `lstat` (sin seguir enlaces); `VolumeInfo` desde `/proc/self/mountinfo` (tipo de sistema de ficheros, red o local) y **UUID del sistema de ficheros** resolviendo el origen del montaje contra los enlaces de `/dev/disk/by-uuid`, sin dependencias (revisión del PR #14, B1); identidad de la raíz = UUID + `st_ino`; `FileIdentityStable = false` en `vfat`, `exfat`, `msdos`, `ntfs3` y `fuseblk`; sonda de la raíz (inexistente, red, punto de montaje vacío); nombres no UTF-8 marcados.
- Restauración con manejadores de carpeta (N9): `openat(dirfd, …, O_NOFOLLOW | O_DIRECTORY)`, `mkdirat`, temporal con `O_CREAT | O_EXCL | O_NOFOLLOW`, `renameat` y `fsync`; rechazo de una carpeta destino escribible por otros usuarios.
- `IChangeWatcher` sobre `FileSystemWatcher`, con el agotamiento de inotify tratado como desbordamiento.
- `ICredentialStore`: JSON 0600 creado así desde el principio (`UnixCreateMode`), carpeta 0700, temporal + `fsync` + `rename` + `fsync` de la carpeta; `CheckAsync` detecta modos más abiertos y los corrige si el usuario es el propietario.
- `IProcessEnvironment`: `setpriority` e `ioprio_set` (`IOPRIO_CLASS_IDLE`), `flock` sobre `agent.lock` **junto a la credencial** (N3), rutas XDG (estado, configuración, logs y binarios), `/etc/machine-id`, detección de `root`.

## Fuera de alcance
- Arranque con `systemd --user` y paquetes (0208). Condiciones de energía y red y papelera (0218).

## Criterios de aceptación
```gherkin
Escenario: los adaptadores pasan las suites de contrato
  Dado el runner Linux de la CI
  Cuando se ejecutan las suites de 0191 de IFileSystem, IChangeWatcher, ICredentialStore e IProcessEnvironment contra los adaptadores de Linux
  Entonces todas pasan

Escenario: credencial con permisos 0600 desde el principio
  Dado un umask 022
  Cuando se guarda la credencial
  Entonces el fichero tiene modo 0600 y su carpeta 0700, y en ningún momento existió con otro modo

Escenario: dos sistemas de ficheros en el mismo loop device (B1)
  Dado dos imágenes ext4 distintas montadas una tras otra con el mismo loop device en la misma ruta
  Cuando se sondea la raíz con cada una
  Entonces las dos identidades son distintas (distinto UUID) aunque st_dev coincida

Escenario: memoria USB con vfat
  Dado una imagen vfat montada, desmontada y vuelta a montar
  Cuando se consulta GetVolumeInfoAsync
  Entonces FileIdentityStable es false y la identidad del volumen (UUID) es la misma en los dos montajes

Escenario: unidad de red
  Dado un origen bajo un montaje cifs simulado en mountinfo
  Cuando se sondea su raíz
  Entonces el resultado es Unsupported

Escenario: punto de montaje vacío
  Dado un origen que es la carpeta de un punto de montaje sin volumen montado
  Cuando se sondea su raíz
  Entonces el resultado es SuspiciousEmpty

Escenario: permiso denegado, credencial legible por el grupo
  Dado un credential.json con modo 0644 del propio usuario
  Cuando se llama a CheckAsync
  Entonces lo corrige a 0600 y lo anota; si el fichero es de otro usuario, devuelve Insecure

Escenario: error, enlace cambiado durante la restauración (N9)
  Dado un manejador abierto de la carpeta destino/Docs
  Cuando otro proceso sustituye destino/Docs por un enlace a /tmp/fuera antes de escribir
  Entonces el fichero se escribe en la carpeta original (la del manejador) y nada aparece en /tmp/fuera

Escenario: segunda instancia
  Dado agent.lock tomado por un proceso
  Cuando otro proceso del mismo usuario intenta tomarlo, aunque use otro XDG_STATE_HOME
  Entonces no lo consigue
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 contra los adaptadores reales en la CI de Linux |
| Integración | `mountinfo` y `/dev/disk/by-uuid` con ficheros de prueba (rutas inyectables) y, donde el runner lo permite, imágenes *loop* reales |

## Notas de diseño
- Las llamadas nativas (`openat`, `ioprio_set`, `flock`) usan `LibraryImport`; sin paquetes nuevos.
- Las rutas de `/proc`, `/dev/disk/by-uuid` y `/etc/machine-id` son configurables para poder probarlas con ficheros falsos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
