---
id: 0208
titulo: Crear los paquetes .deb y tar.gz para Linux con la unidad systemd de usuario
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031]
depende_de: [0193, 0203]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: `.deb` y `tar.gz` con script de instalación; proceso como unidad `systemd --user` con `linger` opcional; binario autocontenido. Ver [agente-pc.md §11.2](../../docs/modules/agente-pc.md#112-linux-deb-y-targz).

## Alcance
- `.deb` (`amd64`) construido con `dpkg-deb` (herramienta del sistema del runner, sin paquetes NuGet): `/opt/devicecloud-agent/`, `/usr/bin/devicecloud-agent`, `/usr/lib/systemd/user/devicecloud-agent.service`, sin activar la unidad para nadie; `postrm` que no borra datos de los usuarios.
- `tar.gz` (`linux-x64`) con `install.sh` sin root: `~/.local/share/devicecloud-agent/`, enlace en `~/.local/bin/`, unidad en `~/.config/systemd/user/`, `enable --now`; opciones `--linger`, `--server <url> --code <código>`, `--sha256 <hash>` (comprueba que el `tar.gz` tiene el SHA-256 que muestra la PWA; el script no tiene sesión para consultar el catálogo, Q97), `--uninstall` y `--purge` (con `unlink` antes).
- Unidad con `Nice=19`, `IOSchedulingClass=idle`, `CPUSchedulingPolicy=idle`, `Restart=on-failure`.
- `shellcheck` del script en la CI.

## Fuera de alcance
- Construcción en la release (0209). `.rpm` y `arm64` (después del MVP).

## Criterios de aceptación
```gherkin
Escenario: instalar el tar.gz sin root
  Dado un usuario sin sudo en un contenedor Debian con systemd de usuario
  Cuando ejecuta ./install.sh --server https://cloud.casa --code XXXX-XXXX
  Entonces el agente queda en ~/.local/share, vinculado, con la unidad de usuario activa y en marcha

Escenario: instalar el .deb y activarlo un usuario
  Dado el .deb instalado con sudo
  Cuando "lucia" ejecuta devicecloud-agent startup enable
  Entonces su unidad de usuario está activa y la de "pedro" no

Escenario: linger
  Dado ./install.sh --linger
  Cuando termina
  Entonces loginctl show-user muestra Linger=yes para el usuario (si el sistema lo permite; si no, un aviso)

Escenario: error, hash distinto
  Dado un tar.gz cuyo SHA-256 no coincide con el que muestra la PWA
  Cuando ejecuta ./install.sh --sha256 <hash de la PWA>
  Entonces el script sale con error antes de copiar nada

Escenario: permiso denegado, carpetas privadas
  Dado la instalación terminada
  Cuando otro usuario intenta leer ~/.config/devicecloud-agent de "lucia"
  Entonces no puede (carpeta 0700, fichero 0600)

Escenario: desinstalar conservando datos
  Dado el tar.gz instalado
  Cuando ejecuta ./install.sh --uninstall
  Entonces la unidad y los binarios desaparecen y la credencial y el estado siguen
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Contenedor con systemd de usuario (imagen de pruebas) en la CI: instalar, vincular contra el servidor en contenedor, desinstalar |
| CI | `shellcheck` y construcción de ambos paquetes |

## Notas de diseño
- Sin systemd de usuario, el script avisa y explica cómo lanzar `run --background` a mano.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
