# Instalador de Windows (MSI por usuario)

Se instala sin permisos de administrador en `%LOCALAPPDATA%\Programs\DeviceCloud Agent\` y solo para el usuario que lo ejecuta.

## Instalar

Abre el `.msi` y rellena la dirección del servidor y el código de vinculación, o déjalos vacíos y vincula más tarde en una terminal nueva con `devicecloud-agent link <url>`.

Sin interfaz:

```
msiexec /i devicecloud-agent-<versión>-x64.msi /qn SERVERURL=https://cloud.casa LINKCODE=XXXX-XXXX
```

El código no queda en el registro del instalador, pero en esta forma **sí está en la línea de órdenes de `msiexec`** mientras se ejecuta, y en el historial de tu terminal. Otros procesos de tu mismo usuario pueden verlo. Es de un solo uso y caduca; si te preocupa, instala sin `LINKCODE` y usa `devicecloud-agent link`, que lo pide sin mostrarlo.

En Windows **Server**, un usuario estándar no puede instalar paquetes por usuario salvo que un administrador lo permita (directiva «Desactivar Windows Installer» en «Nunca»); si no, `msiexec` termina con el error 1625. En Windows de escritorio está permitido, salvo que la organización lo haya cambiado.

## Actualizar y desinstalar

Instalar una versión más nueva detiene el agente, sustituye los binarios y lo vuelve a arrancar si estaba en marcha; la credencial, el estado y el índice se conservan. Instalar una versión anterior se rechaza. Windows Installer solo compara tres números: `1.5.0-rc.1` y `1.5.0` se sustituyen entre sí en cualquier orden, así que instalar la prerelease encima de la versión final no se rechaza. Si el agente no se detiene, la operación se cancela sin cambiar nada. La versión anterior se quita dentro de la misma transacción: si la actualización falla, vuelve a quedar instalada y vinculada, y el agente se arranca de nuevo si estaba en marcha. Si la operación se interrumpe justo después de detenerlo, antes de empezar a cambiar nada (por ejemplo, por falta de espacio), queda parado hasta el siguiente inicio de sesión.

Desinstalar quita los binarios, la entrada del `PATH` y el arranque al iniciar sesión. Conserva la credencial y el estado (`%LOCALAPPDATA%\DeviceCloud\Agent`), salvo que se pida borrarlos.

Al desinstalar con interfaz (también desde «Aplicaciones») se pregunta «¿Borrar también los datos del agente?», con «No» por defecto. En silencio, `msiexec /x <msi> /qn PURGEDATA=1` los borra; sin la propiedad se conservan. Antes de quitar nada se ejecuta `devicecloud-agent unlink`: si falla (por ejemplo, sin conexión) la desinstalación se cancela entera; ejecuta `devicecloud-agent unlink --local-only` y repite, o desinstala con `PURGEDATA=0`. Tus ficheros no se tocan y al actualizar nunca se borra nada.

## Construir

En Windows, con el SDK de .NET 10:

```
./installers/windows/build-msi.ps1 -Version 1.5.0 -Output artifacts/msi -PublicKey <clave pública minisign>
./installers/windows/build-msi.ps1 -Version 1.5.0 -Output artifacts/msi -TestBuild
```

Una construcción de pruebas lleva `-test` en el nombre y no confía en ninguna clave. La clave privada no está ni debe estar en el repositorio.

WiX 5.0.2 es una herramienta local (`.config/dotnet-tools.json`) con licencia MS-RL. No subas a la 6 o posterior sin decidirlo antes: usar sus binarios supone aceptar el acuerdo de la cuota de mantenimiento de código abierto (`OSMFEULA.txt` del paquete), que obliga a pagar a quien genera ingresos con el software.

## Probar

`test-msi.ps1` instala, actualiza y desinstala el MSI con dos usuarios estándar temporales contra `fake-server.ps1` en *loopback*. Crea usuarios locales: ejecútalo solo en una máquina desechable, como administrador. En la CI es el job `windows-msi`, que puede lanzarse solo:

```
gh workflow run ci.yml --ref <rama> -f only_msi=true
```

La clave pública de las releases está en `installers/agent-signing-key.pub`; cómo se configura, se firma y se comprueba una descarga, en [release-signing.md](../../docs/setup/release-signing.md).
