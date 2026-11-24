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
- **Adaptador `IStartupRegistration` de Linux** (unidad de `systemd --user`, `systemctl --user enable --now`, `loginctl enable-linger` opcional), que pasa aquí desde 0193 en la revisión del PR #14 (N13), junto a la unidad que instalan los paquetes.
- `.deb` (`amd64`) construido con `dpkg-deb` (herramienta del sistema del runner, sin paquetes NuGet): `/opt/devicecloud-agent/`, `/usr/bin/devicecloud-agent`, `/usr/lib/systemd/user/devicecloud-agent.service`, sin activar la unidad para nadie; `postrm` que no borra datos de los usuarios.
- `tar.gz` (`linux-x64`) con `install.sh` sin root: `~/.local/share/devicecloud-agent/`, enlace en `~/.local/bin/`, unidad en `~/.config/systemd/user/`, `enable --now`; opciones `--linger`, `--server <url>` (pide el código por la entrada estándar; no hay opción para pasarlo en la línea de órdenes, revisión del PR #14, N11), `--upgrade <fichero.tar.gz>` (verifica la firma minisign del paquete nuevo con la clave pública fija del script **antes de extraerlo**; sin `minisign` o con una firma no válida, se niega; decisión del usuario U3, 2026-11-09) y `--uninstall`. La opción `--purge` (con `unlink` antes) la añade 0220.
- Las instrucciones (README del paquete y PWA) piden verificar la firma con `minisign -Vm` **antes de extraer** el `tar.gz` o de instalar el `.deb`; el script no puede verificarse a sí mismo. El SHA-256 de la PWA solo detecta corrupción (N1).
- Unidad con `Nice=19`, `IOSchedulingClass=idle`, `CPUSchedulingPolicy=idle`, `Restart=on-failure`.
- `shellcheck` del script en la CI.

## Fuera de alcance
- Construcción en la release (0209). `.rpm` y `arm64` (después del MVP).

## Criterios de aceptación
```gherkin
Escenario: instalar el tar.gz sin root
  Dado un usuario sin sudo en un contenedor Debian con systemd de usuario
  Cuando ejecuta ./install.sh --server https://cloud.casa y escribe el código cuando lo pide
  Entonces el agente queda en ~/.local/share, vinculado, con la unidad de usuario activa y en marcha, y el código no aparece en la línea de órdenes de ningún proceso

Escenario: instalar el .deb y activarlo un usuario
  Dado el .deb instalado con sudo
  Cuando "lucia" ejecuta devicecloud-agent startup enable
  Entonces su unidad de usuario está activa y la de "pedro" no

Escenario: la suite de contrato de IStartupRegistration
  Dado la suite abstracta IStartupRegistration de 0191 con una carpeta XDG_CONFIG_HOME temporal y un systemctl simulado
  Cuando la hereda el adaptador de Linux
  Entonces pasa: enable crea y activa la unidad de usuario, disable la desactiva, GetState la refleja, repetir enable o disable es idempotente y sin systemd de usuario devuelve un estado no disponible con el aviso, sin lanzar excepción

Escenario: linger
  Dado ./install.sh --linger
  Cuando termina
  Entonces loginctl show-user muestra Linger=yes para el usuario (si el sistema lo permite; si no, un aviso)

Escenario: error, actualización con firma no válida (U3)
  Dado el agente instalado con el tar.gz y un tar.gz nuevo con un byte cambiado (su .minisig ya no coincide)
  Cuando ejecuta ./install.sh --upgrade devicecloud-agent-1.5.0-linux-x64.tar.gz
  Entonces el script verifica la firma con la clave pública fija, se niega antes de extraer nada y la instalación anterior sigue intacta

Escenario: actualización con firma válida
  Dado un tar.gz nuevo firmado con la clave del proyecto
  Cuando ejecuta ./install.sh --upgrade con él
  Entonces verifica la firma, para el agente, sustituye los binarios y lo vuelve a arrancar conservando la credencial y el estado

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
| Contrato | `IStartupRegistrationContract` (0191) contra el adaptador de Linux, con `XDG_CONFIG_HOME` temporal y `systemctl` simulado |
| CI | `shellcheck` y construcción de ambos paquetes |

## Notas de diseño
- Sin systemd de usuario, el script avisa y explica cómo lanzar `run --background` a mano.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
