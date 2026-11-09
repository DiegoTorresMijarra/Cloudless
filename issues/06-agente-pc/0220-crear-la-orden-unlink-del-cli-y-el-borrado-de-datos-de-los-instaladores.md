---
id: 0220
titulo: Crear la orden unlink del CLI y el borrado de datos de los instaladores
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0008]
depende_de: [0182, 0188, 0203, 0207, 0208]
estado: pendiente
---

## Contexto
Sale de dividir 0203 en la revisión del PR #14 (N13). Propuesta aplicada en [Q101](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) y confirmada por el usuario el 2026-11-09: `unlink` deja el Dispositivo en `relink_required`, `--revoke` lo revoca y `--local-only` solo borra la credencial local. Una respuesta perdida no se reintenta a ciegas (N6). Ver [agente-pc.md §7.3](../../docs/modules/agente-pc.md#73-desvincular).

## Alcance
- `devicecloud-agent unlink [--revoke] [--local-only] [--disable-startup]`: cancela la Ejecución en curso, `POST /api/devices/me/unlink`, borra la credencial y el estado local; sin reintento automático; al repetirla tras una respuesta perdida, `401` o `409 device_not_active` cuentan como éxito.
- Casilla «Borrar también los datos del agente» del MSI (0207) y opción `--purge` del `install.sh` (0208), que ejecutan antes `unlink`.

## Fuera de alcance
- Endpoint del servidor (0182).

## Criterios de aceptación
```gherkin
Escenario: unlink conserva el Dispositivo
  Dado un agente vinculado
  Cuando ejecuta devicecloud-agent unlink
  Entonces el Dispositivo queda en relink_required en el servidor, la credencial local se borra y status dice "sin vincular"

Escenario: respuesta perdida (N6)
  Dado un proxy de pruebas que descarta la respuesta de unlink después de que el servidor la aplica
  Cuando el usuario repite devicecloud-agent unlink
  Entonces el servidor responde 401, el CLI lo trata como éxito, borra el estado local y sale con 0

Escenario: error, sin red
  Dado el servidor inalcanzable
  Cuando ejecuta devicecloud-agent unlink
  Entonces sale con 2 y propone --local-only; con --local-only borra la credencial y avisa de que en la PWA el Dispositivo sigue activo

Escenario: permiso denegado, Dispositivo ya revocado
  Dado el Dispositivo revocado en la PWA
  Cuando ejecuta devicecloud-agent unlink
  Entonces el refresco falla, el CLI lo dice y borra solo el estado local si se confirma con --local-only

Escenario: purge del tar.gz
  Dado el agente instalado con el tar.gz y vinculado
  Cuando ejecuta ./install.sh --uninstall --purge
  Entonces primero desvincula, después borra binarios, unidad, credencial y estado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | CLI real en Linux contra el servidor en proceso con un proxy que descarta respuestas; `install.sh --purge` en el contenedor de 0208 |
| Windows | La casilla del MSI en el runner de 0213 (en ese job, cuando exista) |

## Notas de diseño
- El nombre de la orden y su ayuda dicen que el Dispositivo no se borra: para eso, `--revoke` o la PWA.
- La orden se registra en el `RootCommand` de `System.CommandLine` de 0203 (Q94); `--revoke` y `--local-only` son incompatibles (error de uso, código 1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
