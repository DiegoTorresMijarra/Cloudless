#!/bin/sh
# Installs the Device Cloud agent for the current user, without root (issue 0208). See README.md.
set -eu
umask 077

# Replaced by build-packages.sh. It stays empty in a test build, which then refuses to upgrade.
public_key='@AGENT_SIGNING_PUBLIC_KEY@'
unit_name=devicecloud-agent.service

say() { printf '%s\n' "$*"; }
warn() { printf 'Aviso: %s\n' "$*" >&2; }
die() { printf 'Error: %s\n' "$*" >&2; exit 1; }

usage() {
  cat <<'USAGE'
Uso:
  ./install.sh [--server https://tu-servidor] [--linger] [--allow-downgrade]
                                                           instala (el código de vinculación se pide después)
  ./install.sh --upgrade <paquete.tar.gz> [--allow-downgrade]
  ./install.sh --uninstall                                 conserva la credencial y el estado
  ./install.sh --uninstall --purge                         desvincula y borra también los datos del agente
USAGE
}

action=install server="" linger=0 package="" downgrade=0 purge=0
while [ $# -gt 0 ]; do
  case $1 in
    --server)
      [ $# -ge 2 ] || die "--server necesita la dirección del servidor"
      server=$2
      case $server in *://*) ;; *) die "la dirección del servidor no es válida" ;; esac
      shift 2
      ;;
    --linger) linger=1; shift ;;
    --upgrade)
      [ $# -ge 2 ] || die "--upgrade necesita el fichero del paquete"
      action=upgrade package=$2
      shift 2
      ;;
    --allow-downgrade) downgrade=1; shift ;;
    --uninstall) action=uninstall; shift ;;
    --purge) purge=1; shift ;;
    -h | --help) usage; exit 0 ;;
    # The argument is not repeated: somebody may have typed the pairing code there.
    *) usage >&2; die "opción no reconocida (el código de vinculación nunca se pasa como argumento)" ;;
  esac
done

[ "$purge" = 0 ] || [ "$action" = uninstall ] || die "--purge solo se usa con --uninstall"

[ "$(id -u)" != 0 ] || die "no ejecutes este script como root: instala solo para tu usuario"
case ${HOME:-} in /*) ;; *) die "HOME no es una ruta absoluta" ;; esac

# The XDG specification says relative values are ignored.
data=$HOME/.local/share
case ${XDG_DATA_HOME:-} in /*) data=$XDG_DATA_HOME ;; esac
config=$HOME/.config
case ${XDG_CONFIG_HOME:-} in /*) config=$XDG_CONFIG_HOME ;; esac
root=$data/devicecloud-agent
link=$HOME/.local/bin/devicecloud-agent
units=$config/systemd/user
unit=$units/$unit_name
case $root in *[[:cntrl:]]*) die "la ruta de instalación tiene caracteres de control" ;; esac

user_systemctl() { timeout 60 systemctl --user "$@"; }
has_systemd() { command -v systemctl >/dev/null 2>&1 && user_systemctl show --property=Version >/dev/null 2>&1; }

lock() {
  mkdir -p "$root/releases"
  if command -v flock >/dev/null 2>&1; then
    exec 9>"$root/.lock"
    flock -n 9 || die "hay otra instalación en marcha"
  fi
}

# Copies a package into a release of its own and then moves "current" to it in one rename:
# a cut at any point leaves either the old release or the new one, both complete.
install_release() { # folder of the extracted package
  release_version=$(head -n 1 "$1/VERSION")
  release=$(mktemp -d "$root/releases/$release_version-XXXXXX")
  cp -R "$1/app/." "$release/"
  cp "$1/install.sh" "$1/VERSION" "$1/$unit_name" "$1/README.md" "$release/"
  chmod 700 "$release/devicecloud-agent" "$release/install.sh"
  sync
  rm -f "$root/current.new"
  ln -s "releases/${release##*/}" "$root/current.new"
  mv -T "$root/current.new" "$root/current"
  sync
}

# The same ExecStart that the agent writes (LinuxStartupRegistration).
write_unit() {
  mkdir -p "$units"
  quoted=$(printf '%s' "$root/current/devicecloud-agent" | sed 's/[\\"]/\\&/g; s/%/%%/g')
  QUOTED=$quoted awk '/^ExecStart=/ { print "ExecStart=:\"" ENVIRON["QUOTED"] "\" run --background"; next } { print }' \
    "$root/current/$unit_name" > "$unit.new"
  chmod 644 "$unit.new"
  mv -f "$unit.new" "$unit"
}

by_hand() {
  warn "este sistema no ofrece systemd de usuario: el agente no arrancará solo."
  warn "Arráncalo a mano con: \"$link\" run --background (es lo mismo que devicecloud-agent run --background)"
}

install() {
  source_dir=$(cd "$(dirname "$0")" && pwd)
  if [ ! -f "$source_dir/app/devicecloud-agent" ] || [ ! -f "$source_dir/VERSION" ]; then
    die "ejecuta install.sh desde el paquete extraído"
  fi
  lock
  if [ -f "$root/current/VERSION" ]; then
    refuse_older "$(head -n 1 "$source_dir/VERSION")" "$(head -n 1 "$root/current/VERSION")"
  fi
  systemd=0
  if has_systemd; then systemd=1; fi
  restart=0
  if [ "$systemd" = 1 ] && user_systemctl is-active --quiet "$unit_name"; then
    # As in an upgrade: whatever fails from here on, an agent that was running is started again.
    restart=1
    trap '[ "$restart" = 0 ] || user_systemctl start "$unit_name" || true' EXIT
    trap 'exit 130' HUP INT TERM
    user_systemctl stop "$unit_name"
  fi
  install_release "$source_dir"

  mkdir -p "$HOME/.local/bin"
  if [ -e "$link" ] && [ ! -L "$link" ]; then
    warn "$link ya existe y no es un enlace: no se toca"
  else
    ln -sfn "$root/current/devicecloud-agent" "$link"
  fi

  # Before the agent starts, so that the command line takes the instance lock. It reads the code from our input.
  status=0
  if [ -n "$server" ]; then
    "$root/current/devicecloud-agent" link "$server" || status=$?
    [ "$status" = 0 ] || warn "no se ha podido vincular; hazlo después con: devicecloud-agent link <url>"
  fi

  if [ "$systemd" = 1 ]; then
    write_unit
    user_systemctl daemon-reload
    user_systemctl enable --now "$unit_name"
    restart=0
  else
    by_hand
  fi

  if [ "$linger" = 1 ]; then
    user=$(id -un)
    if ! { timeout 60 loginctl enable-linger "$user" &&
      timeout 60 loginctl show-user "$user" --property=Linger | grep -qx 'Linger=yes'; }; then
      warn "no se ha podido activar linger: el agente solo funcionará con tu sesión abierta"
    fi
  fi
  say "Agente $release_version instalado en $root"
  return "$status"
}

# Newer than the second argument; a tilde sorts a pre-release before its release.
older() {
  [ "$1" != "$2" ] &&
    [ "$(printf '%s\n%s\n' "$1" "$2" | tr - '~' | sort -V | head -n 1)" = "$(printf '%s' "$1" | tr - '~')" ]
}

# A signed but older package could bring back a fixed flaw, or not understand the state of the newer one.
refuse_older() { # version of the package, installed version
  if [ "$downgrade" = 0 ] && older "$1" "$2"; then
    die "el paquete ($1) es anterior al instalado ($2); usa --allow-downgrade si es lo que quieres"
  fi
}

check_entries() { # archive
  tar -tzf "$1" > "$work/names" || die "el paquete está dañado"
  tar -tvzf "$1" > "$work/types" || die "el paquete está dañado"
  if grep -qE '^/|(^|/)\.\.(/|$)' "$work/names"; then die "el paquete contiene rutas fuera de su carpeta"; fi
  if grep -qvE '^[-d]' "$work/types"; then die "el paquete contiene enlaces o ficheros especiales"; fi
}

upgrade() {
  case $public_key in RW*) ;; *) die "esta es una construcción de pruebas sin clave pública: no puede actualizar" ;; esac
  command -v minisign >/dev/null 2>&1 || die "falta minisign: instálalo para poder verificar la firma del paquete"
  [ -L "$root/current" ] || die "el agente no está instalado"
  [ -f "$package" ] || die "no existe el paquete"
  [ -f "$package.minisig" ] || die "falta la firma (.minisig) junto al paquete"
  lock

  # Verify and extract a private copy, so that nobody can swap the file in between.
  work=$(mktemp -d "$root/tmp.XXXXXX")
  restart=0
  trap 'rm -rf "$work"; [ "$restart" = 0 ] || user_systemctl start "$unit_name" || true' EXIT
  trap 'exit 130' HUP INT TERM
  cp -- "$package" "$work/package.tar.gz"
  cp -- "$package.minisig" "$work/package.tar.gz.minisig"
  minisign -Vm "$work/package.tar.gz" -P "$public_key" >/dev/null 2>&1 ||
    die "la firma no es válida: no se ha extraído ni cambiado nada"
  check_entries "$work/package.tar.gz"
  mkdir "$work/content"
  tar -xzf "$work/package.tar.gz" -C "$work/content" --no-same-owner --no-same-permissions
  set -- "$work"/content/*
  [ $# = 1 ] || die "no es un paquete del agente"
  for required in app/devicecloud-agent VERSION "$unit_name" install.sh; do
    [ -f "$1/$required" ] || die "no es un paquete del agente"
  done

  new_version=$(head -n 1 "$1/VERSION")
  printf '%s' "$new_version" | grep -qxE '[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?' || die "versión no válida"
  current_version=$(head -n 1 "$root/current/VERSION")
  refuse_older "$new_version" "$current_version"

  systemd=0
  if has_systemd; then
    systemd=1
    if user_systemctl is-active --quiet "$unit_name"; then
      restart=1
      user_systemctl stop "$unit_name"
    fi
  fi
  previous=$(readlink "$root/current")
  install_release "$1"
  # Keep the previous release: a command started before the upgrade may still be loading from it.
  for old in "$root"/releases/*; do
    case ${old##*/} in "${release##*/}" | "${previous##*/}") ;; *) rm -rf "$old" ;; esac
  done
  if [ "$systemd" = 1 ] && [ -f "$unit" ]; then
    write_unit
    user_systemctl daemon-reload
  fi
  if [ "$restart" = 1 ]; then
    restart=0
    user_systemctl start "$unit_name"
  fi
  say "Agente actualizado de $current_version a $new_version"
}

# Unlinks and erases the agent's data while the program is still there. On failure nothing has been uninstalled.
purge_data() {
  was_active=0
  if has_systemd && user_systemctl is-active --quiet "$unit_name"; then was_active=1; fi
  if ! "$root/current/devicecloud-agent" unlink; then
    [ "$was_active" = 0 ] || user_systemctl start "$unit_name" || warn "no se ha podido volver a arrancar el agente"
    die "no se ha podido desvincular y no se ha desinstalado nada. Sin conexión con el servidor, ejecuta \
\"devicecloud-agent unlink --local-only\" y repite la orden, o desinstala sin --purge para conservar los datos"
  fi
}

# Removes only what this script creates: never the whole folder, which XDG variables could share with the state.
uninstall() {
  [ -d "$root" ] || die "el agente no está instalado"
  lock
  [ "$purge" = 0 ] || purge_data
  if has_systemd; then
    [ ! -f "$unit" ] || user_systemctl disable --now "$unit_name"
    rm -f "$unit" "$units/default.target.wants/$unit_name"
    user_systemctl daemon-reload
  else
    rm -f "$unit" "$units/default.target.wants/$unit_name"
    warn "si el agente está en marcha, ciérralo a mano"
  fi
  case $(readlink "$link" 2>/dev/null || true) in "$root"/*) rm -f "$link" ;; esac
  rm -rf "$root/releases" "$root"/tmp.*
  rm -f "$root/current" "$root/current.new" "$root/.lock"
  rmdir "$root" 2>/dev/null || true
  if [ "$purge" = 1 ]; then
    say "Agente desinstalado. Los datos del agente se han borrado; tus ficheros no se han tocado."
  else
    say "Agente desinstalado. La credencial y el estado se conservan."
  fi
}

"$action"
