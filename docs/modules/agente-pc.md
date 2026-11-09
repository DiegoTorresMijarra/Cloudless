# Agente PC (`DeviceCloud.Agent.Pc`)

Épica: **E6 Agente PC** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0026](../adr/0026-link-solo-con-prueba-de-posesion.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md) (sustituye a [0011](../adr/0011-agente-pc-worker-service.md)), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) · Issues: [06-agente-pc](../../issues/README.md#e6-agente-pc-06-agente-pc) · Documentos hermanos: [cliente-dotnet.md](cliente-dotnet.md) (`DeviceCloud.Client`), [protocolo-backup.md](protocolo-backup.md) (contrato con el servidor) y las secciones «Ampliaciones de E6» de [backup.md](backup.md#15-ampliaciones-de-e6), [identity.md](identity.md#13-ampliaciones-de-e6), [storage.md](storage.md#13-ampliaciones-de-e6), [authorization.md](authorization.md#15-ampliaciones-de-e6) y [pwa.md](pwa.md#14-ampliaciones-de-e6)

> Las decisiones del usuario para E6 (entrevista del 2026-11-09, registro en [epica-06.md](../prompts/epica-06.md)) se aplican tal cual. Lo que no sale de ellas ni de los ADRs está marcado como **(decisión local)** o **propuesta local** (cifras a confirmar) y se lista en el PR. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas) (Q94–Q104).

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
| Unidades de red (UNC, letras de red, montajes NFS/SMB) como origen | Fuera del MVP: se omiten con `client_source_unsupported` ([Q100](../research/04-handoff-especificador.md#preguntas-abiertas)) |
| Instantáneas (VSS, LVM, btrfs) para ficheros bloqueados | Fuera del MVP: se omiten y se reintentan (§4.6) |
| UI local, icono de bandeja o puerto local | No existen (ADR-0031) |
| Autoactualización | No existe: instala el usuario (§10) |
| Selector de carpetas del Dispositivo en la PWA | Fuera de E6 ([Q104](../research/04-handoff-especificador.md#preguntas-abiertas)); `status` dice si cada origen existe |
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
| `src/Agents/DeviceCloud.Agent.Pc.State.Sqlite` | Adaptador del estado local (§3) con `Microsoft.Data.Sqlite` ([Q94](../research/04-handoff-especificador.md#preguntas-abiertas)) | `Core` |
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

### 2.3 Puertos de plataforma

En `Agent.Pc.Core/Platform`. Todas las rutas que cruzan un puerto son `LocalPath` (ruta absoluta del sistema, ya normalizada por el adaptador) **(decisión local)**.

```csharp
// Sistema de ficheros: lectura para el backup, escritura para la restauración.
public interface IFileSystem
{
    Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct);       // §4.7: existe, tipo de volumen, identidad, punto de montaje vacío
    IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, CancellationToken ct);    // sin seguir enlaces; FsEntry lleva tipo, tamaño, mtime UTC, atributos y FileId
    Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct);                         // lstat: null si no existe
    Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct);                   // lectura compartida; FileLockedException si el sistema lo bloquea
    Task<WriteHandle> CreateTempForWriteAsync(LocalPath directory, CancellationToken ct);   // fichero temporal en la misma carpeta (para mover de forma atómica)
    Task CommitTempAsync(WriteHandle temp, LocalPath target, bool replace, DateTimeOffset mtime, CancellationToken ct);
    Task<bool> IsReparsePointOrSymlinkAsync(LocalPath path, CancellationToken ct);          // §9: comprobación de cada carpeta de la ruta destino
    Task CreateDirectoryAsync(LocalPath path, CancellationToken ct);                        // sin seguir enlaces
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

// Proceso: baja prioridad de CPU y E/S (§6) e instancia única (§8.2).
public interface IProcessEnvironment
{
    void EnterLowPriority();
    Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct);              // null si otro proceso del usuario lo tiene
    bool IsPrivilegedUser { get; }                                                          // root / SYSTEM / administrador elevado
    AgentPaths Paths { get; }                                                               // carpetas de estado, configuración y logs (§3.1)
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

Además: `TimeProvider` (reloj de pared y monotónico) y `IAgentStateStore` (§3), que es un puerto del estado local, no de plataforma.

### 2.4 Adaptadores por plataforma

| Puerto | Windows | Linux |
|---|---|---|
| `IFileSystem` | API de .NET con rutas extendidas (`\\?\`) cuando hace falta; atributos `ReparsePoint` (enlaces simbólicos, *junctions*, puntos de montaje), `RecallOnDataAccess`/`RecallOnOpen`/`Offline` (marcadores de OneDrive y otros proveedores en la nube); `FileId` y número de serie del volumen como identidad; `DriveInfo.DriveType` (`Network` → no admitido) | `lstat` vía `File.GetUnixFileMode`/`FileSystemInfo.LinkTarget`; `st_dev`/`st_ino` como identidad; `/proc/self/mountinfo` para tipos de sistema de ficheros de red (`nfs`, `cifs`, `smb3`, `sshfs`, `fuse.sshfs`…) y puntos de montaje |
| `ICredentialStore` | **DPAPI** del usuario (`ProtectedData`, `DataProtectionScope.CurrentUser`, con entropía adicional fija del producto) en `%LOCALAPPDATA%\DeviceCloud\Agent\credential.bin`; sustitución atómica con `File.Replace` y escritura con `FileOptions.WriteThrough` | Fichero JSON en `$XDG_CONFIG_HOME/devicecloud-agent/credential.json` (o `~/.config/…`) con modo **0600** creado así desde el principio (`UnixCreateMode`), carpeta 0700; escritura en temporal 0600, `fsync` del fichero, `rename`, `fsync` de la carpeta |
| `IDeviceConditions` | Red: API WinRT de coste de la conexión (`NetworkCostType` `Unrestricted` = no medida); energía: `GetSystemPowerStatus` (`ACLineStatus` 1 = enchufado, 255 = desconocido) | Red: `nmcli -t -f GENERAL.METERED dev show` de la conexión por defecto (`no`/`no (guessed)` = no medida); sin NetworkManager, `Unknown`. Energía: `/sys/class/power_supply/*` (`type` `Mains` con `online` 1; sin batería, se considera enchufado) |
| `IStartupRegistration` | Tarea programada **oculta** «DeviceCloud Agent» en la carpeta raíz del Programador con desencadenador **al iniciar sesión de este usuario**, «ejecutar solo si el usuario ha iniciado sesión», reinicio ante fallo cada 1 min hasta 3 veces y sin límite de duración; fallback de [Q96](../research/04-handoff-especificador.md#preguntas-abiertas) | Unidad `devicecloud-agent.service` de `systemd --user` (`Restart=on-failure`, `Nice=19`, `IOSchedulingClass=idle`, `CPUSchedulingPolicy=idle`), `systemctl --user enable --now`; `loginctl enable-linger` solo si el usuario lo pide en la instalación |
| `IProcessEnvironment` | `PROCESS_MODE_BACKGROUND_BEGIN` (CPU, E/S y memoria en baja prioridad); fichero `agent.lock` abierto con `FileShare.None` en la carpeta de estado | `setpriority` a 19 e `ioprio_set` con `IOPRIO_CLASS_IDLE` (además de lo de la unidad); `flock(LOCK_EX \| LOCK_NB)` sobre `agent.lock` |
| `ITrashBin` | `SHFileOperationW` con `FO_DELETE \| FOF_ALLOWUNDO \| FOF_NOCONFIRMATION \| FOF_SILENT \| FOF_NOERRORUI` (Papelera de reciclaje); en una unidad sin papelera, `NotAvailable` | Especificación *FreeDesktop Trash* en `$XDG_DATA_HOME/Trash` si el fichero está en el mismo sistema de ficheros, o `$topdir/.Trash-$uid`; si no se puede, `NotAvailable` |
| `IChangeWatcher` | `FileSystemWatcher` con `IncludeSubdirectories` y búfer de 64 KiB | `FileSystemWatcher` (inotify); si se agota `max_user_watches`, se trata como desbordamiento |

Ninguno de estos adaptadores añade paquetes salvo `System.Security.Cryptography.ProtectedData` en Windows ([Q94](../research/04-handoff-especificador.md#preguntas-abiertas)). Lo que necesita llamadas nativas usa `LibraryImport` **(decisión local)**.

## 3. Estado local (SQLite)

### 3.1 Ficheros y carpetas por usuario

| Qué | Windows | Linux |
|---|---|---|
| Estado (`state.db`, `agent.lock`, `logs/`) | `%LOCALAPPDATA%\DeviceCloud\Agent\` | `$XDG_STATE_HOME/devicecloud-agent/` (por defecto `~/.local/state/…`), modo 0700 |
| Credencial | `%LOCALAPPDATA%\DeviceCloud\Agent\credential.bin` (DPAPI) | `$XDG_CONFIG_HOME/devicecloud-agent/credential.json` (0600, carpeta 0700) |
| Binarios | `%LOCALAPPDATA%\Programs\DeviceCloud Agent\` (MSI por usuario) | `/opt/devicecloud-agent/` (`.deb`) o `~/.local/share/devicecloud-agent/` (`tar.gz`) |

Al arrancar, el agente comprueba que las carpetas de estado y de credencial **no son legibles ni escribibles por otros usuarios** (Linux: modo; Windows: que la ACL no conceda acceso a `Everyone`, `Users` ni `Authenticated Users`). Si lo son, corrige los permisos si es el propietario y, si no puede, se niega a arrancar con un error claro **(decisión local)**. Tampoco arranca como `root`/`SYSTEM` ni elevado salvo con `--allow-privileged` (§14).

### 3.2 Tablas

`state.db` en modo WAL, `synchronous=FULL`, `foreign_keys=ON` **(decisión local)**. Migraciones propias numeradas (`SchemaVersion`).

```
AgentConfig(Key PK, Value)
     -- serverUrls (la principal y las alternativas, ADR-0018), deviceId, deviceName, platform,
     -- linkedAt, credentialState{None|Active|RelinkRequired|Revoked}, caCertificatePath?,
     -- uploadBandwidthLimitBytesPerSecond? (de la respuesta de Jobs, backup.md §15.1)

JobCopy(JobId PK, Revision, Enabled, Json, ReceivedAt)
     -- copia de la última respuesta de GET /api/backup/device/jobs, con su ETag en AgentConfig

SourceState(JobId, SourceName, ClientPath, RootIdentity?, Baseline{None|Established},
            LastScanAt?, LastScanComplete, LastProbe{Ok|NotFound|Unsupported|Changed|SuspiciousEmpty|Error},
            IndexGeneration, PK(JobId, SourceName))
     -- RootIdentity: (volumen, FileId | st_dev, st_ino) de la raíz del origen al fijar la línea base (§4.7)
     -- IndexGeneration: se incrementa al reconstruir el índice (§3.3)

IndexEntry(JobId, SourceName, RelativePath, Size, MTimeUtc, Sha256, FileIdentity?,
           State{Pending|Confirmed|DeletionReported}, LastResult?, LastSeenScanId, ConfirmedAt?,
           PK(JobId, SourceName, RelativePath))
     -- RelativePath: la del protocolo (con '/'), exacta, sin normalizar (la normalización la hace el servidor)
     -- Confirmed: el servidor la clasificó unchanged, confirmó el link o la subida (created/superseded)

LocalRun(Id PK, JobId, JobRevision, ServerRunId?, Trigger, Phase{Scanning|Planning|Closing|Uploading|Completing|Done|Failed|Cancelled},
         ScanId, StartedAt, FinishedAt?, EndReason?, Stats json)
LocalRunBatch(LocalRunId, Seq, BatchId, EntryCount, DeletionCount, State{Pending|Accepted}, PK(LocalRunId, Seq))
     -- BatchId se genera y se guarda ANTES de enviar el lote: un reintento usa el mismo (idempotencia de E4)
LocalRunEntry(LocalRunId, Seq, SourceName, RelativePath, Kind{File|Deletion}, Size?, MTimeUtc?, Sha256?,
              EntryId?, Result?, UploadId?, TusLocation?, Attempts, PK(LocalRunId, Seq))
LocalRunIssue(LocalRunId, Seq, SourceName, RelativePath?, Code, PK(LocalRunId, Seq))   -- client_*, como mucho 1000

LocalCommand(Id PK, Kind{Link|Unlink|RunNow|Restore}, Args json, State{Queued|Running|Succeeded|Failed|Cancelled},
             Progress json?, Result json?, CreatedAt, UpdatedAt, RequestedByPid)
     -- el código de vinculación se borra de Args en cuanto se canjea o falla
RestoreItem(CommandId, Seq, ServerPath, NodeId, VersionId, Sha256, Size, SourceMTime, LocalPath,
            State{Pending|Done|Skipped|Failed}, Reason?, PK(CommandId, Seq))

StatusNote(Key PK, Severity, Json, At)
     -- avisos para status y la PWA: actualización disponible, protocolo no admitido, relink_required,
     -- desfase de reloj, credencial con permisos inseguros, último contacto con el servidor
```

Ningún secreto vive en `state.db` (la credencial está en su almacén, §7.4) salvo el código de vinculación mientras la orden `link` está en cola (vida de 10 min, se borra al usarlo).

### 3.3 Integridad y reconstrucción

- Al arrancar: `PRAGMA quick_check`. Si falla, o la base no se abre, o la migración falla: se renombra `state.db` a `state.db.corrupt-<fecha>` (se conservan las dos últimas), se crea una base nueva, se reconstruye `AgentConfig` desde la credencial (que guarda `deviceId` y las URL, §7.4) y se pide de nuevo la lista de Jobs. **Todas** las fuentes quedan con `Baseline = None` e `IndexGeneration + 1` **(decisión local)**.
- Un índice perdido o reconstruido **nunca propaga borrados**: sin línea base no hay candidatos a borrado (§4.7). La primera Ejecución tras reconstruir envía todos los ficheros (el prefiltro no tiene datos): el servidor responde `unchanged` a lo que ya tiene, sin transferir nada. Si el plan supera `planMaxEntries`, se reparte entre varias Ejecuciones (§4.8).
- Si la base es de una versión del esquema **más nueva** que el agente (instalación de una versión anterior), el agente no arranca y lo dice en `status` **(decisión local)**.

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

### 4.3 Filtros

Los del Job (`include`, `exclude`, `maxFileSizeBytes`, `excludeHidden`) y los de cada origen ([backup.md §2.2](backup.md#22-reglas-de-los-jobs)); el servidor solo valida la sintaxis. Semántica en el agente **(decisión local)**:
- Patrones glob sobre la ruta relativa con `/`: `*` (cualquier secuencia sin `/`), `**` (cualquier número de segmentos), `?` (un carácter). Sin `include`, todo entra; con `include`, solo lo que casa con alguno. `exclude` gana. Si los filtros del origen existen, sustituyen a los del Job para ese origen.
- En Windows, sin distinguir mayúsculas (como su sistema de ficheros); en Linux, distinguiéndolas.
- `excludeHidden`: nombre que empieza por `.`, y en Windows además el atributo `Hidden` o `System`.
- Lo excluido por filtros **no es una incidencia** y **nunca** cuenta como borrado: si un fichero ya confirmado pasa a estar excluido (el usuario cambió los filtros), su entrada del índice se olvida sin enviar borrado (§4.7). Un Matcher propio, sin dependencias ([Q94](../research/04-handoff-especificador.md#preguntas-abiertas)).

### 4.4 Prefiltro y hash

- Prefiltro de ADR-0013: si la entrada del índice está `Confirmed` y tiene el mismo `Size` y el mismo `MTimeUtc` **exactos** (y, si el adaptador la da, la misma identidad de fichero), el fichero **no se lee ni se envía** en el plan **(identidad de fichero: decisión local; detecta un fichero sustituido por otro con el mismo tamaño y fecha)**. La comparación es por igualdad, no por «más nuevo», para que un `mtime` hacia atrás (restauración, reloj desajustado, copia con fecha original) también cuente como cambio.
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
| Mayúsculas y NFC | El agente envía el nombre tal cual. Dos rutas que solo difieren en mayúsculas o en normalización (posible en Linux) las resuelve el servidor (`name_conflict` a la segunda, sin renombrar) |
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
   | `Unsupported` | Unidad de red (UNC, letra con `DriveType.Network`, montaje `nfs`/`cifs`/`smb3`/`sshfs`…) | No se escanea; `client_source_unsupported`; sin borrados ([Q100](../research/04-handoff-especificador.md#preguntas-abiertas)) |
   | `Changed` | La identidad de la raíz (volumen + `FileId`, o `st_dev` + `st_ino`) no es la de la línea base: otro disco en la misma letra o punto de montaje, o la carpeta se borró y se volvió a crear | Se escanea y se envían los ficheros, pero **sin borrados**; `client_source_changed`; la línea base se rehace con el escaneo (si es completo) |
   | `SuspiciousEmpty` | La raíz existe pero el escaneo no encuentra **ninguna** entrada y la línea base tiene al menos un fichero; o la raíz es un punto de montaje vacío (carpeta de montaje sin volumen) | Sin borrados; `client_source_suspicious_empty`; la línea base no cambia |
   | `Ok` | Lo demás | Normal |

2. **Candidatos a borrado** (solo con `deleteMode: propagate` en la copia del Job): entradas del índice `Confirmed` de ese origen que **no** se vieron en un escaneo **completo** con sonda `Ok`, **y** cuyo `StatAsync` da «no existe» justo antes de enviar el lote (comprobación final, para no borrar algo que reapareció). No son candidatos:
   - las de un origen sin línea base (primer escaneo, índice reconstruido, `Changed`);
   - las que cuelgan de un directorio incompleto (§4.2);
   - las que ahora están excluidas por filtros, son enlaces o son demasiado grandes (se olvidan sin borrar);
   - las de un origen que ya no está en el Job o cuyo `ClientPath` cambió (la revisión nueva empieza sin línea base).
3. Con `deleteMode: keep`, el índice se mantiene igual pero no se envían borrados.
4. Tras el cierre del plan con `200` (borrados `accepted` y aplicados o retenidos por borrado masivo), las entradas pasan a `DeletionReported` y se eliminan del índice al completar la Ejecución: no se reenvían ([protocolo-backup.md §6](protocolo-backup.md#6-reglas-para-el-agente)). Si la Ejecución falla antes del cierre, siguen `Confirmed` y se vuelven a evaluar en la siguiente.
5. El umbral de **borrado masivo** lo aplica el servidor ([backup.md §2.6](backup.md#26-borrados-y-borrados-masivos)); el agente no lo duplica.

Los renombrados no se detectan (E4): la ruta nueva va como fichero nuevo (normalmente `link`) y la antigua sigue el `DeleteMode`.

### 4.8 Plan, cierre y subidas

Sigue el [protocolo §4](protocolo-backup.md#4-endpoints) con [`DeviceCloud.Client`](cliente-dotnet.md):
- **Apertura**: `POST /api/backup/runs {jobId, trigger}` (`manual` si viene de `runRequested` o de `run-now`). Si responde `resumed: true`, el agente continúa por la fase del servidor (`GET /api/backup/runs/{id}`) y por su `LocalRun`; si su `LocalRun` no corresponde (otro `runId`), descarta el local y empieza el plan en esa Ejecución.
- **Lotes**: de `min(limits.batchMaxEntries, 1000)` entradas y por debajo de `batchMaxBytes`; cada `batchId` (UUID v4) se **guarda antes** de enviarlo, y un reintento reenvía el mismo lote con el mismo `batchId` (E4 devuelve la respuesta guardada). `409 batch_id_reused` no debería ocurrir: si ocurre, el lote local se rehace con otro `batchId` y se registra un error del agente.
- **Plan demasiado grande**: si los candidatos más los borrados superan `limits.planMaxEntries`, el agente envía en esta Ejecución los primeros `planMaxEntries` ficheros en un orden estable (por origen y ruta) **sin borrados**, la completa y pide una Ejecución de continuación en cuanto termine (contando en el límite diario de 10) **(decisión local)**.
- **Cierre**: `POST …/plan/close` con los totales enviados. Con `202` repite con espera de 1–5 s (`Retry-After` si lo hay). Con `409 plan_incomplete` reenvía los lotes que falten según `received`. Con `507 quota_exceeded`, la Ejecución ya está `failed`: anota `missingBytes` en `status` y no reintenta hasta la siguiente pauta.
- **Subidas**: las entradas `upload` (y las que lista `GET …/uploads` tras `convertedToUpload`) con como mucho `min(limits.maxConcurrentUploads, 4)` a la vez, trozos de `min(limits.maxPatchBytes, 32 MiB)` (**propuesta local**) y el límite de ancho de banda del Dispositivo (§6). El contenido se vuelve a leer del disco al subir: si cambió, el servidor responde `460`.
- **`460 hash_mismatch`**: recalcula el hash y llama a `replan`; con `skipped`/`file_changing`, la deja para la siguiente Ejecución.
- **Errores de subida**: `429` y `503` con `Retry-After`; `410 upload_gone` descarta; `404` del recurso caducado crea otro con el mismo `uploadId` desde 0; `409 upload_in_progress` reanuda en la `Location`; respuesta perdida del último `PATCH` → `GET /api/uploads/{uploadId}` y, si hace falta, `finalize`.
- **Fin**: `POST …/complete` con las incidencias `client_*` (como mucho 1000, las primeras por orden de aparición; el resto solo se cuentan en el log). Ante un fallo propio irrecuperable (p. ej. el estado local corrupto a mitad de una Ejecución), `cancel` con `failed: true`.
- **`abandoned` con `max_duration`**: no es un fallo; la siguiente Ejecución continúa (lo ya confirmado sale `unchanged`).

### 4.9 Actualización del índice

Regla de E4: se actualiza **al recibir** el resultado de cada entrada, en la misma transacción local que guarda el resultado en `LocalRunEntry`:

| Resultado | Índice |
|---|---|
| `unchanged` (lote o `replan`) | `Confirmed` con el tamaño, `mtime`, hash e identidad enviados |
| `link` | `Pending` hasta que el cierre devuelve `200` sin convertirla en `upload`; entonces `Confirmed` |
| Subida `created`, `unchanged` o `superseded` | `Confirmed` |
| `error` por entrada, `denied`, `not_uploaded`, `skipped` | Sin cambios (sigue siendo candidato la próxima vez) |
| Borrado `accepted` | `DeletionReported` tras el cierre (§4.7) |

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

### 4.11 `FileSystemWatcher` como acelerador

ADR-0031 (como ADR-0011): el escaneo es la fuente de verdad y el `FileSystemWatcher` solo acelera **(mecanismo: decisión local)**:
- Mientras el proceso en segundo plano está en marcha, observa cada origen activo y anota los **directorios sucios** (donde hubo cambios).
- La siguiente Ejecución de ese Job, si el observador estuvo vivo sin desbordarse desde el último **escaneo completo** del origen y ese escaneo tiene menos de `FullScanMaxAge` (24 h, **propuesta local**), solo vuelve a listar los directorios sucios y da por vistos los demás ficheros del índice. En otro caso (arranque, desbordamiento, error del observador, inotify agotado, más de 24 h), escaneo completo.
- Un escaneo parcial **nunca** fija la línea base ni produce borrados fuera de los directorios sucios listados enteros.
- El observador no dispara Ejecuciones: la pauta manda.

## 5. Pauta y condiciones

- **Consulta de Jobs**: al arrancar, cada `JobsPollInterval` (5 min, **propuesta local**; en Android es la periodicidad de WorkManager) y al terminar cada Ejecución, con `If-None-Match`. La copia se guarda en `JobCopy`; sin red, el agente sigue con la última copia.
- **Pauta `interval`**: la siguiente Ejecución vence `intervalMinutes` después del **inicio** de la última Ejecución terminada del Job (o del alta del Job en el agente); se mide con el reloj monotónico mientras el proceso vive y con el reloj de pared entre arranques.
- **Pauta `cron`**: cron simple de 5 campos evaluado en la zona `timeZone` del Job (IANA; .NET la resuelve en Windows con ICU). Un disparo perdido (equipo apagado, sesión cerrada) se recupera **una sola vez** al volver, no uno por cada disparo perdido **(decisión local)**.
- **`runRequested`**: abre una Ejecución `manual` en cuanto la ve, salvo que ya haya una del mismo Job en curso (el servidor limpia la marca al abrirla, backup.md §6.3).
- **Condiciones** (decisión del usuario): «solo Wi-Fi» = conexión **no medida** (Ethernet o Wi-Fi no medida); «solo cargando» = **enchufado** a la corriente. Si el sistema no da el dato (`Unknown`), la condición se considera **cumplida**. Se comprueban antes de abrir la Ejecución y cada `ConditionRecheckInterval` (60 s, **propuesta local**) durante las subidas: si dejan de cumplirse, el agente **pausa** las transferencias (no cancela la Ejecución) y continúa al volver a cumplirse. Si la pausa supera el `runInactivityMinutes` del servidor, la Ejecución acaba `abandoned` y la siguiente continúa.
- Un Job desactivado, borrado o con `job_disabled`/`job_target_unavailable`/`job_not_authorized` no se ejecuta; se vuelve a mirar en la siguiente consulta.

## 6. Recursos: prioridad y ancho de banda

- **Baja prioridad siempre** (decisión del usuario): el proceso en segundo plano entra en modo de baja prioridad de CPU y E/S al arrancar (§2.4). El CLI no, salvo cuando ejecuta una orden en primer plano (§8.2), que también entra.
- **Límite de subida por Dispositivo** (decisión del usuario): opcional, lo fija el propietario en la PWA ([backup.md §15.1](backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda)) y llega en la respuesta de Jobs. El agente lo aplica con un limitador de cubo de fichas compartido por todas las subidas tus (bytes del cuerpo de los `PATCH`) con ráfaga de 1 s **(decisión local)**. Las descargas de la restauración no se limitan. El servidor no lo aplica: es para no saturar la conexión de casa **(decisión local)**.
- **Límites del servidor**: el canal HTTP lleva un presupuesto propio por debajo de los límites que publica `GET /api/backup/protocol` (§13).

## 7. Credencial y sesión

### 7.1 Vinculación

`devicecloud-agent link <url> <código> [--name <nombre>] [--alt-url <url>…] [--ca-cert <fichero>]`:
1. Valida la URL: solo `https` (salvo `http` a la dirección de *loopback*, para pruebas) **(decisión local)**; sin credenciales ni fragmento en la URL.
2. `POST /connect/token` con el grant de vinculación (`urn:devicecloud:params:oauth:grant-type:device_link_code`, `client_id=devicecloud-agent`, `link_code`, `device_name` = `--name` o el nombre del equipo, `platform` = `windows` o `linux`) ([identity.md §6.6](identity.md#66-vinculación-de-dispositivos)).
3. Guarda la credencial (§7.4) **antes** de cualquier otra cosa; después `deviceId` y las URL en `AgentConfig`.
4. Lee `GET /api/backup/protocol` y los Jobs; `status` muestra el Dispositivo y sus Jobs.
- `400 invalid_grant`: código inválido, caducado o usado (o, en una revinculación, Dispositivo que ya no está en `relink_required`). El agente no distingue y lo dice así.
- **Respuesta perdida** (corte tras canjear): el código ya está usado y el Dispositivo queda `active` con una credencial que nadie tiene. El agente lo detecta (timeout o error de red tras enviar) y explica en `status` y en la salida: «Si el equipo aparece en la PWA, pulsa "Este equipo no llegó a conectarse" y revincúlalo con un código nuevo» (Q69, issue 0135).
- **Revinculación** (Q34): el mismo comando con un código de revinculación; el servidor fija el `Device` y se conservan `deviceId`, `DeviceRoot`, Jobs e historial. El estado local se conserva si el `deviceId` devuelto es el mismo; si es otro (código normal en un equipo que ya estaba vinculado), el agente avisa, borra el índice y empieza sin línea base **(decisión local)**.
- `--ca-cert`: certificado de una CA propia (perfil LAN de ADR-0018, p. ej. mkcert) que se añade como raíz de confianza **solo** para estas URL; se copia a la carpeta de configuración con permisos privados. No hay opción para desactivar la validación TLS **(decisión local)**.

### 7.2 Refresco rotatorio, gracia y persistencia atómica

La credencial es el refresh token rotatorio de la Sesión `Device` ([identity.md §6.5](identity.md#65-sesiones-y-refresh-rotatorio-con-detección-de-reutilización)); el access token (15 min) solo vive en memoria. Reglas:
- **Un solo refrescador**: solo el propietario del estado refresca (§8.2); dentro del proceso, un `SemaphoreSlim` serializa los refrescos.
- **Persistir antes de usar**: al recibir R2, se guarda con `ICredentialStore.SaveAsync` (temporal + `fsync` + renombrado atómico) **antes** de usar el access token nuevo o de soltar el semáforo. Si el guardado falla (disco lleno, permisos), el proceso se detiene con error: no sigue con un R2 que no podría recuperar.
- **Timeout y gracia** (regla de identity.md §6.5): cada petición de refresco tiene `TokenRequestTimeout` (4 s, **propuesta local**, menor que la gracia de 10 s de `DeviceRefreshReuseLeeway`). Si se cancela por timeout, **se descarta** cualquier respuesta tardía (el `HttpClient` se cancela y su respuesta no se lee) y se reintenta **con el mismo R1** mientras quede gracia desde el primer envío (como mucho 2 reintentos dentro de 9 s). Nunca se usa un refresh de una respuesta tardía.
- **Sin gracia**: si los reintentos agotan la gracia, el agente espera con *backoff* y lo intenta más tarde con R1. Si el primer intento llegó al servidor y rotó, ese canje tardío se considera reutilización: `invalid_grant` y el Dispositivo pasa a `relink_required` (aceptado: es el mismo resultado que un corte entre recibir y guardar).
- **Corte de luz entre recibir y guardar R2**: al volver, el agente presenta R1. Dentro de la gracia (arranque muy rápido) el servidor lo trata como reintento; fuera, `invalid_grant` → `relink_required`. El agente lo muestra en `status` y en el log con el flujo de revinculación de Q34/Q69: «Revincula este equipo desde la PWA (Dispositivos → Revincular) y ejecuta `devicecloud-agent link <url> <código>`».
- **`invalid_grant` o `401` tras refrescar**: `credentialState = RelinkRequired` (o `Revoked` si el refresco responde que el Dispositivo está revocado: el servidor no lo distingue, así que el agente dice «revocado o pendiente de revincular»), se detienen todas las peticiones al servidor (también la consulta de versiones de §10, que necesita sesión), y se espera a una orden `link`. Sin bucles de reintento contra `/connect/token`.

### 7.3 Desvincular

`devicecloud-agent unlink [--revoke] [--local-only]` ([Q101](../research/04-handoff-especificador.md#preguntas-abiertas), propuesta aplicada):
- Sin opciones: `POST /api/devices/me/unlink {revoke: false}` con la Sesión `Device` ([identity.md §13](identity.md#13-ampliaciones-de-e6)): el Dispositivo pasa a `relink_required` (se conserva con su `DeviceRoot`, sus Jobs y su historial, y se puede revincular). Después borra la credencial y el estado local y desregistra el arranque automático si se pide con `--disable-startup`.
- `--revoke`: el Dispositivo queda revocado (no se puede revincular; un vínculo nuevo crea otro `Device`).
- `--local-only` (sin red, o si el servidor no responde): borra la credencial local y avisa de que en la PWA el Dispositivo seguirá activo hasta que se fuerce la revinculación o se revoque.
- Antes de desvincular, cancela la Ejecución en curso (`cancel` con `reason: "user_stopped"`).

### 7.4 Almacén de secretos

`StoredCredential` = {`refreshToken`, `deviceId`, `serverUrls`, `issuedAt`, `formatVersion`}. Windows: blob DPAPI de usuario con entropía adicional fija del producto (impide que otro programa del mismo usuario lo descifre «por casualidad», no a un atacante con su sesión; documentado). Linux: JSON en claro protegido por permisos 0600 y carpeta 0700 (sin llavero del sistema en el MVP, decisión del usuario). Nunca se escribe en el log, en `state.db`, en la salida del CLI ni en mensajes de error; el canal HTTP redacta `refresh_token`, `access_token`, `link_code` y `Authorization` de cualquier traza (§14).

## 8. CLI

### 8.1 Órdenes

| Orden | Qué hace | Necesita servidor |
|---|---|---|
| `devicecloud-agent link <url> <código> [--name] [--alt-url…] [--ca-cert]` | Vincula o revincula (§7.1) | Sí |
| `devicecloud-agent status [--json]` | Dispositivo y servidor, estado de la credencial, proceso en segundo plano en marcha o no, Jobs con su pauta, próxima Ejecución, última Ejecución y su resultado, orígenes (existen, no admitidos, sospechosos), avisos (`StatusNote`: actualización, `426`, `relink_required`, desfase de reloj, permisos), ruta del log | No (lee el estado local; con `--refresh` pide al propietario que consulte el servidor) |
| `devicecloud-agent unlink [--revoke] [--local-only] [--disable-startup]` | §7.3 | Sí (salvo `--local-only`) |
| `devicecloud-agent run-now [<nombre del Job>] [--wait]` | Abre ya una Ejecución `manual` de un Job (o de todos), sin esperar a la pauta ni a las condiciones de red y energía (es una orden explícita del usuario) **(decisión local)**; con `--wait`, muestra el progreso hasta el final | Sí |
| `devicecloud-agent restore …` | §9 | Sí |
| `devicecloud-agent run --background` | Proceso en segundo plano (lo usan la tarea programada y la unidad de systemd) | Sí |
| `devicecloud-agent startup enable\|disable` | Registra o quita el arranque automático (lo usa el instalador) | No |

Sin `--password`, sin opciones que lean secretos de variables de entorno ni de la línea de órdenes salvo el código de vinculación (de un solo uso y 10 min; queda en el historial de la consola: se documenta) **(decisión local)**.

### 8.2 Coordinación sin puerto: bloqueo de instancia y cola de órdenes

No hay puerto ni *socket* local (ADR-0031) **(mecanismo: decisión local)**:
- **Bloqueo de instancia** (`agent.lock`, §2.4): como mucho un propietario del estado por usuario y equipo. Dos instancias del proceso en segundo plano (p. ej. dos sesiones de Windows del mismo usuario, o la unidad de systemd y una ejecución a mano) → la segunda sale con «ya hay un agente en marcha» y código 3, sin tocar nada.
- **Órdenes**: el CLI escribe una fila en `LocalCommand` y **toca** el fichero `commands.signal`; el propietario lo observa (y además consulta la tabla cada 5 s) y ejecuta la orden. El CLI muestra `Progress` leyendo la tabla y termina con su `Result`. `Ctrl+C` en el CLI pasa la orden a `Cancelled` y el propietario la para en un punto seguro.
- **Sin proceso en segundo plano**: el CLI intenta tomar el bloqueo. Si lo consigue, ejecuta la orden **él mismo en primer plano** (con la misma lógica y el mismo estado) y suelta el bloqueo al terminar. Así `link`, `restore` o `run-now --wait` funcionan aunque el agente no esté arrancado.
- Solo el propietario usa la credencial: nunca hay dos procesos refrescando el mismo refresh token (lo que el servidor vería como reutilización).

### 8.3 Códigos de salida

`0` correcto; `1` error de uso; `2` error del servidor o de red (con el `code` del Problem Details); `3` otra instancia en marcha; `4` el Dispositivo necesita revincularse o está revocado; `5` protocolo no admitido (`426`): actualizar el agente; `6` restauración con elementos fallidos u omitidos por error; `130` cancelado con `Ctrl+C` **(decisión local)**.

## 9. Restauración

Decisión del usuario (ADR-0032): **por CLI**, **solo desde los `DeviceRoot` de ese Dispositivo**, de **cualquier Versión**; **no sobrescribe por defecto**; `--overwrite` mueve el fichero reemplazado a la papelera del sistema si es posible; lo restaurado no cuenta como cambio si el hash coincide.

```
devicecloud-agent restore <ruta> [--root <nombre>] [--version <id>] [--at <fecha>]
                          [--to <carpeta> | --in-place] [--overwrite] [--dry-run] [--list]
```

- `<ruta>`: ruta en el servidor **relativa al `DeviceRoot`** (`Documentos/2025/informe.pdf`, `Documentos`), con `/`. `--root` elige el `DeviceRoot` por nombre o Espacio si el Dispositivo tiene más de uno (un Job en un Espacio compartido); si hay varios y no se indica, error de uso con la lista.
- `--list`: lista el contenido (o las Versiones de un fichero) sin restaurar nada.
- `--version <id>`: una Versión concreta de un `File` (las de `--list`). `--at <fecha>`: para cada `File`, la Versión que era la actual en esa fecha ([backup.md §15.4](backup.md#154-restauración-desde-el-agente)). Por defecto, la Versión actual.
- **Destino**: `--to <carpeta>`; si no se indica, una carpeta **nueva** `DeviceCloud-Restore-<aaaammdd-hhmmss>` en la carpeta actual. `--in-place` restaura en la ruta local del origen del que salió (mapeo `<Origen>/<ruta>` → `ClientPath` del origen en la copia actual del Job; si el origen ya no existe en ningún Job, error).
- **Lo que ya existe**: sin `--overwrite`, se **salta** (anotado `exists`), salvo que tenga ya el mismo hash, que cuenta como restaurado. Con `--overwrite`, el fichero existente va a la **papelera del sistema** (`ITrashBin`); si no hay papelera disponible (unidad sin papelera, otro sistema de ficheros), se renombra a `<nombre>.dc-replaced-<aaaammdd-hhmmss>` junto al original y se anota: nunca se pierde el fichero reemplazado **(decisión local)**.
- `--dry-run`: muestra lo que haría (restaurados, saltados, sobrescritos) sin escribir.

**Escritura segura** (decisión local, amenazas de §14):
1. Cada segmento del nombre del servidor se **sanea** para el sistema local con las reglas del ZIP de E5 ([storage.md §12.5](storage.md#125-descarga-de-carpetas-en-zip)): en Windows se sustituyen por `_` `\ / : * ? " < > |` y los de control, se quitan puntos y espacios finales y se antepone `_` a los nombres reservados (`CON`, `NUL`, `COM1`…); en Linux solo `/` y NUL (que el servidor ya prohíbe). `.` y `..` nunca son nombres válidos. Dos nombres que colisionan tras sanear reciben ` (n)`. Todo cambio de nombre se anota.
2. La ruta final se calcula con `Path.GetFullPath` y se comprueba que **empieza por la carpeta destino** seguida de un separador; si no, el elemento se rechaza (`path_outside_destination`) y se audita en el log como posible ataque.
3. Ninguna carpeta entre la carpeta destino y el fichero puede ser un enlace simbólico, *junction* o punto de montaje (`IsReparsePointOrSymlinkAsync` en cada nivel, también las que ya existían): si lo es, el elemento se rechaza (`reparse_point_in_path`). Las carpetas se crean sin seguir enlaces.
4. El contenido se descarga a un **temporal en la misma carpeta**, se verifica que su SHA-256 es el de la Versión (si no, se reintenta una vez y después `hash_mismatch`), se fija su `mtime` a la `SourceMTime` de la Versión ([Q102](../research/04-handoff-especificador.md#preguntas-abiertas)) y se mueve al nombre final de forma atómica (`CommitTempAsync`; con `replace` solo si se movió antes el existente a la papelera). Un corte deja como mucho el temporal, que se borra en la siguiente ejecución.
5. **Índice**: si la ruta restaurada está dentro de un origen de un Job, se actualiza su `IndexEntry` con el tamaño, el `mtime` y el hash **solo si** el hash coincide con la **Versión actual** del servidor (lo restaurado ya está en el servidor: `Confirmed`). Si es una Versión anterior, el índice no se toca y el siguiente backup lo envía como cambio (normalmente `link`, que E2 guarda como no actual por su fecha) ([Q102](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Reanudable**: la orden guarda su plan en `RestoreItem`; si se interrumpe, `restore` con los mismos argumentos continúa (lo hecho se reconoce por el hash).
- **Límites**: como mucho 4 descargas a la vez y el límite de peticiones de restauración del servidor (§13); páginas de 1000 entradas.
- **Qué no se restaura**: Nodos en la papelera ([Q103](../research/04-handoff-especificador.md#preguntas-abiertas): se restauran antes desde la PWA), ni nada fuera de los `DeviceRoot` del Dispositivo (`404`). Los permisos y atributos extendidos no se guardaron, así que no se restauran.

## 10. Actualización y compatibilidad

Decisión del usuario: como el APK de ADR-0010; el servidor sirve los instaladores de la versión compatible y el agente avisa; no hay autoactualización.
- El agente envía su versión en cada petición del protocolo con la cabecera `DeviceCloud-Agent: devicecloud-agent-pc/<versión> (<windows|linux>; <x64|arm64>)` ([protocolo-backup.md §8.2](protocolo-backup.md#82-versión-del-agente)).
- Al arrancar y cada `UpdateCheckInterval` (24 h, **propuesta local**) consulta `GET /api/agent-releases` ([backup.md §15.3](backup.md#153-catálogo-de-versiones-y-paquetes-del-agente)). Si la versión publicada para su plataforma es mayor que la suya (SemVer), deja un `StatusNote` «Hay una versión nueva (x.y.z): descárgala desde la PWA (Dispositivos → Instalar el agente)» y lo escribe en el log una vez al día. La PWA lo muestra con los datos que guarda el servidor (`updateAvailable`).
- **`426 protocol_unsupported`** en cualquier petición: el agente **deja de sincronizar** (no abre Ejecuciones ni sube), deja un `StatusNote` de error con `minimum`/`current` y sigue consultando solo el catálogo de versiones (que no exige la cabecera de protocolo) para poder decir qué versión instalar. Código de salida 5 en el CLI.
- El agente **no descarga ni ejecuta** instaladores. La integridad la comprueba el usuario o el instalador: la PWA muestra el SHA-256 y el `install.sh` de Linux comprueba el que le pasa el usuario (`--sha256`, §11.2); la firma de los paquetes es [Q98](../research/04-handoff-especificador.md#preguntas-abiertas).

## 11. Instalación y arranque

### 11.1 Windows (MSI por usuario)

- **MSI por usuario sin administrador** (WiX, `Scope="perUser"`), versión de WiX fijada en `Directory.Packages.props` o en la herramienta local ([Q94](../research/04-handoff-especificador.md#preguntas-abiertas)). Instala en `%LOCALAPPDATA%\Programs\DeviceCloud Agent\` y añade esa carpeta al `PATH` del usuario.
- Diálogo opcional «Conectar con el servidor» con URL y código: la propiedad del código se marca como oculta (`Hidden="yes"`, `MsiHiddenProperties`) para que **no aparezca en el log del instalador**; al final ejecuta `devicecloud-agent link` y, si falla, muestra el mensaje y termina la instalación igualmente (se puede vincular después).
- Acción final: `devicecloud-agent startup enable` (tarea programada oculta, §2.4) y arranque del proceso en segundo plano.
- **Actualizar**: instalar el MSI nuevo encima (*major upgrade*): para el proceso en segundo plano (orden de parada por la cola de órdenes y espera de hasta 30 s a un punto seguro), sustituye los binarios y lo vuelve a arrancar. El estado y la credencial no se tocan.
- **Desinstalar**: para el proceso, quita la tarea y los binarios; **conserva** el estado y la credencial (por si se reinstala), salvo que se marque «Borrar también los datos del agente», que ejecuta antes `unlink` **(decisión local)**.

### 11.2 Linux (`.deb` y `tar.gz`)

- **`.deb`** (`amd64`): binario autocontenido en `/opt/devicecloud-agent/`, enlace `/usr/bin/devicecloud-agent`, unidad de usuario en `/usr/lib/systemd/user/devicecloud-agent.service` (no se activa para nadie al instalar). Cada usuario la activa con `devicecloud-agent startup enable` (que hace `systemctl --user enable --now`) **(decisión local)**.
- **`tar.gz`** (`linux-x64`) con `install.sh` **sin root**: copia a `~/.local/share/devicecloud-agent/`, enlace en `~/.local/bin/`, unidad en `~/.config/systemd/user/`, `enable --now`; `--linger` ejecuta `loginctl enable-linger "$USER"` (si el sistema lo permite); `--server <url> --code <código>` vincula; `--sha256 <hash>` comprueba antes de instalar que el `tar.gz` tiene el SHA-256 que muestra la PWA (copiado de `/devices/install`; el script no tiene sesión para consultar el catálogo, Q97); `--uninstall` lo quita (conserva los datos salvo `--purge`, que ejecuta antes `unlink`).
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

## 13. Reloj, red y servidor

- **Reloj desajustado**: el agente compara su reloj con `serverTime` de la respuesta de Jobs; si difiere más de `ClockSkewWarning` (5 min, **propuesta local**), deja un `StatusNote` y lo escribe en el log. No corrige nada: los `mtime` se envían tal cual (el servidor anota los futuros), el prefiltro compara por igualdad (§4.4) y la caducidad del access token se mide con el reloj monotónico desde que se recibe (`expires_in`), nunca con `exp` frente al reloj local. Un salto del reloj de pared de más de 5 min (detectado frente al monotónico) recalcula la siguiente Ejecución de la pauta sin disparar Ejecuciones de golpe.
- **DoS al servidor por un agente defectuoso** (decisión local, sobre los límites de E4):
  - Presupuesto propio: como mucho el 80 % de `requestsPerMinute` en `/api/backup/*` y de `tusRequestsPerMinute` en tus y `/api/uploads/*`, con un limitador en el canal HTTP.
  - `429` y `503`: espera `Retry-After` (como mínimo) y no reintenta antes. Sin `Retry-After`, espera exponencial con *jitter* (2 s, 4 s… hasta 5 min).
  - Errores de red: la misma espera; tras `MaxConsecutiveFailures` (10) seguidos, deja el Job hasta la siguiente consulta de Jobs.
  - Nunca más de una Ejecución abierta a la vez (§4.1) ni más de las 10 diarias del servidor (`429 run_limit_exceeded` se respeta hasta `Retry-After`).
  - `426`: deja de sincronizar (§10). `401`/`invalid_grant`: deja de llamar (§7.2).
- **Varias URL** (ADR-0018): el agente prueba la URL principal y, ante error de red (no ante un error HTTP), las alternativas por orden; recuerda la última que funcionó.

## 14. Seguridad

| Amenaza | Mitigación |
|---|---|
| Otro usuario del mismo PC lee la credencial | DPAPI de usuario (Windows); 0600 en carpeta 0700 (Linux); comprobación de permisos al arrancar y negativa a arrancar si son inseguros y no se pueden corregir (§3.1) |
| El agente copia ficheros de otra cuenta del PC | Corre como el usuario (ADR-0031): solo lee lo que el sistema le deja; se niega a correr como `root`/`SYSTEM`/administrador elevado salvo `--allow-privileged` (§3.1) **(decisión local)** |
| Credencial en logs, trazas o salida | Redacción en el canal HTTP y en el proveedor de log; el código de vinculación nunca se escribe; tests que buscan los secretos en los logs (0215) |
| Dos instancias del agente para el mismo usuario | Bloqueo de instancia (§8.2); solo el propietario refresca |
| Corte entre recibir y guardar el refresh rotado | Persistir antes de usar, escritura atómica y durable; si se pierde, `relink_required` y revinculación (§7.2) |
| Borrados propagados por un origen no montado, renombrado, cambiado o vacío | Sonda de la raíz, identidad de la raíz, línea base, escaneo completo y comprobación final con `stat` (§4.7); umbral de borrado masivo del servidor |
| Índice perdido o corrupto | Reconstrucción sin línea base: nunca propaga borrados (§3.3) |
| Enlaces simbólicos o *junctions* que sacan el escaneo del origen | No se siguen (§4.2) |
| Path traversal o escritura fuera de la carpeta destino al restaurar | Nombres saneados, comprobación del prefijo tras `GetFullPath`, ningún enlace en la ruta, temporal en la misma carpeta y movimiento atómico (§9) |
| Sobrescribir datos del usuario al restaurar | Por defecto no sobrescribe; con `--overwrite`, papelera o copia renombrada (§9) |
| Contenido restaurado alterado en tránsito o en el servidor | SHA-256 verificado contra la Versión antes de mover al nombre final (§9) |
| Instalador o paquete falsificado | Paquetes solo desde el servidor por TLS, SHA-256 publicado en el catálogo y mostrado en la PWA; `install.sh --sha256`; firma: [Q98](../research/04-handoff-especificador.md#preguntas-abiertas) |
| Servidor suplantado (TLS) | Solo `https`; validación del sistema más, opcionalmente, una CA propia por servidor (`--ca-cert`); sin opción para desactivar la validación (§7.1) |
| Agente defectuoso que satura el servidor | Presupuesto propio por debajo de los límites, `Retry-After`, *backoff*, parada ante `426` y `401` (§13); los límites de E4 en el servidor siguen siendo la defensa |
| Credencial robada que lee el resto de Espacios | Restauración limitada a sus `DeviceRoot` (ADR-0032); sin acciones sensibles (Q49) |
| Fichero de órdenes manipulado por otro usuario | `state.db` y `commands.signal` en la carpeta privada del usuario (§3.1) |

## 15. Ajustes del agente

Del agente, en `appsettings.json` junto al binario (no los cambia la PWA) **(propuestas locales)**: `JobsPollInterval` 5 min; `ConditionRecheckInterval` 60 s; `FullScanMaxAge` 24 h; `HashParallelism` 1; `HashRereadAttempts` 3; `UploadChunkMaxBytes` 32 MiB; `TokenRequestTimeout` 4 s; `RequestTimeout` 100 s (los `PATCH`, sin límite total y con un tiempo máximo sin progreso de 60 s); `RateBudgetFraction` 0,8; `MaxConsecutiveFailures` 10; `UpdateCheckInterval` 24 h; `ClockSkewWarning` 5 min; `RestoreParallelism` 4; `Logging`: ficheros diarios en `logs/`, 10 MiB y 7 ficheros como mucho, nivel `Information`. Lo que manda el servidor (límites del protocolo, límite de ancho de banda) no se configura aquí.

**Log**: proveedor propio de ficheros sobre `Microsoft.Extensions.Logging` (sin dependencias nuevas, [Q94](../research/04-handoff-especificador.md#preguntas-abiertas)) más la consola (que en Linux recoge el *journal* de systemd).

## 16. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Dominio y aplicación del agente | Filtros (tabla de patrones), prefiltro, salvaguardas de §4.7 (tabla de sondas y casos: extraíble no montado, punto de montaje vacío, raíz cambiada, índice reconstruido, directorio incompleto, filtro nuevo), máquina de fases de `LocalRun`, pauta (intervalo, cron con zona horaria y cambio de hora, recuperación única, salto de reloj), condiciones (`Unknown` = cumplida), saneado de nombres de la restauración (propiedad: ningún resultado sale del destino) | `tests/Unit/Agent` con fakes de los puertos |
| Contrato por puerto | Suites abstractas de `IFileSystem`, `ICredentialStore`, `IDeviceConditions`, `IStartupRegistration`, `IProcessEnvironment`, `ITrashBin` e `IChangeWatcher`; cada adaptador hereda y las pasa en su plataforma (Linux en la CI normal, Windows en el runner de Windows) | `tests/Contracts/Agent` |
| `DeviceCloud.Client` | Canal HTTP con un servidor falso (`HttpMessageHandler`): cabeceras, Problem Details, `Retry-After`, *backoff*, presupuesto, gracia del refresco y respuestas tardías descartadas; cliente tus contra la suite `TusServerContract` de E4 (0115) | `tests/Unit/Client`, `tests/Contracts` |
| Integración del agente | Estado SQLite real (migraciones, `quick_check`, reconstrucción), motor completo contra el servidor en proceso (`WebApplicationFactory` + PostgreSQL de Testcontainers) | `tests/Integration/Agent` |
| E2E en Linux (CI) | Agente real (adaptadores de Linux) contra la imagen del servidor en contenedor (Testcontainers): vincular, primera copia, incremental, borrados con `propagate` y masivos, cortes, `relink_required`, restauración, `426` | `tests/Agent.E2E` (issue 0212) |
| Windows (runner `windows-latest`) | DPAPI, rutas largas y `\\?\`, *junctions* y enlaces, ficheros bloqueados, marcadores de la nube (simulados con atributos), tarea programada sin administrador, papelera, MSI por usuario, con un servidor falso | `tests/Contracts/Agent`, `tests/Agent.Windows` (issue 0213) |
| Fallos | Muerte del proceso en cada fase, corte entre recibir y guardar el refresh, dos instancias, base corrupta (issue 0214) | `tests/Integration/Agent` |
| Seguridad | Restauración con nombres hostiles, enlaces en el destino, permisos de la credencial, secretos en logs, paquete con hash distinto, respeto de `Retry-After` (issue 0215) | `tests/Integration/Agent`, `tests/Agent.E2E` |
| Arquitectura | Reglas de §2.2 | `tests/Architecture.Tests` |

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
| Autorización: sin cambios (análisis) | [authorization.md §15](authorization.md#15-ampliaciones-de-e6) | - |
| Pantallas: instalar el agente, versión y límite de subida | [pwa.md §14](pwa.md#14-ampliaciones-de-e6) | 0210, 0211 |

## 18. Dependencias y preguntas abiertas

| Pregunta | Efecto en E6 (propuesta conservadora aplicada) |
|---|---|
| [Q94](../research/04-handoff-especificador.md#preguntas-abiertas) | Dependencias: `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData` y WiX; CLI, *glob* y log sin dependencias (0186, 0192, 0195, 0207) |
| [Q95](../research/04-handoff-especificador.md#preguntas-abiertas) | Cliente tus propio en `DeviceCloud.Client` (0190) |
| [Q96](../research/04-handoff-especificador.md#preguntas-abiertas) | Si la tarea al iniciar sesión exige administrador, clave `Run` de `HKCU` (0195, 0207) |
| [Q97](../research/04-handoff-especificador.md#preguntas-abiertas) | Descarga de paquetes solo con sesión (0181, 0210) |
| [Q98](../research/04-handoff-especificador.md#preguntas-abiertas) | Sin firma de paquetes en el MVP; SHA-256 publicado (0209) |
| [Q99](../research/04-handoff-especificador.md#preguntas-abiertas) | Paquetes dentro de la imagen del servidor (0209) |
| [Q100](../research/04-handoff-especificador.md#preguntas-abiertas) | Unidades de red omitidas por el agente; el servidor sigue aceptando UNC (0197) |
| [Q101](../research/04-handoff-especificador.md#preguntas-abiertas) | `unlink` deja el Dispositivo en `relink_required`; `--revoke` lo revoca (0182, 0203) |
| [Q102](../research/04-handoff-especificador.md#preguntas-abiertas) | Lo restaurado conserva su fecha original (0204) |
| [Q103](../research/04-handoff-especificador.md#preguntas-abiertas) | No se restaura desde la papelera (0183, 0184) |
| [Q104](../research/04-handoff-especificador.md#preguntas-abiertas) | Sin selector de carpetas del Dispositivo en E6 |
