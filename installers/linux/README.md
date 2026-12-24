# Agente de Device Cloud para Linux (x86-64)

Hay dos paquetes: `devicecloud-agent_<versión>_amd64.deb` (Debian y Ubuntu, se instala con `sudo`) y
`devicecloud-agent-<versión>-linux-x64.tar.gz` (sin `root`, solo para tu usuario).

## Verifica la firma antes de extraer o instalar

Descarga el paquete y su fichero `.minisig`, y comprueba la firma con la clave pública del proyecto (la muestran la
página de instalación de la PWA y la documentación del despliegue):

```sh
minisign -Vm devicecloud-agent-<versión>-linux-x64.tar.gz -P <clave pública>
```

No sigas si no dice que la firma es correcta. El SHA-256 que muestra la PWA solo detecta una descarga dañada: **no**
demuestra quién hizo el paquete. El script de instalación va dentro del paquete y no puede verificarse a sí mismo.

## Instalar con el `.deb`

```sh
sudo apt install ./devicecloud-agent_<versión>_amd64.deb
devicecloud-agent link https://tu-servidor      # pide el código de vinculación
devicecloud-agent startup enable                # cada usuario activa el suyo
```

Desinstalar (`sudo apt remove devicecloud-agent`) no borra la credencial ni el estado de nadie. Antes, cada usuario
puede ejecutar `devicecloud-agent startup disable` o, para
desvincular el equipo y borrar sus datos, `devicecloud-agent unlink --disable-startup`. Tras actualizar el paquete, reinicia el agente con
`systemctl --user restart devicecloud-agent`.

## Instalar con el `tar.gz`

```sh
tar -xzf devicecloud-agent-<versión>-linux-x64.tar.gz
cd devicecloud-agent-<versión>-linux-x64
./install.sh --server https://tu-servidor
```

- El código de vinculación se escribe cuando lo pide. No lo pases como argumento, en una variable ni en un fichero.
- `--linger` mantiene el agente en marcha sin tu sesión abierta, si el sistema lo permite.
- Queda en `~/.local/share/devicecloud-agent/`, con un enlace en `~/.local/bin/`.

Actualizar (deja el paquete nuevo y su `.minisig` juntos; hace falta `minisign`):

```sh
~/.local/share/devicecloud-agent/current/install.sh --upgrade ~/Descargas/devicecloud-agent-<versión>-linux-x64.tar.gz
```

Si el paquete es anterior al instalado se rechaza; `--allow-downgrade` lo fuerza. Lo mismo ocurre al ejecutar el `install.sh`
de un paquete antiguo sobre una instalación más nueva (`./install.sh --allow-downgrade`).

Desinstalar, conservando la credencial y el estado:

```sh
~/.local/share/devicecloud-agent/current/install.sh --uninstall
```

Con `--uninstall --purge` antes se ejecuta `devicecloud-agent unlink`: desvincula el equipo y borra la credencial y el
estado. Tus ficheros (carpetas de origen y lo restaurado) no se tocan. Si no se puede desvincular (por ejemplo, sin
conexión) no se desinstala nada: ejecuta `devicecloud-agent unlink --local-only` y repite, o desinstala sin `--purge`.

## Sin systemd de usuario

El agente no arranca solo. Lánzalo a mano (o desde el arranque de tu escritorio) con:

```sh
devicecloud-agent run --background
```

La clave pública de las releases está en `installers/agent-signing-key.pub`; cómo se configura, se firma y se comprueba una descarga, en [release-signing.md](../../docs/setup/release-signing.md).
