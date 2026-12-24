# Agente PC (`DeviceCloud.Agent.Pc`)

Épica: **E6 Agente PC** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0026](../adr/0026-link-solo-con-prueba-de-posesion.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md) (sustituye a [0011](../adr/0011-agente-pc-worker-service.md)), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) · Issues: [06-agente-pc](../../issues/README.md#e6-agente-pc-06-agente-pc) · Documentos hermanos: [cliente-dotnet.md](cliente-dotnet.md) (`DeviceCloud.Client`), [protocolo-backup.md](protocolo-backup.md) (contrato con el servidor) y las secciones «Ampliaciones de E6» de [backup.md](backup.md#15-ampliaciones-de-e6), [identity.md](identity.md#13-ampliaciones-de-e6), [storage.md](storage.md#13-ampliaciones-de-e6), [authorization.md](authorization.md#15-ampliaciones-de-e6) y [pwa.md](pwa.md#14-ampliaciones-de-e6)

> Las decisiones del usuario para E6 (entrevista del 2026-11-09, registro en [epica-06.md](../prompts/epica-06.md)) se aplican tal cual. Lo que no sale de ellas ni de los ADRs está marcado como **(decisión local)** o **propuesta local** (cifras a confirmar) y se lista en el PR. Las dudas que se abrieron al especificar E6 enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas) (Q94–Q104) y están **todas resueltas**: Q98 y Q103 en la revisión del PR #14 y el resto el 2026-11-09 en el PR #15 (§18).

## 1. Responsabilidad y límites

El **agente PC** es el programa que hace los backups de un PC Windows o Linux contra el servidor, **como el usuario que lo instala** (ADR-0031). Hace:
- La **vinculación** del equipo como Dispositivo y la custodia de su credencial (refresh token rotatorio).
- La **lectura de sus Jobs** por *pull* (`GET /api/backup/device/jobs`) y la aplicación de su **pauta**, sus **filtros**, sus restricciones («solo Wi-Fi», «solo cargando») y su `DeleteMode`. El servidor no dispara nada; el agente no abre puertos.
- El **motor de backup** de ADR-0013: escaneo de los orígenes como fuente de verdad, `FileSystemWatcher` solo como acelerador, **índice local** en SQLite, prefiltro por (tamaño, `mtime`), SHA-256 en streaming, plan por lotes, cierre, subidas tus, `replan` tras `460` y cierre de la Ejecución con sus incidencias `client_*`.
- La **restauración** por CLI desde los `DeviceRoot` de su Dispositivo, de cualquier Versión (ADR-0032).
- El **aviso de actualización** y de protocolo no compatible (`426`), sin autoactualización.
- Su **CLI** (`devicecloud-agent link | status | unlink | run-now | restore`).

**No** hace (y dónde se hace):

| Fuera del agente PC | Dónde |
|---|---|
| Crear o editar Jobs, confirmar borrados masivos, ver el estado completo | PWA (E5): la Sesión `Device` solo lee sus Jobs ([backup.md §5.1](backup.md#51-permisos)) |
| Export a disco externo conectado al PC | E10 ([ADR-0019](../adr/0019-export-disco-externo.md)); el agente queda preparado con módulos separados (§2.1) |
| Lectura de la carpeta local de iCloud | Épica de importación (fuera del MVP) |
| Unidades de red (UNC, letras de red, montajes NFS/SMB) como origen | Fuera del MVP ([Q100](../research/05-preguntas-resueltas.md#q100), resuelta): el servidor rechaza las rutas UNC al crear o editar un Job ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes)) y el agente omite con `client_source_unsupported` lo que el servidor no puede detectar (letras de red, montajes de red y, por defensa, una ruta UNC que ya estuviera guardada) |
| Instantáneas (VSS, LVM, btrfs) para ficheros bloqueados | Fuera del MVP: se omiten y se reintentan (§4.6) |
| UI local, icono de bandeja o puerto local | No existen (ADR-0031) |
| Autoactualización | No existe: instala el usuario (§10) |
| Selector de carpetas del Dispositivo en la PWA | Fuera de E6 ([Q104](../research/05-preguntas-resueltas.md#q104), confirmada); `status` dice si cada origen existe |
| winget y `.rpm` | Después del MVP (ADR-0031) |
| App Android | E7 (Kotlin; no reutiliza `DeviceCloud.Client`, sí el protocolo) |

### Términos

Se usan los del [glosario](../research/01-glosario.md) (Dispositivo, Job, Ejecución, Origen, Pauta, Plan, Índice local, Manifiesto, Subida, `DeviceRoot`, Versión). Términos propios de este documento:

| Término | Definición |
|---|---|
| **Proceso en segundo plano** | La instancia del agente que arranca la tarea programada (Windows) o la unidad `systemd --user` (Linux) y ejecuta la pauta. En el código, `AgentHost` |
| **Propietario del estado** | El proceso que tiene el **bloqueo de instancia** del usuario: el proceso en segundo plano o, si no está en marcha, el CLI que lo tomó para una orden (§8.2). Solo él habla con el servidor y refresca la credencial |
| **Orden local** | Petición del CLI al propietario del estado (`link`, `unlink`, `run-now`, `restore`) guardada en el estado local (§8.2) |
| **Línea base de un origen** | Conjunto de rutas del índice que el servidor confirmó para un origen tras un escaneo completo, y la identidad de la raíz del origen con la que se tomaron. Sin línea base no se informa ningún borrado (§4.7) |
| **Paquete del agente** | Instalador publicado por el servidor para una plataforma (MSI, `.deb` o `tar.gz`) con su SHA-256 (§10) |

## 2. Arquitectura hexagonal del agente

ADR-0002 rige el servidor; el agente aplica las mismas reglas a su escala **(decisión local)**: dominio y casos de uso sin dependencias de plataforma, puertos para todo lo que toca el sistema operativo o la red y adaptadores por plataforma con suites de contrato (ADR-0017).

### 2.1 Proyectos

| Proyecto | Contenido | Referencia a |
|---|---|---|
| `src/Shared/DeviceCloud.Contracts` | DTOs del protocolo (E4) y sus ampliaciones de E6 ([protocolo-backup.md §8](protocolo-backup.md#8-ampliaciones-de-e6)) | nada |
| `src/Shared/DeviceCloud.Client` | Cliente .NET del protocolo: canal HTTP, credencial, protocolo de backup y restauración, tus ([cliente-dotnet.md](cliente-dotnet.md)) | `DeviceCloud.Contracts` |
| `src/Agents/DeviceCloud.Agent.Pc.Core` | Dominio y casos de uso del agente: motor de backup (`Backup/`), restauración (`Restore/`), pauta (`Scheduling/`), estado local (puertos), órdenes locales (`Commands/`), actualización (`Updates/`) y los **puertos de plataforma** (§2.3). Carpeta `Export/` vacía reservada para E10 | `DeviceCloud.Client`, `DeviceCloud.Contracts` |
| `src/Agents/DeviceCloud.Agent.Pc.State.Sqlite` | Adaptador del estado local (§3) con `Microsoft.Data.Sqlite` (§2.5) | `Core` |
| `src/Agents/DeviceCloud.Agent.Pc.Platform.Windows` | Adaptadores de Windows (§2.4). TFM `net10.0-windows10.0.19041.0` (necesario para la API de coste de la red) | `Core` |
| `src/Agents/DeviceCloud.Agent.Pc.Platform.Linux` | Adaptadores de Linux (§2.4) | `Core` |
| `src/Agents/DeviceCloud.Agent.Pc` | Raíz de composición y ejecutable único `devicecloud-agent`: el CLI (§8) y, con `devicecloud-agent run --background`, el proceso en segundo plano (*Generic Host*, `UseSystemd()` en Linux) | todos los anteriores |

**Un solo ejecutable** **(decisión local)**: en Windows se compila con `OutputType=Exe` (consola) para el CLI, y la tarea programada lo lanza con `run --background` a través de `conhost.exe --headless` (o, si no está disponible, con la opción de la tarea «oculta»), de modo que no aparece ninguna ventana. Si en la implementación esto no ocultara la consola en todas las versiones de Windows 10/11 admitidas, se añade un segundo ejecutable `devicecloud-agentw` (`WinExe`) con la misma raíz de composición; lo decide 0207 con una prueba en el runner de Windows y lo anota en el PR.

Se eliminan del esqueleto de la Fase 0 la referencia a `Microsoft.Extensions.Hosting.WindowsServices` (ADR-0031: no es un servicio) y `AgentWorker.cs`.

### 2.2 Reglas de dependencia (tests de arquitectura)

Comprobadas en `tests/Architecture.Tests` (issue 0186):
- `DeviceCloud.Contracts` no referencia ningún proyecto (ya en E4) y `DeviceCloud.Client` solo `DeviceCloud.Contracts`; ninguno referencia proyectos de servidor (`DeviceCloud.Host`, módulos, adaptadores) ni del agente.
- `Agent.Pc.Core` no referencia `Platform.*`, `State.Sqlite`, `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData` ni APIs de Windows (`Microsoft.Win32`, WinRT); no usa `System.IO.File*`/`Directory*` fuera de los adaptadores (regla por espacio de nombres, con la excepción explícita de `Path`).
- `Platform.Windows` y `Platform.Linux` no se referencian entre sí.
- Ningún proyecto del agente referencia código de servidor.
- Paquetes por proyecto según §2.5 (Q94): `System.CommandLine` solo en `DeviceCloud.Agent.Pc`; `Microsoft.Extensions.FileSystemGlobbing` solo en `Agent.Pc.Core`, y dentro de él solo en el espacio de nombres del envoltorio de filtros (`Backup.Filters`), sin usar `Matcher.Execute` ni `DirectoryInfoWrapper` (que leen el disco); `DeviceCloud.Client` sigue sin paquetes fuera de .NET.

### 2.3 Puertos de plataforma

En `Agent.Pc.Core/Platform`. Todas las rutas que cruzan un puerto son `LocalPath` (ruta absoluta del sistema, ya normalizada por el adaptador) **(decisión local)**.

```csharp
// Sistema de ficheros: lectura para el backup, escritura para la restauración.
public interface IFileSystem
{
    Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct);       // §4.7: existe, tipo de volumen, identidad (con el UUID o GUID del volumen), punto de montaje vacío
    IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, CancellationToken ct);    // sin seguir enlaces; FsEntry lleva tipo, tamaño, mtime UTC, atributos y FileId; el atributo `UndecodableName` marca un nombre que la plataforma no ha podido decodificar (p. ej. bytes no UTF-8 en Linux): no se copia y da `client_invalid_name`
    Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct);                         // lstat: null si no existe
    Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct);              // tipo de sistema de ficheros, id del volumen, red o local,
                                                                                            // FileIdentityStable (false en vfat/exFAT de Linux y FAT de Windows)
    Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct);                   // lectura compartida; FileLockedException si el sistema lo bloquea
    // Restauración (§9): todo relativo a un manejador de carpeta abierto sin seguir enlaces,
    // para que nadie pueda cambiar una carpeta de la ruta por un enlace entre la comprobación y la escritura.
    Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct);   // falla si la escriben otros usuarios o es un enlace
    Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct); // O_NOFOLLOW|O_DIRECTORY / FILE_FLAG_OPEN_REPARSE_POINT
    Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct);           // O_CREAT|O_EXCL|O_NOFOLLOW, nombre .dc-restore-<aleatorio>.tmp
    Task CommitTempAsync(WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct);
    Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct);       // lstat relativo al manejador: null si no existe
    Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct); // sin seguir enlaces
    Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct); // nunca reemplaza
    Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct);           // solo ficheros (temporales huérfanos)
    PathRules Rules { get; }                                                               // nombres válidos, sensibilidad a mayúsculas, separador
}

// Secretos del usuario: credencial del Dispositivo (§7.4).
public interface ICredentialStore
{
    Task<StoredCredential?> LoadAsync(CancellationToken ct);
    Task SaveAsync(StoredCredential credential, CancellationToken ct);                     // atómica y durable (escritura en temporal + fsync + renombrado)
    Task DeleteAsync(CancellationToken ct);
    Task<CredentialStoreHealth> CheckAsync(CancellationToken ct);                           // permisos del fichero y de la carpeta
}

// Energía y red: condiciones de la pauta (§5). Unknown = el sistema no da el dato.
public interface IDeviceConditions
{
    Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct);                   // Met | NotMet | Unknown
    Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct);
}

// Programador: arranque con la sesión del usuario (§11). Lo usa el instalador a través del CLI.
public interface IStartupRegistration
{
    Task<StartupRegistrationState> GetStateAsync(CancellationToken ct);
    Task RegisterAsync(LocalPath executable, CancellationToken ct);                        // tarea programada oculta / unidad systemd --user
    Task UnregisterAsync(CancellationToken ct);
}
// GetState devuelve NotRegistered | Registered | Disabled | Unavailable (sin systemd de usuario; con Warning para el usuario).
// Con Unavailable, Register y Unregister no fallan: quien registra consulta GetState para mostrar el aviso.

// Proceso: baja prioridad de CPU y E/S (§6) e instancia única (§8.2).
public interface IProcessEnvironment
{
    void EnterLowPriority();
    Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct);              // null si otro proceso del usuario lo tiene; agent.lock junto a la credencial
    bool IsPrivilegedUser { get; }                                                          // root / SYSTEM / administrador elevado
    string MachineId { get; }                                                               // /etc/machine-id o MachineGuid (§7.4)
    AgentPaths Paths { get; }                                                               // carpetas de estado, configuración, logs y binarios (§3.1)
}

// Papelera del sistema para la restauración con --overwrite (§9).
public interface ITrashBin
{
    Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct);              // Moved | NotAvailable
}

// Señal de cambios del FileSystemWatcher (§4.11).
public interface IChangeWatcher
{
    IChangeSubscription Watch(LocalPath root);                                              // directorios sucios y desbordamientos
}
```

Los tipos que acompañan a los puertos están en `Agent.Pc.Core/Platform` (0191). `IFileSystem` y sus suites fijan además que:

- `StatAsync` se comporta como `lstat`; un punto de montaje visto desde su carpeta es `Link`, y como raíz de fuente es un directorio.
- `ProbeSourceRootAsync` devuelve hechos (existe, tipo, volumen, identidad, punto de montaje vacío); el motor decide `Changed`, `SuspiciousEmpty` o `Unsupported`.
- Un enlace, algo que no es carpeta o un destino escribible por otros se rechaza con `UnsafePathException` (motivo `Link`, `NotADirectory` o `WritableByOthers`); un fichero bloqueado, con `FileLockedException`; un nombre que no es un solo segmento válido, con `ArgumentException`.
- Liberar un temporal sin confirmarlo lo borra.

Las suites de contrato están en `tests/Contracts/Agent/Platform` y los fakes en memoria en `tests/Contracts/Agent/Fakes`.

Además: `TimeProvider` (reloj de pared y monotónico) y `IAgentStateStore` (§3), que es un puerto del estado local, no de plataforma.

### 2.4 Adaptadores por plataforma

| Puerto | Windows | Linux |
|---|---|---|
| `IFileSystem` | API de .NET con rutas extendidas (`\\?\`) cuando hace falta; atributos `ReparsePoint` (enlaces simbólicos, *junctions*, puntos de montaje), `RecallOnDataAccess`/`RecallOnOpen`/`Offline` (marcadores de OneDrive y otros proveedores en la nube); identidad de la raíz = **GUID del volumen** (`GetVolumeNameForVolumeMountPoint`) y su número de serie, junto al `FileId`; `FileIdentityStable = false` en FAT/exFAT; `DriveInfo.DriveType` (`Network` → no admitido); restauración con manejadores abiertos con `FILE_FLAG_OPEN_REPARSE_POINT` que se mantienen abiertos mientras se escribe debajo | `statx` y `readdir` a nivel de bytes (`LibraryImport`); identidad de la raíz = **UUID del sistema de ficheros** (el origen del montaje en `/proc/self/mountinfo`, resuelto contra los enlaces de `/dev/disk/by-uuid`, sin dependencias) más `st_ino`; en btrfs el UUID es común a todos los subvolúmenes y sus inodos se repiten, así que el `VolumeId` es `<uuid>/subvolid=<n>` (de las opciones de `mountinfo`); un subvolumen anidado bajo el punto de montaje, sin línea propia (su `st_dev` difiere del del punto), o un montaje sin `subvolid`, queda con `VolumeId` vacío; `st_dev` no sirve como identidad persistente (un *loop device* reutilizado conserva el número), solo para comparar dentro del mismo arranque (§4.2); `FileIdentityStable = false` en `vfat`, `exfat`, `msdos`, `ntfs`, `ntfs3` y `fuseblk` (sus inodos cambian en cada montaje); `/proc/self/mountinfo` para tipos de red (`nfs`, `cifs`, `smb3`, `sshfs`, `fuse.sshfs`…) y puntos de montaje; restauración con `openat(dirfd, …, O_NOFOLLOW \| O_DIRECTORY)` y temporales con `O_CREAT \| O_EXCL \| O_NOFOLLOW` |
| `ICredentialStore` | **DPAPI** del usuario (`ProtectedData`, `DataProtectionScope.CurrentUser`, con entropía adicional fija del producto) en `%LOCALAPPDATA%\DeviceCloud\Agent\credential.bin`; sustitución atómica con `File.Replace` y escritura con `FileOptions.WriteThrough` | Fichero JSON en `$XDG_CONFIG_HOME/devicecloud-agent/credential.json` (o `~/.config/…`) con modo **0600** creado así desde el principio (`UnixCreateMode`), carpeta 0700; escritura en temporal 0600, `fsync` del fichero, `rename`, `fsync` de la carpeta |
| `IDeviceConditions` | Red: API WinRT de coste de la conexión (`NetworkCostType` `Unrestricted` = no medida); energía: `GetSystemPowerStatus` (`ACLineStatus` 1 = enchufado, 255 = desconocido) | Red: `nmcli -t -f GENERAL.METERED dev show` de la conexión por defecto (`no`/`no (guessed)` = no medida); sin NetworkManager, `Unknown`. Energía: `/sys/class/power_supply/*` (`type` `Mains` con `online` 1; sin batería, se considera enchufado) |
| `IStartupRegistration` | Tarea programada **oculta** «DeviceCloud Agent» en la carpeta raíz del Programador con desencadenador **al iniciar sesión de este usuario**, «ejecutar solo si el usuario ha iniciado sesión», reinicio ante fallo cada 1 min hasta 3 veces (**propuesta local**) y sin límite de duración; si Windows deniega la tarea a un usuario estándar, clave `Run` de `HKCU` con el mismo ejecutable y modo oculto, sin reinicio ante fallo, y aviso en `status`; **nunca se pide administrador** ([Q96](../research/05-preguntas-resueltas.md#q96), confirmada) | Unidad `devicecloud-agent.service` de `systemd --user` (`Restart=on-failure`, `Nice=19`, `IOSchedulingClass=idle`, `CPUSchedulingPolicy=idle`), `systemctl --user enable --now`; `loginctl enable-linger` solo si el usuario lo pide en la instalación |
| `IProcessEnvironment` | `PROCESS_MODE_BACKGROUND_BEGIN` (CPU, E/S y memoria en baja prioridad); fichero `agent.lock` abierto con `FileShare.None` **junto a la credencial**; `MachineGuid` de `HKLM\SOFTWARE\Microsoft\Cryptography` | `setpriority` a 19 e `ioprio_set` con `IOPRIO_CLASS_IDLE` (además de lo de la unidad); `flock(LOCK_EX \| LOCK_NB)` sobre `agent.lock` **junto a la credencial** y sobre su carpeta (borrar el fichero no deja entrar a una segunda instancia); `/etc/machine-id` |
| `ITrashBin` | `SHFileOperationW` con `FO_DELETE \| FOF_ALLOWUNDO \| FOF_NOCONFIRMATION \| FOF_SILENT \| FOF_NOERRORUI` (Papelera de reciclaje); en una unidad sin papelera, `NotAvailable` | Especificación *FreeDesktop Trash* en `$XDG_DATA_HOME/Trash` si el fichero está en el mismo sistema de ficheros, o `$topdir/.Trash-$uid`; si no se puede, `NotAvailable` |
| `IChangeWatcher` | `FileSystemWatcher` con `IncludeSubdirectories` y búfer de 64 KiB | `FileSystemWatcher` (inotify); si se agota `max_user_watches`, se trata como desbordamiento. En ambos, `ChangeBatch.NewDirectories` da las carpetas creadas o movidas y un cambio de atributos o permisos ensucia su carpeta |

Ninguno de estos adaptadores añade paquetes salvo `System.Security.Cryptography.ProtectedData` en Windows (§2.5). Lo que necesita llamadas nativas usa `LibraryImport` **(decisión local)**.

Detalles del adaptador de Linux (issue 0193) **(decisión local)**:
- Un volumen sin UUID (`tmpfs`, `overlay`, red, ZFS) tiene `VolumeId` vacío: no hay certeza sobre la identidad de la raíz y no se inventa una. Un `VolumeId` vacío nunca es igual a otro, tampoco a otro vacío.
- «Punto de montaje vacío» (`SuspiciousEmpty`) es una carpeta vacía que es `autofs` o que figura en `/etc/fstab` sin nada montado. Una unidad `.mount` de systemd que no esté en `fstab` no se reconoce así; el cambio de identidad de la raíz sigue impidiendo los borrados.
- `OpenDestinationRootAsync` y `OpenOrCreateChildDirectoryAsync` rechazan una carpeta de otro usuario (salvo `root`), o sin *sticky* y escribible por otros o por un grupo que no sea el privado del usuario (§9, N9), de modo que las carpetas nacidas con `umask 002` se admiten; las que crea el agente son 0755.
- Sin `renameat2` (`RENAME_NOREPLACE`), `CommitTempAsync` usa `linkat` y, sin enlaces duros, reserva el nombre con `O_EXCL` y renombra encima.
- `ICredentialStore.CheckAsync` corrige a 0600 un fichero con permisos abiertos y lo da por seguro; una carpeta abierta la cierra a 0700 pero devuelve `Insecure`, porque otros pudieron entrar. Un `credential.json` que es un enlace es `Insecure`.

Detalles del adaptador de Windows (issue 0194) **(decisión local)**:
- Un punto de reanálisis es un enlace solo si su etiqueta es un sustituto de nombre (enlace simbólico, unión o punto de montaje). Los de la nube o la deduplicación son ficheros y carpetas corrientes; un fichero cuyo contenido solo está en la nube se marca `CloudPlaceholder` y no se abre.
- Las raíces de red (UNC o unidad conectada) se reconocen sin tocar la red. `VolumeId` es `{guid}/{serie}`; en FAT y exFAT la identidad de fichero no es estable.
- Las carpetas de destino se abren compartiendo el borrado, para que se puedan renombrar mientras tanto; toda escritura es relativa al descriptor (`NtCreateFile`, `NtSetInformationFile`). Se rechaza la que permite escribir a `Todos`, `Usuarios` o `Usuarios autentificados`, lo que incluye las carpetas creadas directamente en la raíz de una unidad.
- Un volumen montado en una carpeta usado como raíz de una Fuente se informa como enlace.

Detalles del adaptador de Windows (issue 0195) **(decisión local)**:

- Credencial: el temporal se escribe con `WriteThrough` y vaciado a disco; `File.Replace` sin copia de seguridad (`File.Move` en el primer guardado). `CheckAsync` acepta como propietario al usuario o al propietario por defecto de su token (Administradores, si está elevado). Si la carpeta concede lectura o escritura a `Everyone`, `Users` o `Authenticated Users`, la cierra (ACL protegida para el usuario, `SYSTEM` y Administradores) y devuelve `Insecure`; si solo lo concede el fichero, lo corrige y devuelve `Secure`.
- Tarea programada: se crea con la API COM de Task Scheduler 2.0 (sin paquetes ni ficheros temporales) y arranca `conhost.exe --headless "<ejecutable>" run --background` sin ventana. Si Windows la deniega, se usa la clave `Run` de `HKCU` y `WindowsStartupRegistration.CurrentMechanism()` dice cuál de las dos está en uso (para `status`). La desactivación de la entrada `Run` desde el Administrador de tareas no se detecta.
- Papelera: solo en unidades locales fijas. `SHFileOperationW` borra definitivamente, sin avisar, si la papelera está desactivada o el fichero no cabe; por eso antes se crea un enlace duro `<nombre>.dc-replaced-<aaaammdd-hhmmss>-<aleatorio>` y solo se retira cuando la papelera tiene el registro `$I` del fichero. Si no, el fichero vuelve a su nombre y el resultado es `NotAvailable`. También es `NotAvailable` una carpeta o un volumen sin enlaces duros (FAT, exFAT).

Detalles del adaptador de Linux (issue 0218) **(decisión local)**:

- Red: `nmcli` se busca en las entradas absolutas de `PATH` y se ejecuta con `LC_ALL=C` y 5 s de tiempo máximo (`-t -f GENERAL.METERED,IP4.GATEWAY,IP6.GATEWAY dev show`). La conexión predeterminada es la única con puerta de enlace; ninguna o varias dan `Unknown`.
- Energía: enchufado si algún cargador está `online` o si no hay batería del sistema (las de `scope=Device` no cuentan).
- Papelera: mueve ficheros y enlaces, no carpetas. La del usuario se usa si está en el mismo montaje y dispositivo que el fichero; las carpetas de una papelera deben ser reales, del usuario y sin escritura de grupo ni de otros.

### 2.5 Dependencias aprobadas (Q94)

Decisión del usuario ([Q94](../research/05-preguntas-resueltas.md#q94), 2026-11-09). Ningún ADR enumera las dependencias del agente, así que la aprobación queda en esta tabla y en la fila de Q94, sin ADR nuevo **(decisión local**, ver la nota de abajo**)**. Las versiones se fijan en `Directory.Packages.props` (gestión central de paquetes) y la comprobación de paquetes por proyecto de los tests de arquitectura (§2.2, 0186, con 0099 si ya existe) prohíbe cualquier otra. Además de las de la tabla, siguen permitidos los paquetes del *Generic Host* que ya trae el esqueleto (`Microsoft.Extensions.Hosting` y `Microsoft.Extensions.Hosting.Systemd`, ADR-0031) y sus abstracciones `Microsoft.Extensions.*` (registro, configuración, inyección de dependencias) en `Core`.

| Dependencia | Tipo | Proyecto | Para qué |
|---|---|---|---|
| `Microsoft.Data.Sqlite` | Paquete NuGet | `Agent.Pc.State.Sqlite` | Estado local e índice en SQLite (ADR-0031, §3; 0192) |
| `System.Security.Cryptography.ProtectedData` | Paquete NuGet | `Agent.Pc.Platform.Windows` | DPAPI del usuario para la credencial (ADR-0031, §7.4; 0195) |
| `System.CommandLine` (2.x estable) | Paquete NuGet | `DeviceCloud.Agent.Pc` (raíz de composición) | Análisis de argumentos, ayuda y validación de las órdenes del CLI (§8; 0203, 0205, 0220). La ayuda y los mensajes de error se traducen al español con los textos propios del CLI |
| `Microsoft.Extensions.FileSystemGlobbing` | Paquete NuGet | `Agent.Pc.Core` | Patrones *glob* de los filtros de los Jobs, detrás del envoltorio `JobFilterMatcher` (§4.3; 0196) |
| WiX Toolset | Herramienta de compilación (no se distribuye con el agente) | `installers/windows/` | MSI por usuario (ADR-0031, §11.1; 0207). Fijado en la **5.0.2** como herramienta local (`.config/dotnet-tools.json`): licencia MS-RL, sin acuerdo que aceptar. Desde la 6, usar los binarios supone aceptar el acuerdo de la cuota de mantenimiento (`OSMFEULA.txt`), que solo obliga a pagar a quien genere ingresos; pasar a una versión posterior es decisión del usuario |

**Sin dependencia**: el log a ficheros sigue siendo un proveedor propio y mínimo sobre `Microsoft.Extensions.Logging` (sin Serilog; §15, 0219); `minisign` es una **herramienta** de la release y del usuario, no una dependencia del código (el agente no verifica firmas, §10); el cliente tus es propio sobre `HttpClient` (Q95, [cliente-dotnet.md §5](cliente-dotnet.md#5-cliente-tus)).

**Por qué no hay ADR nuevo** **(decisión local)**: con Q85 hizo falta ADR-0030 porque ADR-0027 enumeraba las dependencias aprobadas de la PWA y dejaba las demás como pregunta, así que aprobar `tus-js-client` ampliaba la decisión de un ADR aceptado. ADR-0031 no enumera ni excluye dependencias del agente; las dos nuevas son paquetes de Microsoft de la familia de .NET, quedan detrás de límites locales (la raíz de composición y `JobFilterMatcher`) y se pueden sustituir sin tocar el resto. Basta con la fila de Q94 y esta sección, como con las demás decisiones de diseño reversibles y locales.

## 3. Estado local (SQLite)

### 3.1 Ficheros y carpetas por usuario

| Qué | Windows | Linux |
|---|---|---|
| Estado (`state.db`, `logs/`) | `%LOCALAPPDATA%\DeviceCloud\Agent\` | `$XDG_STATE_HOME/devicecloud-agent/` (por defecto `~/.local/state/…`), modo 0700 |
| Credencial, CA propia y bloqueo de instancia (`agent.lock`) | `%LOCALAPPDATA%\DeviceCloud\Agent\credential.bin` (DPAPI), `ca.pem`, `agent.lock` | `$XDG_CONFIG_HOME/devicecloud-agent/credential.json` (0600, carpeta 0700), `ca.pem`, `agent.lock` |
| Binarios | `%LOCALAPPDATA%\Programs\DeviceCloud Agent\` (MSI por usuario) | `/opt/devicecloud-agent/` (`.deb`) o `~/.local/share/devicecloud-agent/` (`tar.gz`) |

El bloqueo de instancia va **junto a la credencial** (revisión del PR #14, N3): si alguien apunta `XDG_STATE_HOME` a otra carpeta, dos procesos con la misma credencial siguen excluyéndose.

Al arrancar, el agente comprueba **(decisión local)**:
- que las carpetas de estado y de credencial **no son legibles ni escribibles por otros usuarios** (Linux: modo; Windows: que la ACL no conceda acceso a `Everyone`, `Users` ni `Authenticated Users`). Si lo son, corrige los permisos si es el propietario y, si no puede, se niega a arrancar con un error claro;
- que la carpeta de estado y la de la credencial **no están en un sistema de ficheros de red** (`GetVolumeInfoAsync`); si lo están, no arranca (SQLite y los bloqueos no son fiables ahí, y otra máquina podría usar la misma credencial) (N3);
- que no corre como `root`/`SYSTEM` ni elevado, salvo con `--allow-privileged` (§14).

### 3.2 Tablas

`state.db` en modo WAL, `synchronous=FULL`, `foreign_keys=ON` y `secure_delete=ON` (lo borrado se sobrescribe, revisión del PR #14, B3) **(decisión local)**. Migraciones propias numeradas (`SchemaVersion`).

```
AgentConfig(Key PK, Value)
     -- serverUrls (la principal y las alternativas, ADR-0018), deviceId, deviceName, platform,
     -- linkedAt, credentialState{None|Active|RelinkRequired|Revoked},
     -- uploadBandwidthLimitBytesPerSecond? (de la respuesta de Jobs, backup.md §15.1)
     -- (la CA propia y su huella viven con la credencial, §7.4, para sobrevivir a una reconstrucción)

JobCopy(JobId PK, Revision, Enabled, Json, ReceivedAt)
     -- copia de la última respuesta de GET /api/backup/device/jobs, con su ETag en AgentConfig

SourceState(JobId, SourcePosition, SourceName, ClientPath, DeviceRootNodeId, RootIdentity?, Baseline{None|Established},
            LastScanAt?, LastScanComplete, LastFullVerifyAt?, FullVerifyRequired,
            LastProbe{Ok|NotFound|Unsupported|Changed|SuspiciousEmpty|Error}, IndexGeneration, PK(JobId, SourceName))
     -- RootIdentity: (GUID o UUID del volumen, FileId o st_ino) de la raíz del origen al fijar la línea base (§4.7)
     -- DeviceRootNodeId y SourceName: los de la copia del Job con los que se confirmó el índice; si cambian, FullVerifyRequired (§4.12)
     -- IndexGeneration: se incrementa al reconstruir el índice (§3.3)

IndexEntry(JobId, SourceName, RelativePath, Size, MTimeUtc, Sha256, FileIdentity?,
           State{Pending|Confirmed|DeletionReported}, LastResult?, LastSeenScanId, ConfirmedAt?,
           PK(JobId, SourceName, RelativePath))
     -- RelativePath: la del protocolo (con '/'), exacta, sin normalizar (la normalización la hace el servidor)
     -- Confirmed: el servidor la clasificó unchanged, confirmó el link o la subida (created/superseded)

LocalRun(Id PK, JobId, JobRevision, ServerRunId?, Trigger, Kind{Normal|FullVerify|Continuation},
         Phase{Scanning|Planning|Closing|Uploading|Completing|Done|Failed|Cancelled},
         ScanId, StartedAt, FinishedAt?, EndReason?, Stats json)
LocalPendingPlan(JobId, Seq, SourceName, RelativePath, Kind{File|Deletion}, Size?, MTimeUtc?, Sha256?, PK(JobId, Seq))
     -- lo que queda pendiente de una Ejecución que no cupo en planMaxEntries (§4.8, N7)
LocalRunBatch(LocalRunId, Seq, BatchId, EntryCount, DeletionCount, State{Pending|Accepted}, PK(LocalRunId, Seq))
     -- BatchId se genera y se guarda ANTES de enviar el lote: un reintento usa el mismo (idempotencia de E4)
LocalRunEntry(LocalRunId, Seq, SourceName, RelativePath, Kind{File|Deletion}, Size?, MTimeUtc?, Sha256?,
              EntryId?, Result?, UploadId?, TusLocation?, Attempts, PK(LocalRunId, Seq))
LocalRunIssue(LocalRunId, Seq, SourceName, RelativePath?, Code, PK(LocalRunId, Seq))   -- client_*, como mucho 1000

LocalCommand(Id PK, Kind{Link|Unlink|RunNow|Restore|Stop|Refresh}, Args json, State{Queued|Running|Succeeded|Failed|Cancelled},
             Progress json?, Result json?, CreatedAt, UpdatedAt, RequestedByPid)
     -- el código de vinculación se borra de Args en cuanto se canjea o falla
RestoreItem(CommandId, Seq, ServerPath, NodeId, VersionId, Sha256, Size, SourceMTime, LocalPath,
            State{Pending|Done|Skipped|Failed}, Reason?, PK(CommandId, Seq))

StatusNote(Key PK, Severity, Json, At)
     -- avisos para status y la PWA: actualización disponible, protocolo no admitido, relink_required,
     -- desfase de reloj, credencial con permisos inseguros, último contacto con el servidor
```

Ningún secreto vive en `state.db` (la credencial está en su almacén, §7.4) salvo el código de vinculación mientras la orden `link` está en cola (vida de 10 min, se borra al usarlo).

**Retención** (`IAgentStateStore.PruneAsync`, para que `state.db` no crezca sin límite) **(decisión local)**. Se ejecuta cada vez que la lista de Jobs se recibe bien (también con 304) y nunca si la consulta falla:

- de las Ejecuciones terminadas se borran `LocalRunEntry` y `LocalRunBatch`; quedan `LocalRun` y sus incidencias;
- de cada Job se conservan las últimas 100 Ejecuciones (las que no han terminado no se borran);
- un Job que el servidor deja de devolver se anota (`jobAbsentSince:<jobId>` en `AgentConfig`); si sigue ausente 30 días después y no tiene una Ejecución sin terminar, se borran sus `SourceState`, `IndexEntry`, `LocalRun` y `LocalPendingPlan`. Si reaparece antes, la cuenta vuelve a empezar;
- las órdenes `Restore` terminadas hace 30 días se borran con sus `RestoreItem`;
- el espacio se devuelve con `auto_vacuum=INCREMENTAL` e `incremental_vacuum`, sin `VACUUM` completo. Una base creada antes reutiliza sus páginas libres, pero no encoge.

### 3.3 Integridad y reconstrucción

- Al arrancar: `PRAGMA quick_check`. Si falla, o la base no se abre, o la migración falla: se renombra `state.db` a `state.db.corrupt-<fecha>` (se conservan las dos últimas, **propuesta local**), se crea una base nueva, se reconstruye `AgentConfig` desde la credencial (que guarda `deviceId`, las URL y la CA propia, §7.4) y se pide de nuevo la lista de Jobs. **Todas** las fuentes quedan con `Baseline = None` e `IndexGeneration + 1` **(decisión local)**.
- Un índice perdido o reconstruido **nunca propaga borrados**: sin línea base no hay candidatos a borrado (§4.7). La primera Ejecución tras reconstruir envía todos los ficheros (el prefiltro no tiene datos): el servidor responde `unchanged` a lo que ya tiene, sin transferir nada. Si el plan supera `planMaxEntries`, se reparte entre varias Ejecuciones (§4.8).
- Si la base es de una versión del esquema **más nueva** que el agente (instalación de una versión anterior), el agente no arranca y lo dice en `status` **(decisión local)**.
- Implementación (`IAgentStateStore` en `Core`, adaptador en `State.Sqlite`): solo el proceso dueño del estado crea, migra o reconstruye; la CLI abre como cliente y, si la base falta, está dañada o es de un esquema anterior, falla sin tocarla. Los errores del entorno (bloqueo, permisos, disco lleno, E/S) no apartan la base. La generación del índice se guarda en `AgentConfig` (`indexGeneration`), ninguna fuente se guarda con una menor, y una reconstrucción interrumpida se completa en el siguiente arranque a partir de la copia apartada. `AgentConfig` guarda además `jobsETag`.

## 4. Motor de backup

### 4.1 Ciclo de una Ejecución

```
Pauta o «ejecutar ahora» → condiciones (§5) → escaneo de cada origen (§4.2) y salvaguardas (§4.7)
  → candidatos (prefiltro §4.4) y borrados (§4.7) → POST /api/backup/runs
  → lotes de manifiesto (§4.8) → plan/close (repetir mientras 202)
  → subidas tus (como mucho 4) con replan tras 460 → complete con clientIssues
  → índice actualizado entrada a entrada (§4.9)
```

Un Job a la vez por Dispositivo **(decisión local)**: el agente ejecuta los Jobs pendientes en serie, por orden de vencimiento, para no competir por disco y red; el servidor admite varios a la vez, pero no hace falta. Cada fase guarda su progreso en `LocalRun*` antes de hablar con el servidor, para poder reanudar (§12).

### 4.2 Escaneo

- Recorrido en anchura de cada origen desde su `ClientPath` (carpeta o fichero suelto), **sin seguir enlaces simbólicos, *junctions* ni puntos de montaje** que aparezcan dentro del origen (protocolo §6: «ni se siguen ni se guardan»): se anotan como `client_symlink_skipped`. Un punto de montaje dentro del origen se trata como un enlace **(decisión local)**: así un disco montado dentro de una carpeta no se mezcla con ella y su desmontaje no parece un borrado masivo.
- Por cada entrada, `FsEntry` con tipo, tamaño, `mtime` UTC, atributos e identidad de fichero; ninguna lectura de contenido en esta fase.
- Un directorio que no se puede listar (permisos, error de E/S) se anota como `client_unreadable` con su ruta relativa, se marca su subárbol como **incompleto** en este escaneo y se sigue con el resto (§4.7: nada de lo que hay debajo se informa como borrado).
- El escaneo de un origen es **completo** si se recorrió entero sin directorios incompletos; solo un escaneo completo fija o mantiene la línea base.
- **El agente no se copia a sí mismo** (revisión del PR #14, B3): `ScanEngine` excluye siempre, sin incidencia y sin que los filtros del Job puedan cambiarlo, sus carpetas de estado, configuración, credencial, logs y binarios (`IProcessEnvironment.Paths`), aunque un origen las contenga (por ejemplo, `C:\Users\lucia` o `~`). Una carpeta es la del agente si coincide el `FileId` **y** el dispositivo en curso (`FsEntry.Device`, `st_dev` en Linux, válido solo dentro del arranque); sin dispositivo (Windows), el `FileId` y un `VolumeId` no vacío. El inodo solo no basta: se repite entre subvolúmenes btrfs y conjuntos ZFS. Lo excluido así tampoco cuenta como borrado. Excluye también los temporales de la restauración (`.dc-restore-*.tmp`, §9) para no subir un fichero a medio escribir (N10).

### 4.3 Filtros

Los del Job (`include`, `exclude`, `maxFileSizeBytes`, `excludeHidden`) y los de cada origen ([backup.md §2.2](backup.md#22-reglas-de-los-jobs)); el servidor solo valida la sintaxis. Semántica en el agente **(decisión local)**:
- Patrones glob sobre la ruta relativa con `/`: `*` (cualquier secuencia sin `/`), `**` (cualquier número de segmentos), `?` (un carácter). Sin `include`, todo entra; con `include`, solo lo que casa con alguno. `exclude` gana. Si los filtros del origen existen, sustituyen a los del Job para ese origen.
- En Windows, sin distinguir mayúsculas (como su sistema de ficheros); en Linux, distinguiéndolas.
- `excludeHidden`: nombre que empieza por `.`, y en Windows además el atributo `Hidden` o `System`.
- Lo excluido por filtros **no es una incidencia** y **nunca** cuenta como borrado: si un fichero ya confirmado pasa a estar excluido (el usuario cambió los filtros), su entrada del índice se olvida sin enviar borrado (§4.7).

**Implementación con `Microsoft.Extensions.FileSystemGlobbing`** (decisión del usuario, [Q94](../research/05-preguntas-resueltas.md#q94); el envoltorio y los casos aparte son **decisión local**). La biblioteca no cubre por completo la semántica de E4, así que se usa detrás de un envoltorio `JobFilterMatcher` en `Core` (`Backup/Filters/`), que es lo único que la conoce:

| Semántica de E4 | ¿La cubre la biblioteca? | Qué hace `JobFilterMatcher` |
|---|---|---|
| `*` (cualquier secuencia sin `/`) y `**` (cualquier número de segmentos, también ninguno) | Sí | Se pasan tal cual a `Matcher` |
| `?` (exactamente un carácter que no es `/`) | **No**: la biblioteca trata `?` como un carácter literal | Los patrones con `?` no van a la biblioteca: el envoltorio los compila a una comparación propia por segmentos (`?` = un carácter, `*` = cualquier secuencia dentro del segmento, `**` = cualquier número de segmentos), con la misma regla de mayúsculas. Un fichero casa con `include` (o con `exclude`) si casa con algún patrón de cualquiera de los dos caminos |
| Mayúsculas: sin distinguir en Windows, distinguiéndolas en Linux | Sí, si se elige la comparación (por defecto **no** distingue) | `new Matcher(StringComparison.OrdinalIgnoreCase)` en Windows y `new Matcher(StringComparison.Ordinal)` en Linux, según la plataforma que da `IProcessEnvironment`; nunca el valor por defecto |
| Sin `include`, todo entra | No (sin `AddInclude`, no casa nada) | Sin `include`, el envoltorio añade `**/*` |
| `exclude` gana | Sí, con el modo por defecto (sin `preserveFilterOrder`) | No se activa `preserveFilterOrder` |
| Evaluar rutas relativas sin leer el disco | Sí, con las sobrecargas `Match` (en memoria; si la ruta no es absoluta, la resuelve contra el directorio actual) | Llama a `Match(raízFicticia, rutasRelativas)` con una raíz fija y nunca a `Execute` ni a `DirectoryInfoWrapper` (regla de §2.2). El recorrido lo sigue haciendo `ScanEngine` con `IFileSystem` |
| `[`, `]`, `{`, `}` y `!` | La biblioteca los trata como literales | Igual: E4 solo define `*`, `**` y `?`, así que son literales (también en la comparación propia) |
| Un nombre de Linux con `\` (válido allí) | No garantizado: la biblioteca puede tratar `\` como separador | En Linux, una ruta relativa con `\` se evalúa solo con la comparación propia |

Además, el envoltorio fija dos reglas que E4 no detallaba: un patrón de **`exclude`** que casa con una **carpeta** excluye todo su contenido (`exclude: ["tmp"]` deja fuera `tmp/x.jpg`, como hace la biblioteca), mientras que en **`include`** un patrón solo casa con ficheros; y `ScanEngine` puede **no descender** en una carpeta excluida así (`JobFilterMatcher.IsDirectoryExcluded`), que no cuenta como incompleta: sus entradas del índice se olvidan como cualquier excluido. Las dos reglas se comprueban con la misma tabla de casos en las dos plataformas (0196). `excludeHidden` y `maxFileSizeBytes` no son patrones y los aplica el envoltorio, no la biblioteca.

### 4.4 Prefiltro y hash

- Prefiltro de ADR-0013: si la entrada del índice está `Confirmed` y tiene el mismo `Size` y el mismo `MTimeUtc` **exactos** (y la misma identidad de fichero **solo si** el sistema de ficheros la declara estable, `VolumeInfo.FileIdentityStable`), el fichero **no se lee ni se envía** en el plan **(identidad de fichero: decisión local; detecta un fichero sustituido por otro con el mismo tamaño y fecha)**. En `vfat`/`exFAT` (memorias USB) los inodos cambian en cada montaje: allí no se usa, para no recalcular el hash de todo el disco cada vez que se conecta (revisión del PR #14, B1). La comparación es por igualdad, no por «más nuevo», para que un `mtime` hacia atrás (restauración, reloj desajustado, copia con fecha original) también cuente como cambio.
- Los demás son **candidatos**: se calcula su SHA-256 en streaming con `IncrementalHash` y un búfer de 1 MiB, en baja prioridad (§6), como mucho `HashParallelism` (1, **propuesta local**) a la vez.
- **Fichero que cambia mientras se lee**: tras calcular el hash se vuelve a hacer `stat`; si cambió el tamaño o el `mtime`, se repite (como mucho `HashRereadAttempts`, 3, **propuesta local**) y, si sigue cambiando, se omite como `client_file_changing` y se reintenta en la siguiente Ejecución. Si cambia **después** del hash, durante la subida, el servidor responde `460 hash_mismatch` y se sigue el flujo de E4 (§4.8).
- Un fichero mayor que `limits.maxFileBytes` del servidor se omite como `client_too_large` sin leerlo; uno excluido por `maxFileSizeBytes` del filtro, sin incidencia (§4.3).

### 4.5 Rutas y nombres frente a las reglas de E4

| Caso | Regla (protocolo-backup.md §6 y storage.md §2.3) |
|---|---|
| Separador | El adaptador de Windows convierte `\` en `/`. Ningún segmento vacío, `.` ni `..` |
| Prefijos de Windows | `\\?\`, `\\?\UNC\` y la letra de unidad nunca llegan al protocolo: la ruta relativa se calcula respecto a la raíz del origen ya normalizada (mayúsculas de la unidad, sin separador final) |
| Rutas largas | Admitidas en el disco (Windows con rutas extendidas); en el protocolo, como mucho `pathMaxChars` (1024) caracteres y `pathMaxSegments` (64) segmentos: si no, `client_path_too_long` sin enviar |
| Nombres | Cada segmento: 1–255 caracteres tras NFC, sin NUL ni caracteres de control. Un nombre de Linux que no es UTF-8 válido no se puede representar: `client_invalid_name` |
| Mayúsculas y NFC | El agente envía el nombre tal cual y compara como el servidor: NFC y mayúsculas invariantes (`NodeName.Normalize`). De varias rutas vistas con la misma clave solo se copia una: la `Confirmed`; si no hay, la que no fue rechazada por el nombre; si no, la primera por orden ordinal. Las demás no se copian y se informan como `client_name_conflict`, que no impide confirmar el enlace del fichero copiado. Una entrada del índice cuya clave tiene ahora otra ruta vista se olvida y nunca se propone como borrado (tampoco si solo cambió una carpeta), y un borrado contestado `ignored_conflicts_with_file` también la olvida (decisión del agente, 0196) |
| `ClientPath` de Windows | Se compara la ruta de la raíz sin distinguir mayúsculas (`C:\Users\Lucia` = `c:\users\lucia`) **(decisión local)** |
| `mtime` | UTC, RFC 3339 con `Z` y milisegundos (truncados, no redondeados). Las fechas futuras se envían tal cual: el servidor las anota como `future_mtime` |

### 4.6 Ficheros bloqueados, especiales y en la nube

| Caso | Qué hace el agente |
|---|---|
| Fichero bloqueado por otro proceso (Windows: violación de uso compartido; Linux: bloqueo obligatorio, raro) | Se omite con `client_file_locked` (una incidencia por entrada) y se reintenta en la siguiente Ejecución. Sin VSS ni instantáneas en el MVP |
| Sin permiso de lectura | `client_unreadable` |
| Enlace simbólico, *junction*, punto de montaje | No se siguen: `client_symlink_skipped` |
| Marcador de un proveedor en la nube (OneDrive *Files On-Demand* y similares: `RecallOnDataAccess`, `RecallOnOpen`, `Offline`) | No se lee (leerlo descargaría el fichero entero): `client_cloud_placeholder_skipped` **(decisión local)** |
| Fichero especial (dispositivo, *socket*, FIFO) | Se ignora sin incidencia |
| Fichero vacío | Se envía (`size: 0`) |

### 4.7 Borrados y salvaguardas de los orígenes

Decisión del usuario: un extraíble no montado se omite con `client_source_not_found` y **nunca** se propagan sus borrados; lo mismo con cualquier origen que no exista o esté vacío de forma sospechosa. Reglas **(mecanismo: decisión local)**:

1. **Sonda de la raíz** (`ProbeSourceRootAsync`) antes de escanear cada origen:

   | Resultado | Condición | Qué pasa en esta Ejecución |
   |---|---|---|
   | `NotFound` | La raíz no existe, o la unidad no está montada | No se escanea; `client_source_not_found` (nombre del origen, sin ruta); sin borrados |
   | `Unsupported` | Unidad de red: letra con `DriveType.Network`, montaje `nfs`/`cifs`/`smb3`/`sshfs`…, o una ruta UNC que ya estuviera guardada (desde Q100 el servidor rechaza las nuevas, [backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes)) | No se escanea; `client_source_unsupported`; sin borrados ([Q100](../research/05-preguntas-resueltas.md#q100), resuelta) |
   | `Changed` | La identidad de la raíz no es la de la línea base. Identidad = **GUID o UUID del volumen** (Windows: GUID y número de serie; Linux: UUID del sistema de ficheros resuelto desde `mountinfo` y `/dev/disk/by-uuid`) más el `FileId`/`st_ino` de la raíz cuando el sistema de ficheros lo da estable. Casos: otro disco en la misma letra o punto de montaje (también con el mismo *loop device*), o la carpeta se borró y se volvió a crear (revisión del PR #14, B1); otro subvolumen btrfs del mismo sistema de ficheros. Un índice btrfs guardado sin el subvolumen en la identidad tampoco coincide: no propaga borrados y la línea base se rehace | Se escanea y se envían los ficheros, pero **sin borrados**; `client_source_changed`; la línea base se rehace con el escaneo (si es completo) |
   | `SuspiciousEmpty` | La raíz existe pero el escaneo no encuentra **ninguna** entrada y la línea base tiene al menos un fichero; o la raíz es un punto de montaje vacío (carpeta de montaje sin volumen) | Sin borrados; `client_source_suspicious_empty`; la línea base no cambia. `status` lo explica: si el origen se vació a propósito, sus ficheros solo se envían a la papelera del servidor **desde la PWA**; el agente nunca lo hará por su cuenta (N14) |
   | `Ok` | Lo demás | Normal |

2. **Candidatos a borrado** (solo con `deleteMode: propagate` en la copia del Job): entradas del índice `Confirmed` de ese origen que **no** se vieron en un escaneo **completo** con sonda `Ok`, **y** cuyo `StatAsync` da «no existe» justo antes de enviar el lote (comprobación final, para no borrar algo que reapareció). No son candidatos:
   - las de un origen sin línea base (primer escaneo, índice reconstruido, `Changed`);
   - las que cuelgan de un directorio incompleto (§4.2);
   - las que ahora están excluidas por filtros, son enlaces o son demasiado grandes (se olvidan sin borrar);
   - las de un origen que ya no está en el Job o cuyo `ClientPath` cambió (la revisión nueva empieza sin línea base).
3. Con `deleteMode: keep`, el índice se mantiene igual pero no se envían borrados.
4. Tras el cierre del plan con `200` (borrados `accepted` y aplicados o retenidos por borrado masivo), las entradas pasan a `DeletionReported` y se eliminan del índice al completar la Ejecución: no se reenvían ([protocolo-backup.md §6](protocolo-backup.md#6-reglas-para-el-agente)). Si la Ejecución falla antes del cierre, siguen `Confirmed` y se vuelven a evaluar en la siguiente.
5. El umbral de **borrado masivo** lo aplica el servidor ([backup.md §2.6](backup.md#26-borrados-y-borrados-masivos)); el agente no lo duplica.

**Cómo se aplica** (`SafeSourceScanner`, `DeletionVerifier` y `SourcePlanner` en `Core.Backup`):

- La sonda se repite tras el escaneo. Si la raíz ya no es la misma (falta, es de red, cambió de identidad o la sonda falla), no se usa nada de ese escaneo: ni ficheros, ni borrados, ni olvidos, y la línea base no cambia.
- Una sonda que falla (error de E/S, permiso o *timeout*) deja `LastProbe = Error` con `client_unreadable` en la raíz; una raíz que ahora es un enlace, `Error` con `client_symlink_skipped`. Nunca es `Ok`.
- Con un escaneo incompleto no hay ningún candidato en ese origen, tampoco fuera del directorio que falló.
- En un sistema de ficheros que no distingue mayúsculas, un cambio solo de mayúsculas olvida la entrada antigua sin borrarla.
- Comprobación final: además de `StatAsync`, algún antecesor tiene que poder leerse y no contener el nombre que falta; la raíz se vuelve a sondear una vez por lote, después de las comprobaciones. Cualquier duda deja la entrada `Confirmed`.
- La aplicación del resultado (olvidos, renombrado o baja de orígenes, nota de `status` `source_suspicious_empty:{jobId}:{origen}`) la hace quien ejecuta el Job. Un origen conserva lo recordado por nombre, o con otro nombre si mantiene posición y carpeta.

Los renombrados no se detectan (E4): la ruta nueva va como fichero nuevo (normalmente `link`) y la antigua sigue el `DeleteMode`.

### 4.8 Plan, cierre y subidas

Sigue el [protocolo §4](protocolo-backup.md#4-endpoints) con [`DeviceCloud.Client`](cliente-dotnet.md):
- **Apertura**: `POST /api/backup/runs {jobId, trigger}` (`manual` si viene de `runRequested` o de `run-now`). Si responde `resumed: true`, el agente continúa por la fase del servidor (`GET /api/backup/runs/{id}`) y por su `LocalRun`; si su `LocalRun` no corresponde (otro `runId`), descarta el local y empieza el plan en esa Ejecución; si esa Ejecución ya tiene lotes aceptados, la cancela (`failed: false`) y abre otra, porque los totales del cierre no cuadrarían (decisión del agente, 0198).
- **Lotes**: de `min(limits.batchMaxEntries, 1000)` entradas y por debajo de `batchMaxBytes`; cada `batchId` (UUID v4) se **guarda antes** de enviarlo, y un reintento reenvía el mismo lote con el mismo `batchId` (E4 devuelve la respuesta guardada). `409 batch_id_reused` no debería ocurrir: si ocurre, el lote local se rehace con otro `batchId` y se registra un error del agente.
- **Plan demasiado grande**: si los candidatos más los borrados superan `limits.planMaxEntries`, el agente envía en esta Ejecución los primeros `planMaxEntries` ficheros en un orden estable (por origen y ruta) **sin borrados**, guarda **en `LocalPendingPlan` todo lo que queda** (ficheros con su hash y borrados), la completa y abre una Ejecución de continuación en cuanto termine (contando en el límite diario de 10). La continuación envía lo pendiente sin volver a escanear (si `LocalPendingPlan` se pierde, la siguiente Ejecución hace un escaneo completo). Si solo quedan borrados, se envían repartidos en lotes de la misma Ejecución, como cualquier plan; nunca hay una Ejecución vacía ni un bucle de continuaciones: una continuación que no avanza (0 entradas aceptadas) no abre otra **(decisión local, revisión del PR #14, N7)**.
- **Cierre**: `POST …/plan/close` con los totales enviados. Con `202` repite con espera de 1–5 s (`Retry-After` si lo hay). Con `409 plan_incomplete` reenvía los lotes que falten según `received`. Con `507 quota_exceeded`, la Ejecución ya está `failed`: anota `missingBytes` en `status` y no reintenta hasta la siguiente pauta.
- **Subidas**: las entradas `upload` (y las que lista `GET …/uploads` tras `convertedToUpload`) con como mucho `min(limits.maxConcurrentUploads, 4)` a la vez, trozos de `min(limits.maxPatchBytes, 32 MiB, límite de ancho de banda × 60 s)` (**propuesta local**; con un límite, un `PATCH` nunca tarda más de unos 60 s, por debajo del tiempo sin progreso del cliente, N14; como mínimo 256 KiB) y el límite de ancho de banda del Dispositivo (§6). El contenido se vuelve a leer del disco al subir: si cambió, el servidor responde `460`.
- **`460 hash_mismatch`**: recalcula el hash y llama a `replan`; con `skipped`/`file_changing`, la deja para la siguiente Ejecución.
- **Errores de subida**: `429` y `503` con `Retry-After`; `410 upload_gone` descarta; `404` del recurso caducado crea otro con el mismo `uploadId` desde 0; `409 upload_in_progress` reanuda en la `Location`; respuesta perdida del último `PATCH` → `GET /api/uploads/{uploadId}` y, si hace falta, `finalize`.
- **Fin**: `POST …/complete` con las incidencias `client_*` (como mucho 1000, las primeras por orden de aparición; el resto solo se cuentan en el log). Ante un fallo propio irrecuperable (p. ej. el estado local corrupto a mitad de una Ejecución), `cancel` con `failed: true`.
- **`abandoned` con `max_duration`**: no es un fallo; la siguiente Ejecución continúa (lo ya confirmado sale `unchanged`).
- **Ejecutor** (`RunExecutor`, decisiones del agente, 0199): una sola llamada planifica, sube, completa y encadena las continuaciones; volver a llamarla reanuda. Una Ejecución local en `Completing` repite `complete` sin abrir otra. Un corte de red o una respuesta reintentable se propaga y deja la Ejecución como está. Cada subida admite 3 intentos fallidos (resultado local `upload_failed`) y 5 `replan` (`skipped`); tras 3 rechazos reintentables seguidos sin ningún éxito deja de sacar subidas nuevas (las no probadas no gastan intento); un fichero que no se puede leer queda `client_error` con su incidencia `client_*`. Tras `abandoned` por `max_duration`, abre una Ejecución nueva en la misma llamada (una vez). La pausa no se aplica a las Ejecuciones manuales (N14).

### 4.9 Actualización del índice

Regla de E4: se actualiza **al recibir** el resultado de cada entrada, en la misma transacción local que guarda el resultado en `LocalRunEntry`:

| Resultado | Índice |
|---|---|
| `unchanged` (lote o `replan`) | `Confirmed` con el tamaño, `mtime`, hash e identidad enviados |
| `link` | `Pending` hasta que `complete` devuelve el informe: `Confirmed` solo si su ruta no aparece en `Issues`; con 1000 incidencias (informe quizá truncado), ninguna. Si el corte llega antes de guardarlo, la Ejecución se completa otra vez y el informe es el mismo. Las que el cierre convierte en `upload` (se listan siempre las subidas pendientes) siguen el caso de la subida (decisión del agente, 0198) |
| Subida `created`, `unchanged` o `superseded` | `Confirmed` |
| `upload`, `error` o `denied` del lote sobre una entrada `Confirmed` | `Pending`, en la misma transacción que guarda el resultado (decisión del agente, 0198) |
| `error` por entrada, `denied`, `not_uploaded`, `skipped` (resto de casos) | Sin cambios (sigue siendo candidato la próxima vez) |
| Borrado `accepted` | `DeletionReported` tras el cierre (§4.7) |
| Borrado `ignored_conflicts_with_file` | La entrada se olvida (§4.5) |

### 4.10 Incidencias del cliente (`client_*`)

Códigos que el agente envía en `clientIssues` (gravedad la que fija el servidor; todos sin `ClientPath`, con el nombre del origen y la ruta relativa cuando aplica). Los marcados como nuevos se añaden a `ClientIssueCodes` en `Shared/DeviceCloud.Contracts` (aditivo, [protocolo-backup.md §8.4](protocolo-backup.md#84-incidencias-del-cliente)):

| Código | Cuándo | Nuevo en E6 |
|---|---|---|
| `client_source_not_found` | Origen inexistente o extraíble no montado | No (E5) |
| `client_source_unsupported` | Origen en una unidad de red | Sí |
| `client_source_changed` | La raíz del origen ya no es la de la línea base | Sí |
| `client_source_suspicious_empty` | Origen vacío de forma sospechosa | Sí |
| `client_unreadable` | Fichero o directorio sin permiso o con error de E/S | No (E4) |
| `client_file_locked` | Fichero bloqueado por otro proceso | Sí |
| `client_file_changing` | Fichero que cambia mientras se calcula su hash | Sí |
| `client_symlink_skipped` | Enlace simbólico, *junction* o punto de montaje dentro del origen | No (E4) |
| `client_cloud_placeholder_skipped` | Marcador de un proveedor en la nube | Sí |
| `client_invalid_name` | Nombre no representable | Sí |
| `client_path_too_long` | Ruta relativa por encima de los límites del protocolo | Sí |
| `client_too_large` | Fichero por encima de `maxFileBytes` | No (E4) |
| `client_name_conflict` | Otro fichero del origen con el mismo nombre para el servidor (mayúsculas o NFC) es el que se copia | Sí |

### 4.11 `FileSystemWatcher` como acelerador

ADR-0031 (como ADR-0011): el escaneo es la fuente de verdad y el `FileSystemWatcher` solo acelera **(mecanismo: decisión local)**:
- Mientras el proceso en segundo plano está en marcha, observa cada origen activo y anota los **directorios sucios** (donde hubo cambios).
- La siguiente Ejecución de ese Job, si el observador estuvo vivo sin desbordarse desde el último **escaneo completo** del origen y ese escaneo tiene menos de `FullScanMaxAge` (24 h, **propuesta local**), solo vuelve a listar los directorios sucios y da por vistos los demás ficheros del índice. En otro caso (arranque, desbordamiento, error del observador, inotify agotado, más de 24 h), escaneo completo.
- Un escaneo parcial **nunca** fija la línea base ni produce borrados fuera de los directorios sucios listados enteros.
- El observador no dispara Ejecuciones: la pauta manda.

Implementado (0202; las cifras y salvaguardas son **decisión del agente**):
- El observador está vivo **antes** del escaneo que lo respalda; un directorio sucio solo se da por atendido cuando la Ejecución que lo usó guarda su plan. Todo vive en memoria.
- Un parcial lista enteras las carpetas nuevas o movidas, y revisa además las carpetas de las entradas sin `Confirmed`, de los candidatos y borrados de planes anteriores que aún no constan en el índice y de las incidencias.
- Escaneo completo también si cambian filtros, límites, `ClientPath`, destino, nombre del origen, `DeleteMode` o la identidad o el dispositivo de la raíz; en la reconciliación; si el reloj retrocede; sin `VolumeId` (sin línea base); en volúmenes de red, `fuse` (salvo `fuseblk`), `9p`, `virtiofs`, `drvfs` y `vboxsf`; y en orígenes que son un solo fichero.
- Más de 1000 directorios sucios (`MaxDirtyDirectories`): completo. El adaptador declara desbordamiento a partir de 4096 entre dos lecturas.
- Si el observador falla se descarta y se hace completo; se recrea al momento si había servido y, si no, con espera de 1 min que se duplica hasta 1 h.
- Un segundo observador sobre la carpeta madre detecta que la raíz se renombró, borró o sustituyó.
- Sin aviso hasta el siguiente completo (como mucho 24 h): desmontar y volver a montar el mismo volumen, y escrituras por enlaces duros desde fuera del origen o por `mmap`.

### 4.12 Reconciliación del índice con el servidor

Decisión del usuario U4 (2026-11-09, revisión del PR #14, B2): el índice puede desviarse del servidor (un fichero enviado a la papelera desde la PWA sigue `Confirmed` en el agente y nunca se volvería a subir; un destino nuevo no tiene nada). Por eso, además del prefiltro, el agente hace una **Ejecución de reconciliación** (`LocalRun.Kind = FullVerify`) de un origen:
- **cada `FullVerifyInterval` (7 días, decisión del usuario)** desde su última reconciliación (`SourceState.LastFullVerifyAt`);
- **siempre que cambie el `deviceRootNodeId` del Job o el nombre del origen** en la copia de los Jobs (`SourceState.DeviceRootNodeId`, `SourceName` frente a la misma posición y el mismo `ClientPath`; `FullVerifyRequired`). Un cambio de `ClientPath` es otro origen: empieza sin línea base (§4.7).

En la reconciliación, el agente envía el **plan completo** del origen: cada fichero del escaneo, con el tamaño y el `mtime` del escaneo y el **hash del índice** si el prefiltro dice que no cambió (sin releer el fichero), o el recalculado si cambió. El servidor responde por entrada como siempre: `unchanged` para lo que tiene, `link` para lo que el usuario ya tiene en otra ruta (sin transferir: es el caso normal cuando cambia el destino) y `upload` para lo que falta; las subidas releen el fichero (y un hash del índice desfasado acaba en `460` y `replan`). Los borrados siguen las reglas de §4.7. Un plan completo mayor que `planMaxEntries` sigue la regla de continuación de §4.8. Al cerrar con `200`, `LastFullVerifyAt = ahora` y `FullVerifyRequired = false` en cada origen leído (`LastProbe` `Ok` o `Changed`), aunque alguna carpeta suya no se haya podido leer: sus entradas no se envían ni se borran (§4.7) y van en la siguiente reconciliación. Una `LastFullVerifyAt` por delante del reloj más de 5 min cuenta como vencida. Un cambio de nombre del origen mueve sus entradas del índice al nombre nuevo antes de enviar **(decisión local)**.

## 5. Pauta y condiciones

- **Consulta de Jobs**: al arrancar, cada `JobsPollInterval` (5 min, **propuesta local**; en Android es la periodicidad de WorkManager) y al terminar cada Ejecución, con `If-None-Match`. La copia se guarda en `JobCopy`; sin red, el agente sigue con la última copia. Una respuesta ininteligible (por ejemplo un proxy que responde `200` con HTML) cuenta como falta de red. El bucle de la pauta no termina por un fallo inesperado: lo registra (solo su tipo) y reintenta con espera exponencial desde `TickInterval` (30 s) hasta `JobsPollInterval` **(propuesta local)**.
- **Pauta `interval`**: la siguiente Ejecución vence `intervalMinutes` después del **inicio** de la última Ejecución terminada del Job (o del alta del Job en el agente). Los vencimientos se calculan con el **reloj de pared** (o `CLOCK_BOOTTIME` en Linux, que cuenta el tiempo de suspensión), nunca con el monotónico, que se para mientras el equipo está suspendido. El monotónico solo sirve para **detectar** saltos del reloj de pared, descontando el tiempo suspendido (revisión del PR #14, N8) **(decisión local)**.
- **Pauta `cron`**: cron simple de 5 campos evaluado en la zona `timeZone` del Job (IANA; .NET la resuelve en Windows con ICU). Un disparo perdido (equipo apagado, sesión cerrada) se recupera **una sola vez** al volver, no uno por cada disparo perdido **(decisión local)**.
- **Reanudación**: una Ejecución local sin terminar vence ya para continuarse (no se abre otra), con su `trigger` original, las condiciones si era `scheduled`, la espera tras un aplazamiento y sin quitar el turno a otros Jobs; si el Job está deshabilitado o ya no está en la copia no se reanuda, la Ejecución local queda como está (se continúa al habilitarlo) y un `runRequested` pendiente espera a su propia Ejecución **(decisión del agente, 0200)**.
- **`runRequested`**: abre una Ejecución `manual` en cuanto la ve, salvo que ya haya una del mismo Job en curso (el servidor limpia la marca al abrirla, backup.md §6.3). Como `run-now`, es una orden explícita del usuario: **salta las condiciones** de «solo Wi-Fi» y «solo cargando» **(decisión del agente, revisión del PR #14, N14)**. La PWA lo dice junto al botón «Ejecutar ahora».
- **Reconciliación**: además vence una Ejecución de reconciliación de un origen cada 7 días o cuando cambian su destino o su nombre (§4.12); sigue las condiciones como cualquier Ejecución de la pauta.
- **Condiciones** (decisión del usuario): «solo Wi-Fi» = conexión **no medida** (Ethernet o Wi-Fi no medida); «solo cargando» = **enchufado** a la corriente. Si el sistema no da el dato (`Unknown`), la condición se considera **cumplida**. Se comprueban antes de abrir la Ejecución y cada `ConditionRecheckInterval` (60 s, **propuesta local**) durante las subidas: si dejan de cumplirse, el agente **pausa** las transferencias (no cancela la Ejecución) y continúa al volver a cumplirse. Si la pausa supera el `runInactivityMinutes` del servidor, la Ejecución acaba `abandoned` y la siguiente continúa.
- Un Job desactivado, borrado o con `job_disabled`/`job_target_unavailable`/`job_not_authorized` no se ejecuta; se vuelve a mirar en la siguiente consulta.

## 6. Recursos: prioridad y ancho de banda

- **Baja prioridad siempre** (decisión del usuario): el proceso en segundo plano entra en modo de baja prioridad de CPU y E/S al arrancar (§2.4). El CLI no, salvo cuando ejecuta una orden en primer plano (§8.2), que también entra.
- **Límite de subida por Dispositivo** (decisión del usuario): opcional, lo fija el propietario en la PWA ([backup.md §15.1](backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda)) y llega en la respuesta de Jobs. El agente lo aplica con un limitador de cubo de fichas compartido por todas las subidas tus (bytes del cuerpo de los `PATCH`) con ráfaga de 1 s **(decisión local)**. Las descargas de la restauración no se limitan. El límite **lo aplica solo el agente**, para no saturar la conexión de casa; el servidor no limita el ancho de banda **(decisión del agente, no del usuario; revisión del PR #14, D4)**.
- **Límites del servidor**: el canal HTTP lleva un presupuesto propio por debajo de los límites que publica `GET /api/backup/protocol` (§13).

## 7. Credencial y sesión

### 7.1 Vinculación

`devicecloud-agent link <url> [<código>] [--name <nombre>] [--alt-url <url>…] [--ca-cert <fichero>]`:
0. Si se omite el código, lo pide por la **entrada estándar** sin eco, para que no quede en la línea de órdenes del proceso (`/proc/<pid>/cmdline`, lista de procesos) ni en el historial de la consola (revisión del PR #14, N11). Es la forma recomendada en la ayuda y en la PWA; el instalador de Windows lo pasa por la entrada estándar.
1. Valida la URL: solo `https` (salvo `http` a la dirección de *loopback*, para pruebas) **(decisión local)**; sin credenciales ni fragmento en la URL.
2. `POST /connect/token` con el grant de vinculación (`urn:devicecloud:params:oauth:grant-type:device_link_code`, `client_id=devicecloud-agent`, `link_code`, `device_name` = `--name` o el nombre del equipo, `platform` = `windows` o `linux`) ([identity.md §6.6](identity.md#66-vinculación-de-dispositivos)).
3. Guarda la credencial (§7.4) **antes** de cualquier otra cosa; después `deviceId` y las URL en `AgentConfig`.
4. Lee `GET /api/backup/protocol` y los Jobs; `status` muestra el Dispositivo y sus Jobs.
- `400 invalid_grant`: código inválido, caducado o usado (o, en una revinculación, Dispositivo que ya no está en `relink_required`). El agente no distingue y lo dice así.
- **Respuesta perdida** (corte tras canjear): el código ya está usado y el Dispositivo queda `active` con una credencial que nadie tiene. El agente lo detecta (timeout o error de red tras enviar) y explica en `status` y en la salida: «Si el equipo aparece en la PWA, pulsa "Este equipo no llegó a conectarse" y revincúlalo con un código nuevo» (Q69, issue 0135).
- **Revinculación** (Q34): el mismo comando con un código de revinculación; el servidor fija el `Device` y se conservan `deviceId`, `DeviceRoot`, Jobs e historial. El estado local se conserva si el `deviceId` devuelto es el mismo; si es otro (código normal en un equipo que ya estaba vinculado), el agente avisa, borra el índice y empieza sin línea base **(decisión local)**.
- `--ca-cert`: certificado de una CA propia (perfil LAN de ADR-0018, p. ej. mkcert) que se añade como raíz de confianza **solo** para estas URL; se copia como `ca.pem` junto a la credencial, con permisos privados, y su huella SHA-256 se guarda **en la credencial** (§7.4): así sobrevive a una reconstrucción de `state.db` y un `ca.pem` cambiado por otro no se acepta (N11). No hay opción para desactivar la validación TLS **(decisión local)**.

### 7.2 Refresco rotatorio, gracia y persistencia atómica

La credencial es el refresh token rotatorio de la Sesión `Device` ([identity.md §6.5](identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización)); el access token (15 min) solo vive en memoria. Reglas:
- **Un solo refrescador**: solo el propietario del estado refresca (§8.2); dentro del proceso, un `SemaphoreSlim` serializa los refrescos.
- **Persistir antes de usar**: al recibir R2, se guarda con `ICredentialStore.SaveAsync` (temporal + `fsync` + renombrado atómico) **antes** de usar el access token nuevo o de soltar el semáforo. Si el guardado falla (disco lleno, permisos), el agente **conserva R2 en memoria** (es la única copia válida: R1 ya está canjeado), **no hace ninguna otra petición** al servidor y **reintenta el guardado** con espera exponencial (1 s, 2 s… hasta 5 min, **propuesta local**), con un `StatusNote` de error; al conseguirlo, sigue. Si el proceso muere antes, se pierde R2 y se aplica la regla del corte de luz (más abajo) (revisión del PR #14, N4).
- **Conectividad antes de refrescar** (N5): antes de presentar un refresh, el agente comprueba que el servidor responde con una petición barata y sin efectos (`GET /.well-known/openid-configuration`, sin credencial). Si no responde, no gasta el refresh: espera con *backoff*.
- **Fallo de conexión frente a timeout** (N5): si la petición de refresco **no llegó a salir** (conexión rechazada, DNS, TLS fallido antes de enviar el cuerpo), no consume la gracia ni cuenta como intento: se reintenta con el mismo R1 cuando vuelva la conexión, sin límite de tiempo. Solo un **timeout después de enviar** la petición abre la ventana de gracia.
- **Timeout y gracia** (regla de identity.md §6.5): cada petición de refresco tiene `TokenRequestTimeout` (4 s, **propuesta local**, menor que la gracia de 10 s de `DeviceRefreshReuseLeeway`). Si se cancela por timeout después de enviarla, **se descarta** cualquier respuesta tardía (el `HttpClient` se cancela y su respuesta no se lee) y se reintenta **con el mismo R1** mientras quede gracia desde el primer envío (como mucho 2 reintentos dentro de 9 s, **propuesta local**). Nunca se usa un refresh de una respuesta tardía.
- **Sin gracia**: si los reintentos agotan la gracia, el agente espera con *backoff* y lo intenta más tarde con R1. Si el primer intento llegó al servidor y rotó, ese canje tardío se considera reutilización: `invalid_grant` y el Dispositivo pasa a `relink_required` (aceptado: es el mismo resultado que un corte entre recibir y guardar).
- **Corte de luz entre recibir y guardar R2**: al volver, el agente presenta R1. Dentro de la gracia (arranque muy rápido) el servidor lo trata como reintento; fuera, `invalid_grant` → `relink_required`. El agente lo muestra en `status` y en el log con el flujo de revinculación de Q34/Q69: «Revincula este equipo desde la PWA (Dispositivos → Revincular) y ejecuta `devicecloud-agent link <url> <código>`».
- **`invalid_grant` o `401` tras refrescar**: `credentialState = RelinkRequired` (o `Revoked` si el refresco responde que el Dispositivo está revocado: el servidor no lo distingue, así que el agente dice «revocado o pendiente de revincular»), se detienen todas las peticiones al servidor (también la consulta de versiones de §10, que necesita sesión), y se espera a una orden `link`. Sin bucles de reintento contra `/connect/token`.

### 7.3 Desvincular

`devicecloud-agent unlink [--revoke] [--local-only]` ([Q101](../research/05-preguntas-resueltas.md#q101), confirmada por el usuario el 2026-11-09):
- Sin opciones: `POST /api/devices/me/unlink {revoke: false}` con la Sesión `Device` ([identity.md §13](identity.md#13-ampliaciones-de-e6)): el Dispositivo pasa a `relink_required` (se conserva con su `DeviceRoot`, sus Jobs y su historial, y se puede revincular). Después borra la credencial y el estado local y desregistra el arranque automático si se pide con `--disable-startup`.
- `--revoke`: el Dispositivo queda revocado (no se puede revincular; un vínculo nuevo crea otro `Device`).
- `--local-only` (sin red, o si el servidor no responde): borra la credencial local y avisa de que en la PWA el Dispositivo seguirá activo hasta que se fuerce la revinculación o se revoque.
- Antes de desvincular, cancela la Ejecución en curso (`cancel` con `reason: "user_stopped"`).
- **Respuesta perdida** (N6): `unlink` no se reintenta a ciegas. Si se pierde la respuesta y el agente vuelve a llamar, un `401` (su Sesión ya está revocada) o un `409 device_not_active` significan que la primera llamada se aplicó: cuentan como **éxito** y se borra el estado local igual.

### 7.4 Almacén de secretos

`StoredCredential` = {`refreshToken`, `deviceId`, `serverUrls`, `caCertificateSha256?`, `machineId`, `issuedAt`, `formatVersion`}. **`machineId`** (`/etc/machine-id` o `MachineGuid`) se fija al vincular; si al cargarla no coincide con el de la máquina, el agente **se niega a usarla** (no hace ninguna petición) y pide revincular: así una carpeta de perfil copiada a otro equipo, o restaurada desde una copia, no comparte credencial con el original (revisión del PR #14, N3). Windows: blob DPAPI de usuario con entropía adicional fija del producto (impide que otro programa del mismo usuario lo descifre «por casualidad», no a un atacante con su sesión; documentado). Linux: JSON en claro protegido por permisos 0600 y carpeta 0700 (sin llavero del sistema en el MVP, decisión del usuario). Nunca se escribe en el log, en `state.db`, en la salida del CLI ni en mensajes de error; el canal HTTP redacta `refresh_token`, `access_token`, `link_code` y `Authorization` de cualquier traza (§14).

## 8. CLI

### 8.1 Órdenes

| Orden | Qué hace | Necesita servidor |
|---|---|---|
| `devicecloud-agent link <url> [<código>] [--name] [--alt-url…] [--ca-cert]` | Vincula o revincula (§7.1); sin código, lo pide por la entrada estándar | Sí |
| `devicecloud-agent status [--json]` | Dispositivo y servidor, estado de la credencial, proceso en segundo plano en marcha o no, Jobs con su pauta, próxima Ejecución, última Ejecución y su resultado, orígenes (existen, no admitidos, cambiados, sospechosos; para `SuspiciousEmpty`, la explicación de §4.7), próxima reconciliación, avisos (`StatusNote`: actualización, `426`, `relink_required`, desfase de reloj, permisos), ruta del log | No (lee el estado local; con `--refresh` pide al propietario que consulte el servidor) |
| `devicecloud-agent unlink [--revoke] [--local-only] [--disable-startup]` | §7.3 | Sí (salvo `--local-only`) |
| `devicecloud-agent run-now [<nombre del Job>] [--wait]` | Abre ya una Ejecución `manual` de un Job (o de todos), sin esperar a la pauta ni a las condiciones de red y energía (es una orden explícita del usuario) **(decisión local)**; con `--wait`, muestra el progreso hasta el final y las incidencias de la Ejecución (las 10 primeras). Una Ejecución completada con incidencias sale con `0`, como en el servidor **(decisión local)** | Sí |
| `devicecloud-agent restore …` | §9 | Sí |
| `devicecloud-agent run --background` | Proceso en segundo plano (lo usan la tarea programada y la unidad de systemd) | Sí |
| `devicecloud-agent stop` | Pide al proceso en segundo plano que se detenga en un punto seguro y espera a que termine; si no hay ninguno, no hace nada. Si no se detiene a tiempo, retira la orden y sale con `3` (lo usa el instalador, §11.1) | No |
| `devicecloud-agent startup enable\|disable` | Registra o quita el arranque automático (lo usa el instalador) | No |
| `devicecloud-agent version` | Versión, plataforma y **clave pública de minisign** con la que se firman los paquetes (§10), para compararla con la de la PWA y la documentación | No |

Sin `--password`, sin opciones que lean secretos de variables de entorno. El código de vinculación se puede pasar en la línea de órdenes (de un solo uso y 10 min), pero lo recomendado es omitirlo y escribirlo cuando lo pida (§7.1) **(decisión local)**.

Las órdenes se definen con **`System.CommandLine`** (decisión del usuario, Q94, §2.5) en la raíz de composición: un `RootCommand` con un `Command` por orden, opciones y argumentos tipados y validación de combinaciones incompatibles. Las acciones solo construyen la orden local y la entregan a los casos de uso de `Core` (cola o primer plano, §8.2); los códigos de salida de §8.3 los fija el CLI, no la biblioteca (un error de análisis sale con `1`) **(decisión local)**.

### 8.2 Coordinación sin puerto: bloqueo de instancia y cola de órdenes

No hay puerto ni *socket* local (ADR-0031) **(mecanismo: decisión local)**:
- **Bloqueo de instancia** (`agent.lock`, junto a la credencial, §3.1): como mucho un propietario del estado por credencial. Si `run --background` encuentra el bloqueo ocupado (otra sesión de Windows del mismo usuario, la unidad de systemd y una ejecución a mano, o un CLI que ejecuta una orden en primer plano), **no sale: espera**, sin tocar nada, y vuelve a intentarlo cada `InstanceLockPollInterval` (30 s, **propuesta local**); así, cuando el CLI termina o la otra sesión se cierra, el agente toma el relevo sin que nadie lo relance (revisión del PR #14, N2). Un **CLI** que encuentra el bloqueo ocupado y no puede encolar su orden sale con «ya hay un agente en marcha» y código 3.
- **Órdenes**: el CLI escribe una fila en `LocalCommand` y **toca** el fichero `commands.signal`; el propietario lo observa (y además consulta la tabla cada 5 s, **propuesta local**) y ejecuta la orden. El CLI muestra `Progress` leyendo la tabla y termina con su `Result`. `Ctrl+C` en el CLI pasa la orden a `Cancelled` y el propietario la para en un punto seguro.
- **Sin proceso en segundo plano**: el CLI intenta tomar el bloqueo. Si lo consigue, ejecuta la orden **él mismo en primer plano** (con la misma lógica y el mismo estado) y suelta el bloqueo al terminar. Así `link`, `restore` o `run-now --wait` funcionan aunque el agente no esté arrancado.
- Solo el propietario usa la credencial: nunca hay dos procesos refrescando el mismo refresh token (lo que el servidor vería como reutilización).

Notas de estado del proceso en segundo plano (clave; las lee `status`): `relinkRequired`, `protocolUnsupported` (el problema del `426`, con `minimum` y `current`; lo escribe el servidor: quien lo muestre lee solo esos dos números), `updateAvailable` (`version`, `current`, `loggedOn`: fecha UTC de la última línea de log), `runRejected:{jobId}` (`jobId`, `job`, `code`), `unreadableSchedule:{jobId}` (`jobId`, `job`) y `caCertificate` (sin datos: `ca.pem` falta o no es el fijado; se retira al arreglarlo). El resultado de una orden `RunNow` es `{"code","runs":[{"jobId","status","code"}]}` (el `code` de la orden solo si hay un único Job y se rechaza) o, si no se llega a lanzar, `{"code"}` (`job_not_found`, `job_disabled`). Solo la satisface una Ejecución empezada después de pedirla; sin conexión espera en `Queued`, y cancelarla cierra como cancelada la Ejecución que abrió.

### 8.3 Códigos de salida

`0` correcto; `1` error de uso; `2` error del servidor o de red (con el `code` del Problem Details); `3` otra instancia en marcha; `4` el Dispositivo necesita revincularse o está revocado; `5` protocolo no admitido (`426`): actualizar el agente; `6` restauración con elementos fallidos u omitidos por error; `130` cancelado con `Ctrl+C` **(decisión local)**.

**Implementación de `unlink` (0220).** El proceso en segundo plano se detiene (igual que `stop`) antes de usar la credencial, y solo si el servidor es alcanzable; así nunca refrescan dos procesos. Las Ejecuciones abiertas se cancelan en el servidor con `reason: "user_stopped"`. Antes de pedir la desvinculación se escribe `unlink.pending` en la carpeta de configuración: con esa marca, una sesión rechazada al repetir la orden significa que el servidor ya lo hizo; sin ella, que el Dispositivo está revocado o por volver a vincular (código 4, se propone `--local-only`). Del estado local se borran solo los ficheros conocidos del agente (`state.db` y sus auxiliares y copias `.corrupt-*`, `commands.signal`, `restore-*.jsonl`, `logs/agent-AAAAMMDD[.N].log`, la credencial, `ca.pem`, `agent.lock`), uno a uno y sin entrar en un `logs/` que sea un enlace; las carpetas solo se quitan si quedan vacías.

**Implementación del CLI (0203).** El código de vinculación solo vive en la memoria del CLI: él mismo lo canjea, con o sin proceso en segundo plano. Con el proceso en marcha encola una orden `Link` sin argumentos, que el proceso confirma, y otra al terminar para que reconecte con la credencial nueva; al cambiar de Dispositivo se descarta el estado local anterior (`IAgentStateStore.ForgetDeviceAsync`). `run-now` sin proceso en segundo plano lo ejecuta en el propio proceso y solo atiende lo pedido (`SchedulerOptions.RequestedOnly`). `status` comprueba la conexión abriendo un socket TCP, sin usar la credencial; con `--refresh` y el proceso en marcha encola una orden `Refresh`, que hace pedir los Jobs ya, y espera el resultado un tiempo acotado. `run-now` en primer plano sale con 2 si no puede conectar al empezar, sin encolar nada. Si el agente que ejecuta la copia se detiene antes de que termine (`stop` o un fallo), en primer plano la orden queda `Cancelled` (el siguiente proceso cierra la Ejecución que dejó abierta); con `--wait` y el proceso en segundo plano, la orden queda pendiente para su siguiente arranque. En los dos casos sale con 2.

**Precisiones del CLI y del segundo plano (revisión final de E6).** El proceso en segundo plano que no puede arrancar o seguir sale con un código distinto de 0 y escribe el motivo en el log, para que systemd lo relance dentro del límite de la unidad. Una orden que espera en primer plano no releva a un agente detenido con `stop` (sale con 2) ni a uno detenido por `unlink` o sin credencial (sale con 4); solo releva a un proceso que muere. Con la credencial dañada las órdenes salen con 4 y proponen `unlink --local-only`. Ninguna excepción muestra la traza. `run-now` admite el nombre o el identificador del Job y, si el servidor ya ha respondido que el equipo no tiene ningún Job, termina con `job_not_found` y sale con 2. Una restauración rechazada con `401` sale con 4 y con `426`, con 5. Volver a vincular borra `unlink.pending`, y vincular como otro Dispositivo cancela las órdenes `RunNow` y `Restore` pendientes. El resultado de `RunNow` añade `localRunId` a cada elemento de `runs`.

## 9. Restauración

Decisión del usuario (ADR-0032): **por CLI**, **solo desde los `DeviceRoot` de ese Dispositivo**, de **cualquier Versión**; **no sobrescribe por defecto**; `--overwrite` mueve el fichero reemplazado a la papelera del sistema si es posible; lo restaurado no cuenta como cambio si el hash coincide.

```
devicecloud-agent restore <ruta> [--root <nombre>] [--version <id>] [--at <fecha>] [--include-trash]
                          [--to <carpeta> | --in-place] [--overwrite] [--dry-run] [--list]
```

- `--include-trash` (decisión del usuario U2, 2026-11-09, revisión del PR #14): lista y descarga, **en solo lectura**, también lo que está en la papelera dentro de los `DeviceRoot` del Dispositivo (marcado como «en la papelera» en `--list`), sin sacarlo de ella en el servidor. Si en la misma ruta hay un Nodo activo y otro en la papelera, el de la papelera recibe ` (n)` al escribirse, como cualquier colisión.

- `<ruta>`: ruta en el servidor **relativa al `DeviceRoot`** (`Documentos/2025/informe.pdf`, `Documentos`), con `/`. `--root` elige el `DeviceRoot` por nombre o Espacio si el Dispositivo tiene más de uno (un Job en un Espacio compartido); si hay varios y no se indica, error de uso con la lista. Sin `--root` no se cuentan los `DeviceRoot` vacíos (todo Dispositivo tiene uno en el Espacio personal aunque nunca haya copiado en él).
- `--list`: lista el contenido (o las Versiones de un fichero) sin restaurar nada.
- `--version <id>`: una Versión concreta de un `File` (las de `--list`). `--at <fecha>`: para cada `File`, la Versión que era la actual en esa fecha ([backup.md §15.4](backup.md#154-restauración-desde-el-agente)). Por defecto, la Versión actual.
- **Destino**: `--to <carpeta>`; si no se indica, una carpeta **nueva** `DeviceCloud-Restore-<aaaammdd-hhmmss>` en la carpeta actual. `--in-place` restaura en la ruta local del origen del que salió (mapeo `<Origen>/<ruta>` → `ClientPath` del origen en la copia actual del Job; si el origen ya no existe en ningún Job, error). Una restauración `--in-place` **se serializa** con las Ejecuciones del mismo Job: no empieza mientras haya una en curso, y la pauta no abre otra del Job hasta que termine (N10).
- **Destino escribible por otros**: el agente rechaza una carpeta destino (o una carpeta ya existente de la ruta) que otros usuarios puedan escribir (Linux: modo o ACL con escritura para grupo u otros sin el bit *sticky* del propietario; Windows: ACL con escritura para `Everyone`, `Users` o `Authenticated Users`), porque otro usuario podría cambiar sus carpetas por enlaces entre medias (N9). En Linux, por decisión del usuario (2026-12-23), la escritura del grupo **se admite si es el grupo privado del usuario**: es su grupo primario, ningún otro usuario de `/etc/passwd` lo tiene como primario y `/etc/group` no lista a nadie más; si el usuario o el grupo no están en esos ficheros (LDAP u otro NSS), o la carpeta tiene una ACL extendida (`system.posix_acl_access`, donde el bit de grupo es la máscara) que concede escritura, se rechaza.
- **Lo que ya existe**: sin `--overwrite`, se **salta** (anotado `exists`), salvo que tenga ya el mismo hash, que cuenta como restaurado. Con `--overwrite`, el fichero existente va a la **papelera del sistema** (`ITrashBin`); si no hay papelera disponible (unidad sin papelera, otro sistema de ficheros), se renombra a `<nombre>.dc-replaced-<aaaammdd-hhmmss>` junto al original y se anota: nunca se pierde el fichero reemplazado **(decisión local)**.
- `--dry-run`: muestra lo que haría (restaurados, saltados, sobrescritos) sin escribir.

**Escritura segura** (decisión local, amenazas de §14):
1. Cada segmento del nombre del servidor se **sanea** para el sistema local con las reglas del ZIP de E5 ([storage.md §12.5](storage.md#125-descarga-de-carpetas-en-zip)): en Windows se sustituyen por `_` `\ / : * ? " < > |` y los de control, se quitan puntos y espacios finales y se antepone `_` a los nombres reservados (`CON`, `NUL`, `COM1`…); en Linux solo `/` y NUL (que el servidor ya prohíbe). `.` y `..` nunca son nombres válidos. Dos nombres que colisionan tras sanear reciben ` (n)`. Todo cambio de nombre se anota.
2. La ruta final se calcula con `Path.GetFullPath` y se comprueba que **empieza por la carpeta destino** seguida de un separador; si no, el elemento se rechaza (`path_outside_destination`) y se audita en el log como posible ataque.
3. Ninguna carpeta entre la carpeta destino y el fichero puede ser un enlace simbólico, *junction* o punto de montaje, y la comprobación **no tiene ventana de carrera** (revisión del PR #14, N9): la ruta se recorre con **manejadores de carpeta** abiertos desde la carpeta destino, sin seguir enlaces (`openat` con `O_NOFOLLOW | O_DIRECTORY` en Linux; manejadores con `FILE_FLAG_OPEN_REPARSE_POINT` en Windows, que se comprueban y se **mantienen abiertos** mientras se escribe debajo), y las carpetas que faltan se crean relativas a esos manejadores. Si un nivel es un enlace, el elemento se rechaza (`reparse_point_in_path`).
4. El contenido se descarga a un **temporal en la misma carpeta**, creado con `O_CREAT | O_EXCL | O_NOFOLLOW` (o su equivalente) con el nombre `.dc-restore-<aleatorio>.tmp`, que el escaneo excluye (§4.2). Se verifica que su SHA-256 es el de la Versión (si no, se reintenta una vez y después `hash_mismatch`), se fija su `mtime` a la `SourceMTime` de la Versión ([Q102](../research/05-preguntas-resueltas.md#q102), confirmada) y se mueve al nombre final de forma atómica dentro del mismo manejador de carpeta (`CommitTempAsync`; siempre sin reemplazar: el existente se ha apartado antes, a la papelera o renombrado, y vuelve a su nombre si el movimiento falla). Un corte deja como mucho el temporal, que se borra en la siguiente ejecución.
5. **Índice**: si la ruta restaurada está dentro de un origen de un Job, su `IndexEntry` queda `Confirmed` con el tamaño, el `mtime` y el hash de lo restaurado **siempre que el hash coincida con el de la Versión restaurada** (que ya está en el servidor), sea la actual o una anterior: así el siguiente backup no lo trata como cambio ni crea una Versión duplicada (revisión del PR #14, N12; [Q102](../research/05-preguntas-resueltas.md#q102)). Si se restauró en su sitio una Versión anterior, en el servidor la actual sigue siendo la más reciente y en el equipo queda la anterior hasta que el fichero cambie; la reconciliación de §4.12 lo vuelve a enviar como `link`, que no crea nada nuevo (misma Versión, mismo Blob y misma fecha).
- **Reanudable**: la orden guarda su plan en `RestoreItem`; si se interrumpe, `restore` con los mismos argumentos continúa (lo hecho se reconoce por el hash).
- **Límites**: como mucho 4 descargas a la vez y el límite de peticiones de restauración del servidor (§13); páginas de 1000 entradas.
- **Qué no se restaura**: nada fuera de los `DeviceRoot` del Dispositivo (`404`); lo que está en la papelera, solo con `--include-trash` ([Q103](../research/05-preguntas-resueltas.md#q103), resuelta). Los permisos y atributos extendidos no se guardaron, así que no se restauran.

**Implementación del CLI (0205).**

- El CLI encola siempre una orden `Restore` y la atiende el proceso en segundo plano (o el propio CLI en primer plano, si no lo hay o si termina): solo el dueño del bloqueo usa la credencial, también para `--list`. Las restauraciones van en serie. `--list` admite `--at` e `--include-trash`, y no `--to`, `--in-place`, `--overwrite`, `--dry-run` ni `--version`.
- `--at` sin hora es el último instante de ese día local; con hora exige `Z` o `±hh:mm`.
- **Turno**: una restauración `--in-place` espera a la Ejecución en curso de sus Jobs y retiene su turno hasta terminar; las demás no frenan las copias. `status` no la muestra.
- **Salida**: progreso «n de m» y, al final, los recuentos (restaurados, ya iguales, sobrescritos, renombrados, saltados y fallidos), que sobreviven a una reanudación. El resultado pasa por `restore-<id>.jsonl` en la carpeta de estado, privado; el CLI lo borra al leerlo y los de más de un día se borran solos.
- **Códigos de salida**: `6` si hay elementos fallidos u omitidos por error; `1` para destino rechazado o `not_a_file`; `2` para `version_not_found` o lo que no se encuentra; `130` con `Ctrl+C`, que cancela la orden.
- **Motivos**, explicados en español: `exists` (ya existe), `reparse_point_in_path` (hay un enlace en la ruta), `path_outside_destination` (ruta fuera del destino), `hash_mismatch` (contenido distinto del esperado), `version_not_found` (no hay esa Versión), `not_a_file` (no es un fichero), `destination_writable_by_others` (otros usuarios pueden escribir en el destino; se sugiere una carpeta propia), `not_a_directory` (no es una carpeta), `access_denied` (acceso denegado), `disk_full` (disco lleno), `write_failed` (no se pudo escribir), `source_not_configured` (el origen no está en ningún Job).
- `--dry-run` no compara hashes: un fichero idéntico puede salir como «se sobrescribiría».
- **Huérfanas**: si muere el proceso que la pidió, una consulta (`--list`, `--dry-run`) se cancela y una restauración real se termina, con aviso en el log.

## 10. Actualización y compatibilidad

Decisión del usuario: como el APK de ADR-0010; el servidor sirve los instaladores de la versión compatible y el agente avisa; no hay autoactualización.
- El agente envía su versión en cada petición del protocolo con la cabecera `DeviceCloud-Agent: devicecloud-agent-pc/<versión> (<windows|linux>; <x64|arm64>)` ([protocolo-backup.md §8.2](protocolo-backup.md#82-versión-del-agente)).
- Al arrancar y cada `UpdateCheckInterval` (24 h, **propuesta local**) consulta `GET /api/agent-releases` ([backup.md §15.3](backup.md#153-catálogo-de-versiones-y-paquetes-del-agente)). Si la versión publicada para su plataforma es mayor que la suya (SemVer), deja un `StatusNote` «Hay una versión nueva (x.y.z): descárgala desde la PWA (Dispositivos → Instalar el agente)» y lo escribe en el log una vez al día. La PWA lo muestra con los datos que guarda el servidor (`updateAvailable`).
- **`426 protocol_unsupported`** en cualquier petición: el agente **deja de sincronizar** (no abre Ejecuciones ni sube), deja un `StatusNote` de error con `minimum`/`current` y sigue consultando solo el catálogo de versiones (que no exige la cabecera de protocolo) para poder decir qué versión instalar. Código de salida 5 en el CLI.
- **Recuperación** (**decisión del agente**): con el protocolo rechazado, cuando una consulta posterior del catálogo (pasado al menos un `UpdateCheckInterval`) admite la versión de protocolo del agente (`minimum` ≤ la suya ≤ `current`), vuelve a conectar y la nota se retira al recibir los Jobs. Si el catálogo no dice el protocolo (no hay manifiesto), prueba a conectar una vez por intervalo. Volver a vincular el dispositivo también termina la espera. Las órdenes del CLI quedan en cola mientras tanto.
- El contenido del catálogo no se copia al log ni a las notas si no es una versión SemVer bien formada (64 caracteres como mucho) o un número; solo se avisa de una versión que tenga paquete para su plataforma y arquitectura.
- El agente **no descarga ni ejecuta** instaladores.
- **Firma con minisign** (decisión del usuario U3, 2026-11-09, revisión del PR #14; resuelve [Q98](../research/05-preguntas-resueltas.md#q98)): cada paquete (MSI, `.deb`, `tar.gz`) se publica con su firma `.minisig`. La clave privada la custodia el usuario fuera del repositorio. La pública:
  - se muestra en la página de instalación de la PWA y en la documentación del despliegue;
  - queda fija en el `install.sh`, que la usa para verificar con `minisign` el `tar.gz` de una actualización (`install.sh --upgrade <fichero>`) antes de extraerlo;
  - y en el agente, que la muestra con `devicecloud-agent version`. El agente no verifica firmas él mismo: .NET no trae Ed25519 y haría falta una dependencia criptográfica nueva **(decisión del agente)**.
- Las instrucciones piden **verificar la firma antes de extraer o ejecutar** el paquete (`minisign -Vm <paquete> -P <clave>`). El SHA-256 del catálogo solo sirve para detectar **corrupción** en la descarga, no falsificación (revisión del PR #14, N1). Authenticode en el MSI es opcional (si el usuario aporta un certificado).

## 11. Instalación y arranque

### 11.1 Windows (MSI por usuario)

- **MSI por usuario sin administrador** (WiX, `Scope="perUser"`), versión de WiX fijada en `Directory.Packages.props` o en la herramienta local ([Q94](../research/05-preguntas-resueltas.md#q94), §2.5). Instala en `%LOCALAPPDATA%\Programs\DeviceCloud Agent\` y añade esa carpeta al `PATH` del usuario.
- Antes de ejecutarlo, el usuario verifica su firma con `minisign` (§10); Authenticode es opcional.
- Diálogo opcional «Conectar con el servidor» con URL y código: la propiedad del código se marca como oculta (`Hidden="yes"`, `MsiHiddenProperties`) para que **no aparezca en el log del instalador**; al final ejecuta `devicecloud-agent link` pasándole el código por la entrada estándar (no en la línea de órdenes) y, si falla, muestra el mensaje y termina la instalación igualmente (se puede vincular después).
- Acción final: `devicecloud-agent startup enable` (tarea programada oculta, §2.4) y arranque del proceso en segundo plano.
- **Actualizar**: instalar el MSI nuevo encima (*major upgrade*): para el proceso en segundo plano (orden de parada por la cola de órdenes y espera de hasta 30 s, **propuesta local**, a un punto seguro), sustituye los binarios y lo vuelve a arrancar. El estado y la credencial no se tocan. La versión anterior solo se retira cuando la nueva ya está instalada: con la retirada dentro de la transacción, un fallo en un equipo de usuario estándar devolvía los ficheros pero no el registro del producto, porque Windows Installer lo deshace sin sus privilegios, y el agente no se podía ni desinstalar ni actualizar **(decisión local)**.
- **Desinstalar**: para el proceso, quita la tarea y los binarios; **conserva** el estado y la credencial (por si se reinstala), salvo que se marque «Borrar también los datos del agente», que ejecuta antes `unlink` **(decisión local)**.

**Implementación (0207).** `installers/windows/` (`Package.wxs`, `actions.js`, `build-msi.ps1`, `README.md`).
- Las acciones personalizadas son JScript incrustado, sin DLL: llaman al propio `devicecloud-agent`. `link` recibe el código por su entrada estándar; el código no pasa por el registro, el entorno ni ficheros. Con `msiexec … LINKCODE=` sí está en la línea de `msiexec`, que es la que escribe el usuario.
- Antes de sustituir o quitar binarios se ejecuta `stop`; si el agente no se detiene, la operación se cancela sin cambios.
- Actualizar no vuelve a registrar el arranque (se respeta lo que el usuario tenga) y arranca el proceso solo si estaba en marcha.
- El proceso se arranca con `conhost.exe --headless`; queda pendiente confirmar en Windows que no muestra ventana antes de decidir si hace falta `devicecloud-agentw`.

### 11.2 Linux (`.deb` y `tar.gz`)

- **`.deb`** (`amd64`): binario autocontenido en `/opt/devicecloud-agent/`, enlace `/usr/bin/devicecloud-agent`, unidad de usuario en `/usr/lib/systemd/user/devicecloud-agent.service` (no se activa para nadie al instalar). Cada usuario la activa con `devicecloud-agent startup enable` (que hace `systemctl --user enable --now`) **(decisión local)**.
- **`tar.gz`** (`linux-x64`) con `install.sh` **sin root**: copia a `~/.local/share/devicecloud-agent/`, enlace en `~/.local/bin/`, unidad en `~/.config/systemd/user/`, `enable --now`; `--linger` ejecuta `loginctl enable-linger "$USER"` (si el sistema lo permite); `--server <url>` vincula y pide el código por la entrada estándar (no hay opción para pasarlo en la línea de órdenes, N11); `--upgrade <fichero.tar.gz>` verifica la firma `minisign` del paquete nuevo con la clave pública fija del script **antes de extraerlo** y, si no coincide o no está `minisign`, se niega; `--uninstall` lo quita (conserva los datos salvo `--purge`, que ejecuta antes `unlink`).
- Disposición del `tar.gz` instalado: cada versión va a `releases/<versión>-<sufijo>/` y el enlace `current` se cambia de una vez (un corte deja la versión anterior o la nueva, completas); se conserva la versión anterior. `--upgrade` verifica y extrae una copia propia del paquete, rechaza enlaces y rutas fuera de su carpeta, y rechaza una versión anterior salvo `--allow-downgrade`. Una construcción de pruebas (sin clave pública, sufijo `-test`) no actualiza.
- La primera instalación no se puede verificar con el propio script (está dentro del paquete): las instrucciones piden `minisign -Vm <paquete> -P <clave>` **antes de extraer** el `tar.gz` o de instalar el `.deb` (U3, N1).
- Sin systemd de usuario (otras *init*): el agente funciona con `devicecloud-agent run --background` a mano; no se automatiza en el MVP.
- `arm64` y `.rpm`: después del MVP.

## 12. Recuperación tras fallos

| Fallo | Qué pasa |
|---|---|
| Corte de luz o muerte del proceso a mitad del escaneo | No se envió nada: la Ejecución se repite desde el escaneo |
| … a mitad de los lotes | Al volver, `POST /api/backup/runs` devuelve la Ejecución activa (`resumed`); el agente reenvía sus lotes guardados con los mismos `batchId` (respuestas guardadas en el servidor) y sigue |
| … durante el cierre | Repite `plan/close` (idempotente en E4) |
| … durante una subida | `HEAD` del recurso tus guardado en `LocalRunEntry` y continúa desde `Upload-Offset`; si caducó, otro recurso con el mismo `uploadId` |
| … tras el último `PATCH` sin respuesta | `GET /api/uploads/{uploadId}` y `finalize` si hace falta |
| … tras `complete` sin respuesta | Repite `complete` (idempotente) |
| … entre recibir y guardar un refresh rotado | §7.2: gracia o `relink_required` |
| `state.db` corrupta o borrada | §3.3: base nueva, sin línea base, sin borrados; reenvío completo que el servidor resuelve con `unchanged` |
| La Ejecución del servidor se cerró mientras tanto (`409 run_not_active`, `410`, `abandoned`) | Se marca la `LocalRun` como terminada y la siguiente pauta abre otra |
| Revinculación tras `relink_required` | Las Ejecuciones abiertas con la credencial anterior las cierra el servidor (0122); el agente descarta su `LocalRun` y abre otra |
| Restauración interrumpida | Se reanuda con la misma orden (§9) |
| Credencial rechazada a mitad de una subida (`401` o `invalid_grant`: equipo revocado o refresh reutilizado fuera de la gracia) | No es un fallo del fichero: la pasada termina y las entradas quedan pendientes. El agente consulta los Jobs de inmediato, anota `relinkRequired` y deja de llamar (§7.2) |

## 13. Reloj, red y servidor

- **Reloj desajustado**: el agente compara su reloj con `serverTime` de la respuesta de Jobs; si difiere más de `ClockSkewWarning` (5 min, **propuesta local**), deja un `StatusNote` y lo escribe en el log. No corrige nada: los `mtime` se envían tal cual (el servidor anota los futuros), el prefiltro compara por igualdad (§4.4) y la caducidad del access token se mide con el reloj monotónico desde que se recibe (`expires_in`), nunca con `exp` frente al reloj local (tras una suspensión, el token se da por caducado). Un salto del reloj de pared de más de 5 min (detectado frente al monotónico, descontando el tiempo suspendido, §5) recalcula la siguiente Ejecución de la pauta sin disparar Ejecuciones de golpe.
- **DoS al servidor por un agente defectuoso** (decisión local, sobre los límites de E4):
  - Presupuesto propio: como mucho el 80 % de `requestsPerMinute` en `/api/backup/*` y de `tusRequestsPerMinute` en tus y `/api/uploads/*`, con un limitador en el canal HTTP.
  - `429` y `503`: espera `Retry-After` (como mínimo) y no reintenta antes. Sin `Retry-After`, espera exponencial con *jitter* (2 s, 4 s… hasta 5 min).
  - Errores de red: la misma espera; tras `MaxConsecutiveFailures` (10) seguidos, deja el Job hasta la siguiente consulta de Jobs.
  - Nunca más de una Ejecución abierta a la vez (§4.1) ni más de las 10 diarias del servidor (`429 run_limit_exceeded` se respeta hasta `Retry-After`).
  - `426`: deja de sincronizar (§10). `401`/`invalid_grant`: deja de llamar (§7.2).
- **Varias URL** (ADR-0018): el agente prueba la URL principal y, ante error de red (no ante un error HTTP), las alternativas por orden; recuerda la última que funcionó.
- **Qué se reintenta** (lista cerrada, revisión del PR #14, N6): solo las peticiones idempotentes del protocolo, con su clave de idempotencia de E4: `GET` de Jobs, Ejecuciones, subidas pendientes, restauración, catálogo y contenido; `POST /api/backup/runs` (devuelve la activa), lotes (mismo `batchId`), `plan/close`, `replans` (mismo cuerpo), `complete`, `cancel` y `finalize`. **No** se reintentan a ciegas: `/connect/token` (tiene sus reglas propias, §7.2), `POST /api/devices/me/unlink` (§7.3: un `401` o `409 device_not_active` tras una respuesta perdida es éxito) ni los `PATCH` y `POST` de tus, que solo se repiten **después de un `HEAD`** que dice dónde está el recurso.

## 14. Seguridad

| Amenaza | Mitigación |
|---|---|
| Otro usuario del mismo PC lee la credencial | DPAPI de usuario (Windows); 0600 en carpeta 0700 (Linux); comprobación de permisos al arrancar y negativa a arrancar si son inseguros y no se pueden corregir (§3.1) |
| `root` o un administrador del PC leen la credencial | **Riesgo aceptado** (revisión del PR #14, N11): quien administra el equipo puede leer el fichero 0600 o descifrar el DPAPI del usuario con su sesión. Con la decisión del usuario U1, esa credencial ya solo permite el protocolo de backup y el de restauración (ampliado por ADR-0041 con las rutas del export en el PC, `/api/replication/device/*`, y por ADR-0039 con el *feed* de avisos en Android; auditoría de coherencia, 2026-11-24, I12): subir copias y leer los `DeviceRoot` del Dispositivo (también su papelera), nunca la API REST de Nodos ni otros Espacios (ADR-0032). El propietario puede revocar el Dispositivo desde la PWA |
| Credencial copiada a otra máquina (perfil copiado, restauración de una copia del equipo) | `machineId` en la credencial; el agente se niega a usarla en otra máquina y pide revincular (§7.4) |
| El agente copia ficheros de otra cuenta del PC | Corre como el usuario (ADR-0031): solo lee lo que el sistema le deja; se niega a correr como `root`/`SYSTEM`/administrador elevado salvo `--allow-privileged` (§3.1) **(decisión local)** |
| El agente se copia a sí mismo (credencial, `state.db`, logs) al servidor | Exclusión fija de sus carpetas en el escaneo, sin incidencia y sin que los filtros la cambien (§4.2, B3); `secure_delete` en `state.db` |
| Restauración que sube un fichero a medio escribir | Temporales `.dc-restore-*.tmp` excluidos del escaneo; restauración `--in-place` serializada con las Ejecuciones del Job (§9, N10) |
| Credencial en logs, trazas o salida | Redacción en el canal HTTP y en el proveedor de log; el código de vinculación nunca se escribe; tests que buscan los secretos en los logs (0215) |
| Dos instancias del agente para el mismo usuario | Bloqueo de instancia (§8.2); solo el propietario refresca |
| Corte entre recibir y guardar el refresh rotado | Persistir antes de usar, escritura atómica y durable; si se pierde, `relink_required` y revinculación (§7.2) |
| Borrados propagados por un origen no montado, renombrado, cambiado o vacío | Sonda de la raíz, identidad de la raíz, línea base, escaneo completo y comprobación final con `stat` (§4.7); umbral de borrado masivo del servidor |
| Índice perdido o corrupto | Reconstrucción sin línea base: nunca propaga borrados (§3.3) |
| Enlaces simbólicos o *junctions* que sacan el escaneo del origen | No se siguen (§4.2) |
| Path traversal o escritura fuera de la carpeta destino al restaurar | Nombres saneados, comprobación del prefijo tras `GetFullPath`, recorrido con manejadores de carpeta sin seguir enlaces (sin ventana de carrera), temporal con `O_EXCL \| O_NOFOLLOW`, movimiento atómico y rechazo de destinos que otros usuarios pueden escribir (§9, N9) |
| Sobrescribir datos del usuario al restaurar | Por defecto no sobrescribe; con `--overwrite`, papelera o copia renombrada (§9) |
| Contenido restaurado alterado en tránsito o en el servidor | SHA-256 verificado contra la Versión antes de mover al nombre final (§9) |
| Instalador o paquete falsificado | **Firma minisign** de cada paquete, verificada antes de extraer o ejecutar con la clave pública publicada en la PWA y en la documentación y fija en `install.sh` (`--upgrade`); clave privada custodiada por el usuario fuera del repositorio (U3, §10). El SHA-256 del catálogo solo detecta corrupción |
| Servidor suplantado (TLS) | Solo `https`; validación del sistema más, opcionalmente, una CA propia por servidor (`--ca-cert`); sin opción para desactivar la validación (§7.1) |
| Agente defectuoso que satura el servidor | Presupuesto propio por debajo de los límites, `Retry-After`, *backoff*, parada ante `426` y `401` (§13); los límites de E4 en el servidor siguen siendo la defensa |
| Credencial robada que lee el resto de Espacios o usa la API REST | API REST de Nodos y Storage cerrada a las Sesiones `Device` (U1, `403 session_kind_not_allowed`, issue 0217); restauración limitada a sus `DeviceRoot` (ADR-0032); sin acciones sensibles (Q49) |
| Fichero de órdenes manipulado por otro usuario | `state.db` y `commands.signal` en la carpeta privada del usuario (§3.1) |
| Servidor defectuoso o falso que responde siempre `429`/`503` con `Retry-After: 0` o una fecha pasada | El cliente espera como mínimo 1 s entre intentos; así los bucles de espera de la subida y de la restauración no giran sin pausa |

## 15. Ajustes del agente

Del agente, en `appsettings.json` junto al binario (no los cambia la PWA) **(propuestas locales, salvo `FullVerifyInterval`, que es decisión del usuario U4)**: `FullVerifyInterval` 7 días; `JobsPollInterval` 5 min; `ConditionRecheckInterval` 60 s; `InstanceLockPollInterval` 30 s; `CommandPollInterval` 5 s; `StopTimeout` 30 s; `CorruptStateCopiesKept` 2; `CredentialSaveRetryMax` 5 min; `FullScanMaxAge` 24 h; `HashParallelism` 1; `HashRereadAttempts` 3; `UploadChunkMaxBytes` 32 MiB; `TokenRequestTimeout` 4 s; `RequestTimeout` 100 s (los `PATCH`, sin límite total y con un tiempo máximo sin progreso de 60 s); `RateBudgetFraction` 0,8; `MaxConsecutiveFailures` 10; `UpdateCheckInterval` 24 h; `ClockSkewWarning` 5 min; `RestoreParallelism` 4; `Logging`: ficheros diarios en `logs/`, 10 MiB y 7 ficheros como mucho, nivel `Information`. Lo que manda el servidor (límites del protocolo, límite de ancho de banda) no se configura aquí.

**Log a ficheros** (0219, Q94). Todo lo que dicen el host y el núcleo pasa por un único proveedor hacia dos sumideros (consola y ficheros), y la censura va en el sumidero (`LogText`): tokens, `link_code`, `Authorization` (cualquier esquema), `Upload-Metadata`; los saltos de línea quedan sangrados y el resto de caracteres de control se sustituye; cada entrada se recorta a 16 Ki caracteres. Nombres y rutas sí salen. Cada sumidero tiene una cola de 1000 entradas que nunca bloquea (llena, se descarta lo inferior a `Warning` y se anota cuántas); si la salida falla (disco lleno), se descarta durante 30 s y se reintenta; al parar se vacía durante 2 s como mucho. Ficheros `agent-yyyyMMdd[.N].log` (UTC) en `logs/`, creados con 0600 en una carpeta 0700 (Windows: ACL protegida) y sin seguir enlaces (puerto `ILogFolder`); la rotación solo borra ficheros con ese nombre exacto. El sumidero de ficheros se abre al tener el bloqueo de instancia: una instancia que espera o que rehúsa arrancar no escribe en ellos (la negativa solo sale por consola). Los 10 MiB y los 7 ficheros son constantes del código.

**Log**: proveedor propio y mínimo de ficheros sobre `Microsoft.Extensions.Logging`, sin Serilog ni otras dependencias ([Q94](../research/05-preguntas-resueltas.md#q94), confirmado por el usuario; issue 0219) más la consola (que en Linux recoge el *journal* de systemd).

## 16. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio y aplicación del agente | Filtros (tabla de patrones de `JobFilterMatcher` en los dos modos de mayúsculas, con `?`, carpetas excluidas, literales y nombres de Linux con `\`, §4.3), prefiltro, salvaguardas de §4.7 (tabla de sondas y casos: extraíble no montado, punto de montaje vacío, raíz cambiada, índice reconstruido, directorio incompleto, filtro nuevo), máquina de fases de `LocalRun`, pauta (intervalo, cron con zona horaria y cambio de hora, recuperación única, salto de reloj), condiciones (`Unknown` = cumplida), saneado de nombres de la restauración (propiedad: ningún resultado sale del destino) | `tests/Unit/Agent` con fakes de los puertos |
| Contrato por puerto | Suites abstractas de `IFileSystem`, `ICredentialStore`, `IDeviceConditions`, `IStartupRegistration`, `IProcessEnvironment`, `ITrashBin`, `IChangeWatcher` e `ILogFolder`; cada adaptador hereda y las pasa en su plataforma (Linux en la CI normal, Windows en el runner de Windows) | `tests/Contracts/Agent` |
| `DeviceCloud.Client` | Canal HTTP con un servidor falso (`HttpMessageHandler`): cabeceras, Problem Details, `Retry-After`, *backoff*, presupuesto, gracia del refresco y respuestas tardías descartadas; cliente tus contra la suite `TusServerContract` de E4 (0115) | `tests/Unit/Client`, `tests/Contracts` |
| Integración del agente | Estado SQLite real (migraciones, `quick_check`, reconstrucción), motor completo contra el servidor en proceso (`WebApplicationFactory` + PostgreSQL de Testcontainers) | `tests/Integration/Agent` |
| E2E en Linux (CI) | Agente real (adaptadores de Linux) contra la imagen del servidor en contenedor (Testcontainers): vincular, primera copia, incremental, borrados con `propagate` y masivos, cortes, `relink_required`, restauración, `426` | `tests/Agent.E2E` (issue 0212) |
| Windows (runner `windows-latest`) | DPAPI, rutas largas y `\\?\`, *junctions* y enlaces, ficheros bloqueados, marcadores de la nube (simulados con atributos), tarea programada sin administrador, papelera, MSI por usuario, con un servidor falso | `tests/Contracts/Agent`, `tests/Agent.Windows` (issue 0213) |
| Fallos | Muerte del proceso en cada fase, corte entre recibir y guardar el refresh, dos instancias, base borrada, revocación a mitad, salto de reloj y restauración cortada (issue 0214). La muerte es real (`Process.Kill` del propio proceso): un anfitrión de pruebas compone el agente con puertos decorados; el binario publicado no lleva ningún gancho | `tests/Integration/Agent` |
| Seguridad | Restauración con nombres hostiles, enlaces en el destino (también cambiados durante la restauración), destino escribible por otros, permisos de la credencial, credencial de otra máquina, el agente no se copia a sí mismo, secretos en logs, paquete con firma no válida, respeto de `Retry-After` (issue 0215); Sesión `Device` contra `/api/nodes/*` (issue 0217) | `tests/Integration/Agent`, `tests/Agent.E2E` |
| Arquitectura | Reglas de §2.2 | `tests/Architecture.Tests` |

Las pruebas de `tests/Agent.E2E` ejecutan el binario `linux-x64` publicado contra la imagen del servidor con PostgreSQL y almacenamiento en sistema de ficheros, por HTTP en loopback; el `426` lo simula un proxy de pruebas, sin ajustes nuevos en el servidor. Variables opcionales: `DC_E2E_AGENT` (binario ya publicado), `DC_E2E_SERVER_IMAGE` (imagen ya construida), `DC_E2E_VOLUME` (carpeta en un volumen con UUID), `DC_E2E_LOGS` (registros del servidor y del agente, sin secretos) y `DC_E2E_REQUIRE_UUID=1`. El escenario de borrados necesita un volumen con entrada en `/dev/disk/by-uuid`: sin él se omite con motivo, salvo con `DC_E2E_REQUIRE_UUID=1`, que lo hace obligatorio. En CI las ejecuta el job `agent-e2e`, tras la integración, y los registros se publican como artefacto si falla.

Las pruebas de `tests/Agent.Windows` usan el motor real y los adaptadores de Windows contra los servidores falsos de `tests/Contracts/Agent/Fakes` (sin Docker); la negativa a arrancar elevado se prueba con el ejecutable publicado, indicado en `DC_AGENT_EXE`. Fuera de Windows se omiten con motivo. En CI las ejecuta el job `windows-agent`, que puede lanzarse solo con `workflow_dispatch` y `only_windows=true`.

## 17. Ampliaciones del servidor

Lo que E6 añade al servidor está en la sección «Ampliaciones de E6» de cada módulo:

| Qué | Dónde | Issue |
|---|---|---|
| Límite de ancho de banda de subida por Dispositivo (lo edita el propietario en la PWA y llega en la respuesta de Jobs) | [backup.md §15.1](backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda) | 0179 |
| Versión del agente en cada petición y en el estado del Dispositivo | [backup.md §15.2](backup.md#152-versión-del-agente) | 0180 |
| Catálogo de versiones y descarga de paquetes del agente | [backup.md §15.3](backup.md#153-catálogo-de-versiones-y-paquetes-del-agente) | 0181 |
| Desvincular desde el agente (`POST /api/devices/me/unlink`) | [identity.md §13](identity.md#13-ampliaciones-de-e6) | 0182 |
| Lecturas de Storage para la restauración | [storage.md §13](storage.md#13-ampliaciones-de-e6) | 0183 |
| Endpoints de restauración del protocolo | [backup.md §15.4](backup.md#154-restauración-desde-el-agente) y [protocolo-backup.md §8](protocolo-backup.md#8-ampliaciones-de-e6) | 0184, 0185 |
| API REST de Nodos y Storage cerrada a las Sesiones `Device` (U1) | [authorization.md §15](authorization.md#15-ampliaciones-de-e6) y [storage.md §13](storage.md#13-ampliaciones-de-e6) | 0217 |
| Pantallas: instalar el agente, versión y límite de subida | [pwa.md §14](pwa.md#14-ampliaciones-de-e6) | 0210, 0211 |

## 18. Dependencias y preguntas abiertas

Todas resueltas: Q98 y Q103 en la revisión del PR #14 (U3 y U2) y las demás el 2026-11-09 en el PR #15. Solo Q94 y Q100 cambian lo aplicado.

| Pregunta | Efecto en E6 (decisión del usuario) |
|---|---|
| [Q94](../research/05-preguntas-resueltas.md#q94) | **Resuelta, cambia lo aplicado**: dependencias `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData`, `System.CommandLine` (CLI) y `Microsoft.Extensions.FileSystemGlobbing` (filtros, detrás de `JobFilterMatcher`), más WiX como herramienta; log propio sin Serilog; `minisign` como herramienta (§2.5, §4.3, §8.1; 0186, 0192, 0195, 0196, 0203, 0205, 0207, 0219, 0220) |
| [Q95](../research/05-preguntas-resueltas.md#q95) | **Resuelta, confirmada**: cliente tus propio en `DeviceCloud.Client` (0190) |
| [Q96](../research/05-preguntas-resueltas.md#q96) | **Resuelta, confirmada**: tarea programada y, si Windows la deniega, clave `Run` de `HKCU`; nunca se pide administrador (0195, 0207, 0213) |
| [Q97](../research/05-preguntas-resueltas.md#q97) | **Resuelta, confirmada**: catálogo y paquetes solo con Sesión `Pwa` o `Device` (0181, 0210) |
| [Q98](../research/05-preguntas-resueltas.md#q98) | **Resuelta** (U3): firma minisign de los tres paquetes; Authenticode opcional (0208, 0209, 0210) |
| [Q99](../research/05-preguntas-resueltas.md#q99) | **Resuelta, confirmada**: paquetes dentro de la imagen del servidor (0209) |
| [Q100](../research/05-preguntas-resueltas.md#q100) | **Resuelta, cambia lo aplicado**: el servidor rechaza las rutas UNC al crear o editar un Job (`400 invalid_client_path` con `reason: "network_path_not_supported"`, 0148) y la PWA lo explica (0169); el agente sigue omitiendo letras y montajes de red con `client_source_unsupported` (0194, 0197) |
| [Q101](../research/05-preguntas-resueltas.md#q101) | **Resuelta, confirmada**: `unlink` deja el Dispositivo en `relink_required`; `--revoke` lo revoca; `--local-only` solo borra lo local (0182, 0220) |
| [Q102](../research/05-preguntas-resueltas.md#q102) | **Resuelta, confirmada**: lo restaurado conserva la `SourceMTime` de la Versión y queda `Confirmed` si su hash es el de la Versión restaurada (N12) (0204) |
| [Q103](../research/05-preguntas-resueltas.md#q103) | **Resuelta** (U2): `restore --include-trash` lee la papelera de sus `DeviceRoot` en solo lectura (0183, 0184, 0185, 0205) |
| [Q104](../research/05-preguntas-resueltas.md#q104) | **Resuelta, confirmada**: sin selector de carpetas del Dispositivo en E6 |

## 19. Ampliaciones de E7

> **Nota de E7** (2026-11-10, revisión independiente del PR #16, hallazgo B2). Precisa la comprobación final de §4.7 (punto 2) sin cambiar el resto de la sección; aplica al issue [0197](../../issues/06-agente-pc/0197-detectar-borrados-con-salvaguardas-de-los-origenes.md), que lleva una nota de cambio.

**Comprobación final de un borrado (regla B2)**. Hasta ahora, la comprobación final de un candidato a borrado era un `StatAsync` del fichero que diera «no existe». Ese `stat` no distingue un fichero borrado de un volumen desmontado **entre el escaneo y el envío del lote** (una memoria USB que se extrae en ese momento), así que podía informar como borrados todos los candidatos del lote. Desde E7, la misma regla que en la app Android ([app-android.md §4.5](app-android.md#45-identidad-de-la-raíz-y-salvaguardas)): un candidato solo se informa como borrado si se cumplen **las tres** condiciones; si no, es «no se sabe» y sigue `Confirmed` hasta la siguiente Ejecución:
1. Una **sonda nueva** de la raíz del origen (`ProbeSourceRootAsync`, cacheada por lote: como mucho una por origen y lote) da `Ok` con la **misma identidad** que la línea base (GUID o UUID del volumen e identidad de la raíz).
2. El agente sigue pudiendo leer la raíz (sin error de permisos).
3. La **carpeta padre** del fichero existe y su listado no contiene el nombre; si el padre no existe, se sube por los antepasados hasta uno que exista y no contenga el siguiente segmento, y la raíz tiene que existir.

Un error de E/S o de permisos en cualquiera de las tres comprobaciones cuenta como «no se sabe». Lo cubre el escenario «memoria extraída entre el escaneo y el lote» de la nota de 0197.

## 20. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0379](../../issues/10-export-disco/0379-detectar-volumenes-y-marcadores-en-el-agente.md)–[0383](../../issues/10-export-disco/0383-reaccionar-a-dispositivos-revocados-y-perdida-de-lectura.md), [0393](../../issues/10-export-disco/0393-probar-nombres-y-rutas-en-windows-y-sistemas-de-ficheros-reales.md) y [0394](../../issues/10-export-disco/0394-probar-de-extremo-a-extremo-el-export-en-el-pc.md)). Decisión del usuario: el disco y el alcance se configuran **desde la PWA**; el agente solo **ejecuta**: detecta el marcador, consulta la configuración y descarga por endpoints propios de la Sesión `Device` ([ADR-0041](../adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)). Módulo del servidor: [replication.md](replication.md). Lo de E6 no cambia; la carpeta `Export/` reservada en `Agent.Pc.Core` (§2.1) se llena.

### 20.1 Proyectos

| Proyecto | Contenido |
|---|---|
| `Agent.Pc.Core/Export/` | Casos de uso: consulta de Destinos (con la de Jobs), informe de volúmenes, escritura del marcador, disparos, motor de export, verificación, órdenes del CLI. Puertos `IVolumeWatcher` e `IExportDiskAccess` |
| `src/Agents/DeviceCloud.Agent.Pc.Export` (nuevo) | Adaptador de `IExportDiskAccess` sobre la biblioteca compartida `DeviceCloud.Export.LocalDisk` ([replication.md §4](replication.md#4-adaptadores-previstos)), que trae `Microsoft.Data.Sqlite` (ya aprobado en Q94). `Core` no la referencia (regla de §2.2) |
| `Platform.Windows` / `Platform.Linux` | `IVolumeWatcher` e `IExportFileSystem` (el puerto de E/S de la biblioteca) con los manejadores de carpeta sin seguir enlaces que ya usa la restauración (§9) |

Reglas de arquitectura nuevas (0379): `Agent.Pc.Export` solo referencia `Core` y la biblioteca; la biblioteca no referencia nada del agente ni del servidor.

### 20.2 Puertos nuevos

```csharp
public interface IVolumeWatcher
{
    // Volúmenes montados y accesibles por el usuario, con su identidad (GUID/serie en Windows, UUID en Linux),
    // tipo de sistema de ficheros, etiqueta, tamaño, libre, si es extraíble, y el marcador si lo hay (leído sin seguir enlaces).
    Task<IReadOnlyList<VolumeInfoDto>> ListAsync(CancellationToken ct);
}

public interface IExportDiskAccess
{
    Task<MarkerWriteResult> WriteMarkerAsync(LocalPath volumeRoot, ExportMarker marker, CancellationToken ct);
    Task<ExportDiskSessionResult> OpenSessionAsync(LocalPath volumeRoot, Guid targetId, Guid registrationId, CancellationToken ct);
    // La sesión expone las mismas operaciones que IReplicaSession del servidor (ADR-0040), sin volcado ni ACL.
}
```

- **Windows**: `DriveInfo` de las unidades `Removable` y `Fixed` que no son la del sistema, más los puntos de montaje en carpetas; identidad con el GUID del volumen (como `ProbeSourceRootAsync`). **Linux**: `/proc/self/mountinfo` bajo `/media`, `/run/media` y `/mnt` (configurable), del usuario o escribibles por él; identidad con el UUID de `/dev/disk/by-uuid`. Sondeo cada 30 s (**propuesta local**), sin servicios del sistema.
- No se exporta a unidades de red (como los orígenes, Q100) ni a la unidad del sistema.

### 20.3 Ciclo

1. Con la consulta de Jobs (`JobsPollInterval`), `GET /api/replication/device/targets` (con `ETag`) y, si cambió la lista de volúmenes, `PUT …/volumes`.
2. Un Destino `PendingMarker` cuyo volumen está conectado: escribe el marcador que da el servidor (temporal y renombrado, sin seguir enlaces) y lo confirma con la identidad del volumen.
3. Disparo (§20.4): `POST …/runs`; espera el inventario (`Preparing`) consultando cada 10 s; lo recorre por páginas; abre la sesión sobre el disco (bloqueo, formato, temporales) y aplica el motor de [replication.md §9.3](replication.md#93-ejecución-de-export-en-el-servidor) (pasos 4–9, sin volcado ni ACL) descargando con `…/content/{versionId}` (`Range`, reanudable dentro de la Ejecución, SHA-256 comprobado antes de renombrar); latido cada 60 s; incidencias por lotes; `complete`.
4. **Disco extraído a mitad**: error de E/S → `cancel` con `disk_disconnected` (el servidor lo deja `Interrupted`) y la siguiente Ejecución sigue por hash. **Agente detenido** (cierre de sesión de Windows): el servidor la marca `Interrupted(inactivity)`; al arrancar, el agente libera el bloqueo del disco si es suyo.
5. **Sin `read`** a mitad (`404` en el contenido): incidencia `content_not_found`, el fichero no se escribe y, si estaba en el disco, va a la papelera del disco (`out_of_scope`).
6. **`401`** (revocado, `relink_required`): para, como el backup (§7). Un Destino `Disabled` deja de recibir disparos.

### 20.4 Disparos y CLI
- **Al conectar**: el volumen aparece con el marcador `Valid` del Destino (comparando identidad); respeta `OnConnectMinInterval` que da el servidor.
- **Programado**: el agente aplica el cron del Destino con su zona, como la pauta de los Jobs (§5), y lanza una Ejecución en cuanto el disco esté conectado con una ocurrencia pendiente.
- **Manual**: `runRequested` del servidor (PWA o MCP) o el CLI.
- Las condiciones de red y energía de los Jobs **no** se aplican al export **(decisión local)**; sí la baja prioridad de CPU y E/S (§6).
- **CLI** (aditivo): `devicecloud-agent export list` (Destinos, conexión, último resultado) y `devicecloud-agent export run <nombre> [--wait]` (Ejecución manual); código de salida `7` si el disco no está conectado. No se configura nada desde el CLI.

### 20.5 Seguridad
- Toda escritura dentro de `<volumen>/DeviceCloud-Export/` con manejadores de carpeta abiertos sin seguir enlaces (como la restauración, N9); un enlace o *junction* en la ruta → incidencia `unsafe_path`. A diferencia de la restauración, **no** se rechaza un disco que otros usuarios pueden escribir (FAT y exFAT no tienen permisos y son el formato recomendado): la protección son los manejadores **(decisión local)**.
- Un marcador de otro Destino, de otro Dispositivo o con otra identidad de volumen **no** dispara nada (`IdentityMismatch`, informado al servidor). El agente nunca escribe en un volumen sin el marcador de un Destino suyo, salvo el propio marcador de un Destino `PendingMarker`.
- La credencial no cambia (ADR-0041): con ella solo se lee el inventario de una Ejecución de un Destino del propio Dispositivo.

### 20.6 Tests
Motor contra el servidor en proceso con un disco en un directorio temporal (`tests/Integration/Agent`); suite de contrato de `IExportFileSystem` y de `IReplicaSession` en Windows y Linux; Windows: rutas largas, reservados, *junctions* en `DeviceCloud-Export`, exFAT en un VHD si el runner lo permite (0393); E2E en Linux con un `tmpfs` como disco (0394).
