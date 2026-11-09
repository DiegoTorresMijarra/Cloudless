# Prompt de arranque — Épica E6 Agente PC

Registro de cómo se especificó la épica E6. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-06` creada desde `origin/master` con la Fase 0, E1–E5 y las resoluciones de preguntas abiertas hasta Q93 (PR #13) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-09) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto, aplicada de forma provisional (Q94–Q104). La sesión creó [ADR-0031](../adr/0031-agente-pc-como-proceso-del-usuario.md) (agente PC como proceso del usuario, que **sustituye** a [ADR-0011](../adr/0011-agente-pc-worker-service.md): solo cambió la línea de estado de este) y [ADR-0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) (restauración limitada a los `DeviceRoot`), los documentos [agente-pc.md](../modules/agente-pc.md) y [cliente-dotnet.md](../modules/cliente-dotnet.md), la sección 8 del [protocolo](../modules/protocolo-backup.md#8-ampliaciones-de-e6), las secciones «Ampliaciones de E6» de los módulos de servidor y de la PWA y los issues 0179–0216. La implementación la hace el usuario en local con [implementacion-local-e6.md](implementacion-local-e6.md). En la revisión independiente del PR #14 el usuario decidió U1–U4 (API REST cerrada a las Sesiones `Device`, papelera en solo lectura en `restore`, firma minisign y reconciliación del índice) y se añadieron los issues 0217–0220; el detalle está en la descripción del PR.

---

Vamos a especificar **solo la épica E6 «Agente PC»** de Device Cloud (`C:\Users\diego\Develop\Cloudless`). Es una sesión de especificación: documentación, issues y ADRs nuevos, sin código de negocio. El usuario no está disponible durante tu trabajo. Lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta, con su propuesta por defecto (la conservadora). No pidas confirmación; termina el trabajo.

**Rama y Git**
- Haz `git fetch origin master` y crea la rama `epica-06` desde `origin/master`. El último commit es 2481e56; E0–E5 y las preguntas hasta Q93 están integrados.
- Push normal; nunca force push ni reset remoto. **No uses `git add -A` ni `git add .`**: añade solo los ficheros que hayas tocado, porque hay una carpeta `.claude/worktrees/` sin seguimiento que no debe entrar.
- Commits en Conventional Commits, en inglés, agrupados por tema y con push tras cada uno. Termina cada mensaje con la línea `Co-Authored-By` de atribución.
- Abre el PR hacia `master` con `gh pr create`. El cuerpo va en español, con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*, y termina con la línea de atribución de Claude Code.
- Edita solo con la herramienta Edit, no con regex de shell. Después de tocar la tabla del handoff, comprueba con un script que sigue contigua, sin filas duplicadas y con el H1 intacto.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` (las filas de E6 y su dependencia) y la tabla de preguntas del handoff. La siguiente pregunta libre es la **Q94**, el siguiente issue el **0179** y el siguiente ADR el **0031**.
2. Requisitos, arquitectura (§2 con `DeviceCloud.Client` y `DeviceCloud.Agent.Pc`, §5.1) y glosario.
3. ADRs 0002, 0008, 0010, **0011** (Propuesto), 0012, **0013**, 0017, 0018, 0019, 0020, 0022, 0026, 0028 y 0030.
4. `docs/modules/protocolo-backup.md` (el contrato con el agente), `backup.md`, `ingest.md` e `identity.md`: §6.5 (refresh rotatorio, la gracia de 10 s de las Sesiones `Device` y la regla de descartar la respuesta de un refresh cancelado por timeout) y §6.6 (vinculación, revinculación y `relink_required`). Lee también `storage.md` (descarga de contenido, Versiones, `DeviceRoot`) y `authorization.md` (límites del Dispositivo, regla 3, `IDeviceReachContributor`).
5. Issues 0028, 0029, 0034, 0037, 0054, 0100–0135 (sobre todo 0110, la lectura de Jobs por el agente, y 0115, el cliente tus de pruebas) y los de E5 que tocan Jobs (0148, 0169–0171).
6. Plantilla de issue, `issues/README.md`, y como estilo `docs/prompts/epica-04.md`, `epica-05.md` e `implementacion-local-e5.md`.

**Decisiones del usuario para E6** (entrevista del 2026-11-09; se aplican tal cual)

| Tema | Decisión |
|---|---|
| Alcance | `DeviceCloud.Client` (cliente .NET del protocolo de backup de E4: manifiestos, Ejecuciones, Jobs y cliente tus, sobre los DTOs de `Shared/DeviceCloud.Contracts`) y `DeviceCloud.Agent.Pc` (Worker Service .NET 10 en Windows y Linux). Incluye el motor de backup del agente según ADR-0013: escaneo de orígenes como fuente de verdad, `FileSystemWatcher` solo como acelerador, índice local en SQLite, prefiltro (tamaño, mtime) y SHA-256 en streaming. También aplica la pauta, los filtros y el `DeleteMode` de los Jobs que lee por *pull*, sin abrir puertos |
| Ejecución | **Proceso del usuario, no servicio del sistema.** En Windows se arranca al iniciar sesión con una tarea programada oculta; en Linux, como unidad `systemd --user`, con `linger` opcional. Solo lee lo que puede leer ese usuario: así el Dispositivo de un usuario no puede copiar ficheros de otra cuenta del mismo PC. Sin sesión iniciada no hay backup en Windows (se acepta). Varios usuarios en un mismo PC tienen cada uno su agente y su Dispositivo. Como cambia ADR-0011 («Windows Service / systemd del sistema»), va en un **ADR nuevo** que lo precisa o sustituye en ese punto; decide tú si ADR-0011 pasa a `Aceptado` con la precisión, sin editar la decisión (solo la línea de estado, como se hizo con 0004 y 0021) |
| Vinculación y control | **CLI**: `devicecloud-agent link <url> <código>`, `status`, `unlink`, `run-now` y `restore`. El instalador puede pedir la URL y el código. El estado completo se ve en la PWA. No hay UI local ni puerto local |
| Secretos | Credencial y refresh token cifrados con **DPAPI del usuario** en Windows; en Linux, un fichero con permisos **0600** en `~/.config` (o `$XDG_CONFIG_HOME`). Aplica la regla de identity.md §6.5: descartar la respuesta de un refresh cancelado por timeout y reintentar con el mismo refresh dentro de la gracia. Maneja la persistencia atómica del refresh rotado (que un corte entre recibirlo y guardarlo no deje al agente sin credencial; si pasa, `relink_required` y el flujo de revinculación de Q34/Q69) |
| Ficheros bloqueados | Se omiten con una incidencia por entrada en el informe y se reintentan en la siguiente Ejecución. Sin VSS ni instantáneas en el MVP. Un fichero que cambia mientras se lee se trata igual que el `hash_mismatch` de E4 |
| Instaladores | **MSI por usuario sin admin** (WiX) en Windows; `.deb` y `tar.gz` con script de instalación en Linux. Binario .NET autocontenido. winget y `.rpm` quedan para después |
| Actualización | Como el APK de ADR-0010: el servidor sirve los instaladores de la versión compatible y el agente avisa en `status`, en el log y en la PWA si hay versión nueva o si el protocolo deja de ser compatible (`426`). La instalación la hace el usuario; no hay autoactualización. Hace falta el lado servidor: publicar los paquetes, que el agente informe de su versión y que la PWA lo muestre. Especifícalo |
| Condiciones de la pauta | «Solo Wi-Fi» = conexión no medida (Ethernet o Wi-Fi no medida); «solo cargando» = enchufado a la corriente. Si el sistema no da el dato, la condición se considera cumplida |
| Recursos | CPU y E/S siempre en **baja prioridad**. **Límite de ancho de banda de subida opcional por Dispositivo**, configurable desde la PWA (lado servidor y pantalla: especifícalos, como ampliación de Identity, Backup o Settings, según encaje) |
| Restaurar | **Sí, por CLI** (`restore`), **solo desde los `DeviceRoot` de ese Dispositivo**, de cualquier Versión. Una credencial de Dispositivo robada no da acceso al resto de Espacios del usuario. Revisa si la autorización actual del Dispositivo (regla 3 de E3, scopes de la Sesión `Device`) ya lo permite y lo limita así; si no, especifica el cambio. **No sobrescribe por defecto**: restaura en una carpeta nueva o salta lo que existe; `--overwrite` explícito mueve el fichero reemplazado a la papelera del sistema si es posible. Lo restaurado no cuenta como cambio para el backup si el hash coincide (actualiza el índice). Las descargas usan la API de contenido con la Sesión del Dispositivo (comprueba cómo encaja con los tickets de descarga de E5, que son para la PWA) |
| Export y iCloud | **Fuera de E6.** El export a disco lo especifica E10 y la importación de iCloud, su épica. El agente queda preparado (módulos separados) |
| Orígenes | Discos locales y extraíbles. Un extraíble no montado se omite con `client_source_not_found` y **nunca** se propagan sus borrados; lo mismo con cualquier origen que no exista o esté vacío de forma sospechosa (por ejemplo, la raíz de un punto de montaje vacío). Las unidades de red quedan fuera del MVP. Normalización de rutas Windows (mayúsculas, separadores, rutas largas `\\?\`) frente a las reglas de E4 |
| Tests | Integración de extremo a extremo en **Linux en CI** contra el servidor en contenedor (Testcontainers), y en un **runner de Windows** los tests de lo específico (DPAPI, rutas, tarea programada, ficheros bloqueados) con un servidor falso. Suite de contrato para los puertos de plataforma (ADR-0017) |

**Entregables**
- `docs/modules/agente-pc.md`: arquitectura hexagonal del agente (puertos de plataforma: sistema de ficheros, secretos, energía y red, programador, instalación), motor de backup, índice, CLI, restauración, actualización, recuperación tras fallos y seguridad. Si conviene, añade un documento de `DeviceCloud.Client`.
- Ampliaciones del servidor en los documentos de su módulo, en una sección «E6».
- Issues en `issues/06-agente-pc/` desde el 0179:
  - tamaño S o M;
  - Gherkin con escenarios de error y de permiso denegado;
  - dependencias solo a números menores y existentes, sin ciclos;
  - escenarios ejecutables.
- ADRs nuevos desde el 0031, en la tabla de `docs/README.md`.
- Este prompt como registro en `docs/prompts/epica-06.md`, con un párrafo de contexto como en `epica-05.md`.
- `docs/prompts/implementacion-local-e6.md`, con fases y cierre transitivo calculado por script.
- Preguntas desde la Q94.
- `docs/README.md`, `issues/README.md`, `docs/roadmap.md` y el handoff al día.

**Restricciones**
- No edites ADRs existentes: solo puedes cambiar la línea de estado de ADR-0011 si lo justificas. `git diff origin/master -- docs/adr` solo puede mostrar ADRs nuevos y esa línea.
- No especifiques E7 (Android) ni épicas posteriores; sí lo que `DeviceCloud.Client` deja reutilizable.
- No escribas código de negocio.
- Usa el vocabulario del glosario y nunca la palabra inglesa del motor S3 para referirte a un Espacio.
- Marca las cifras propias como «propuesta local» y las decisiones no dadas como «Decisiones tomadas por el agente».
- Atiende a la seguridad, la concurrencia y la pérdida de datos:
  - borrados propagados por un origen no montado, renombrado o vacío;
  - índice SQLite corrupto o perdido (rehacerlo sin propagar borrados);
  - reloj del PC desajustado;
  - dos instancias del agente para el mismo usuario;
  - corte de luz a mitad de Ejecución o de rotación del refresh;
  - restaurar con path traversal o escribir fuera de la carpeta destino;
  - enlaces simbólicos y *junctions* en Windows (E4: no se siguen);
  - credenciales legibles por otros usuarios del PC;
  - un instalador o paquete de actualización falsificado (integridad: hash publicado por el servidor, firma si procede);
  - DoS al servidor por un agente defectuoso (respetar `Retry-After` y los límites de E4).

**Verificación con scripts propios**
- Enlaces y anclas.
- Las 7 secciones de cada issue nuevo y sus tamaños.
- Dependencias sin ciclos.
- Tabla de `issues/README.md`.
- Cierres de fases de `implementacion-local-e6.md`.
- `docs/adr` solo con lo permitido.
- Integridad de la tabla del handoff.
- Ninguna línea añadida con la palabra prohibida.
- Árbol limpio y subido, con el diff solo dentro de `docs/` e `issues/`.

Al terminar, responde con la URL del PR, el SHA de la cabeza, la lista de issues y ADRs nuevos, las preguntas abiertas nuevas y las decisiones tomadas por ti.
