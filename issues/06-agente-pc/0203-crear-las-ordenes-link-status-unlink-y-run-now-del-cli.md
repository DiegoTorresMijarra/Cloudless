---
id: 0203
titulo: Crear las órdenes link, status, unlink y run-now del CLI
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0008]
depende_de: [0201]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: vinculación y control por CLI (`devicecloud-agent link <url> <código>`, `status`, `unlink`, `run-now` y `restore`), sin UI ni puerto local; el estado completo en la PWA. Ver [agente-pc.md §7 y §8](../../docs/modules/agente-pc.md#8-cli).

## Alcance
- Analizador de argumentos propio (sin dependencias, [Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), ayuda en español y códigos de salida de §8.3.
- Ejecución de las órdenes por la cola (si el proceso en segundo plano está en marcha) o en primer plano tomando el bloqueo de instancia (§8.2), con progreso y `Ctrl+C`.
- `link` (§7.1): validación de la URL (`https`, salvo *loopback*), `--name`, `--alt-url`, `--ca-cert`, grant de vinculación, persistencia, primer `GET /api/backup/protocol` y de los Jobs; revinculación (mismo `deviceId` conserva el estado, otro lo reinicia); respuesta perdida explicada con el flujo de Q69.
- `status [--json] [--refresh]` (§8.1).
- `unlink [--revoke] [--local-only] [--disable-startup]` (§7.3) con `POST /api/devices/me/unlink`.
- `run-now [<Job>] [--wait]` sin condiciones de red y energía.
- `startup enable|disable`.

## Fuera de alcance
- `restore` (0205). Instaladores (0207, 0208).

## Criterios de aceptación
```gherkin
Escenario: vincular con el proceso en segundo plano parado
  Dado un agente sin vincular y un código de "lucia" generado en la PWA
  Cuando ejecuta devicecloud-agent link https://cloud.casa XXXX-XXXX
  Entonces el CLI toma el bloqueo, vincula, guarda la credencial, muestra el Dispositivo y sus Jobs y sale con 0

Escenario: status sin red
  Dado un agente vinculado sin conexión con el servidor
  Cuando ejecuta devicecloud-agent status --json
  Entonces muestra el estado local, los Jobs de la última copia, la última Ejecución y el aviso de falta de conexión, y sale con 0

Escenario: run-now con el proceso en segundo plano en marcha
  Dado el proceso en segundo plano en marcha
  Cuando ejecuta devicecloud-agent run-now Fotos --wait
  Entonces la orden se encola, el proceso la ejecuta y el CLI muestra el progreso hasta el informe

Escenario: error, código inválido
  Dado un código caducado
  Cuando ejecuta link
  Entonces sale con 2, explica que el código no es válido o ha caducado y no guarda nada

Escenario: error, URL http
  Dado la URL http://cloud.casa
  Cuando ejecuta link
  Entonces sale con 1 sin contactar con el servidor

Escenario: unlink conserva el Dispositivo
  Dado un agente vinculado
  Cuando ejecuta devicecloud-agent unlink
  Entonces el Dispositivo queda en relink_required en el servidor, la credencial local se borra y status dice "sin vincular"

Escenario: permiso denegado, Dispositivo revocado
  Dado el Dispositivo revocado en la PWA
  Cuando ejecuta devicecloud-agent run-now
  Entonces sale con 4 y explica que hay que vincular el equipo de nuevo

Escenario: otra instancia ocupada
  Dado otro CLI ejecutando restore en primer plano
  Cuando ejecuta devicecloud-agent link …
  Entonces sale con 3 y no toca la credencial
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Analizador de argumentos, códigos de salida, textos |
| Integración | CLI y proceso en segundo plano reales en Linux contra el servidor en proceso: cada orden con y sin proceso en segundo plano |

## Notas de diseño
- El código de vinculación solo vive en la cola hasta usarlo; el historial de la consola lo conserva (documentado en la ayuda).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
