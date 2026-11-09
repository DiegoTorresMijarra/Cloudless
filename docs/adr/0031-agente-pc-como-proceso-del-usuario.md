# ADR-0031: Agente PC como proceso del usuario, con CLI e instaladores por usuario

- Estado: Aceptado
- Fecha: 2026-11-09
- Sustituye a [ADR-0011](0011-agente-pc-worker-service.md)

## Contexto y problema
[ADR-0011](0011-agente-pc-worker-service.md) decidió un agente PC .NET 10 Worker Service con `UseWindowsService()` y `UseSystemd()`, es decir, un **servicio del sistema** en Windows y en Linux, con la consecuencia de necesitar en Windows «una cuenta de servicio con acceso a las carpetas del usuario». También fijó el empaquetado (MSI/winget, `.deb`/`.rpm` con unidad systemd) y que el agente haría el export a disco y leería la carpeta de iCloud.

En la entrevista de E6 (2026-11-09) el usuario cambió el modelo de ejecución: el agente es un **proceso del usuario**, no un servicio del sistema. Un servicio con una cuenta privilegiada podría leer los ficheros de todas las cuentas del PC, de modo que el Dispositivo de un usuario podría copiar ficheros de otro usuario del mismo equipo. Además concretó el control (CLI, sin UI ni puerto local), los secretos, los instaladores y la actualización.

Como cambia una parte central de ADR-0011 (cómo y con qué identidad corre el agente) y su empaquetado, y un ADR aceptado o propuesto no se edita para cambiar su decisión, este ADR **sustituye** a ADR-0011 y recoge su decisión completa, con lo que se mantiene y lo que cambia.

## Opciones consideradas
- **A.** Servicio del sistema (ADR-0011): `LocalSystem` o una cuenta de servicio en Windows, unidad de systemd del sistema en Linux.
- **B. Proceso del usuario**: tarea programada oculta al iniciar sesión en Windows; unidad `systemd --user` en Linux, con `linger` opcional.
- **C.** Proceso del usuario arrancado por la PWA o por un icono de bandeja.

## Decisión
**Opción B.** Se mantiene de ADR-0011:
- Un binario .NET 10 basado en el *Generic Host* de .NET (Worker Service), para Windows y Linux, que reutiliza `DeviceCloud.Client` (protocolo, manifiestos, cliente tus) y `Shared/DeviceCloud.Contracts`.
- Detección de cambios: **escaneo** de los orígenes como fuente de verdad y `FileSystemWatcher` solo como acelerador.
- **Índice local en SQLite**.
- Configuración por **pull** desde el servidor (Jobs editados en la PWA); el agente **no abre puertos**. Vinculación con el código que muestra la PWA.
- El agente PC hará el **export a disco externo conectado al PC** ([ADR-0019](0019-export-disco-externo.md)) y podrá leer la carpeta local de iCloud, pero **fuera de E6**: los especifican E10 y la épica de importación. El agente queda preparado con módulos separados.

Cambia respecto a ADR-0011:
- **Ejecución como el usuario**. En Windows, una **tarea programada oculta** que arranca al iniciar sesión el usuario y corre con su token; en Linux, una **unidad `systemd --user`**, con `loginctl enable-linger` opcional para que siga sin sesión iniciada. El agente solo lee lo que puede leer ese usuario. Sin sesión iniciada no hay backup en Windows (se acepta). Varios usuarios en un mismo PC tienen cada uno su agente, su estado y su Dispositivo. No se usan `UseWindowsService()` ni una cuenta de servicio.
- **Control por CLI**: `devicecloud-agent link <url> <código>`, `status`, `unlink`, `run-now` y `restore`. El instalador puede pedir la URL y el código. El estado completo se ve en la PWA. **Sin UI local ni puerto local** (tampoco HTTP en `localhost`): el CLI y el proceso en segundo plano se coordinan por el estado local del usuario ([agente-pc.md §8](../modules/agente-pc.md#8-cli)).
- **Secretos**: la credencial del Dispositivo (refresh token rotatorio) se guarda cifrada con **DPAPI del usuario** en Windows y, en Linux, en un fichero con permisos **0600** dentro de `$XDG_CONFIG_HOME` (o `~/.config`). La rotación del refresh se persiste de forma atómica; si aun así se pierde, el Dispositivo pasa a `relink_required` y se revincula sobre el mismo `Device` ([Q34](../research/04-handoff-especificador.md#preguntas-abiertas), [Q69](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Recursos**: CPU y E/S siempre en **baja prioridad**; límite de ancho de banda de subida opcional por Dispositivo, configurable desde la PWA.
- **Empaquetado**: **MSI por usuario sin permisos de administrador** (WiX) en Windows; **`.deb`** y **`tar.gz`** con script de instalación en Linux; binario .NET **autocontenido**. winget y `.rpm` quedan para después del MVP.
- **Actualización** como el APK de [ADR-0010](0010-agente-android-capacitor.md): el servidor publica los instaladores de la versión compatible con su SHA-256; el agente informa de su versión y avisa (en `status`, en el log y en la PWA) si hay versión nueva o si el protocolo deja de ser compatible (`426`). **No hay autoactualización**: instala el usuario.
- **Firma de los paquetes con minisign** (decisión del usuario U3, 2026-11-09, revisión del PR #14; resuelve [Q98](../research/04-handoff-especificador.md#preguntas-abiertas)): el MSI, el `.deb` y el `tar.gz` llevan su firma `.minisig`. La clave privada la custodia el usuario fuera del repositorio; la pública se publica en la página de instalación de la PWA y en la documentación, y queda fija en el `install.sh` (que verifica con la herramienta `minisign` los paquetes que se instalen después con `--upgrade`) y en el agente, que la muestra con `devicecloud-agent version` para compararla. El agente no verifica firmas él mismo: .NET no trae Ed25519 y hacerlo exigiría una dependencia criptográfica nueva **(decisión del agente)**. Las instrucciones piden verificar la firma **antes** de extraer o ejecutar. Authenticode en el MSI es opcional. El SHA-256 del catálogo solo detecta corrupción, no falsificación.
- **Restauración** por CLI desde los `DeviceRoot` del propio Dispositivo: [ADR-0032](0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md).

## Consecuencias
- Positivas:
  - El Dispositivo de un usuario no puede copiar ficheros de otra cuenta del mismo PC (salvo los que el sistema le deja leer).
  - Instalar no necesita administrador en Windows; en Linux, el `tar.gz` tampoco.
  - Sin puertos ni servicios privilegiados, la superficie de ataque local es la de un programa más del usuario.
- Negativas:
  - En Windows no hay backup sin sesión iniciada, ni de los ficheros de otros usuarios aunque se quiera (cada uno instala su agente).
  - Sin UI local, el usuario depende de la PWA y del CLI para ver el estado.
  - Sin autoactualización, un agente puede quedarse en una versión antigua hasta que el protocolo deje de admitirla (`426`).
  - Si Windows no permite registrar la tarea al inicio de sesión sin administrador, hace falta otra vía ([Q96](../research/04-handoff-especificador.md#preguntas-abiertas)).
  - Firmar exige custodiar la clave de minisign y verificar exige la herramienta `minisign` en el equipo del usuario.
- Implementación: [agente-pc.md](../modules/agente-pc.md), [cliente-dotnet.md](../modules/cliente-dotnet.md) e issues 0179–0220 ([06-agente-pc](../../issues/README.md#e6-agente-pc-06-agente-pc)).
