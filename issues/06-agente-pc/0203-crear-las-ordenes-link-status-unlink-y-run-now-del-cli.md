---
id: 0203
titulo: Crear la base del CLI con las órdenes link, status, run-now, startup y version
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0008]
depende_de: [0201]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: vinculación y control por CLI (`devicecloud-agent link <url> <código>`, `status`, `unlink`, `run-now` y `restore`), sin UI ni puerto local; el estado completo en la PWA. Ver [agente-pc.md §7 y §8](../../docs/modules/agente-pc.md#8-cli).

En la revisión del PR #14 (N13) se revisó el tamaño: `unlink` pasa al issue 0220 y `restore` sigue en 0205. Los issues nuevos llevan números mayores y no se renumera nada, así que aquí se queda lo que necesitan los instaladores (0207, 0208) y el E2E (0212): `link`, `status`, `run-now` y `startup`. El nombre del fichero no cambia para no romper enlaces.

## Alcance
- Análisis de argumentos con **`System.CommandLine`** (decisión del usuario, [Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); [agente-pc.md §2.5 y §8.1](../../docs/modules/agente-pc.md#25-dependencias-aprobadas-q94)) en `DeviceCloud.Agent.Pc`: `RootCommand` con un `Command` por orden, en el que 0205 (`restore`) y 0220 (`unlink`) añaden las suyas; ayuda y errores de análisis en español con textos propios; códigos de salida de §8.3 fijados por el CLI (un error de análisis sale con 1). Referencia en `Directory.Packages.props` y regla de §2.2 que solo la permite en ese proyecto.
- Ejecución de las órdenes por la cola (si el proceso en segundo plano está en marcha) o en primer plano tomando el bloqueo de instancia (§8.2), con progreso y `Ctrl+C`; código 3 si el bloqueo está ocupado y la orden no se puede encolar.
- `link` (§7.1): validación de la URL (`https`, salvo *loopback*), `--name`, `--alt-url`, `--ca-cert` (copiada como `ca.pem` y con su huella en la credencial, N11), **código por la entrada estándar sin eco si se omite** (N11), grant de vinculación, `machineId` en la credencial (N3), persistencia, primer `GET /api/backup/protocol` y de los Jobs; revinculación (mismo `deviceId` conserva el estado, otro lo reinicia); respuesta perdida explicada con el flujo de Q69; `/connect/token` no se reintenta a ciegas (N6).
- `status [--json] [--refresh]` (§8.1): con los orígenes cambiados o sospechosos y, para `SuspiciousEmpty`, la explicación de que un origen vaciado a propósito solo se borra desde la PWA; la próxima reconciliación (§4.12).
- `run-now [<Job>] [--wait]`, que salta las condiciones de red y energía.
- `startup enable|disable` sobre `IStartupRegistration`.
- `version`: versión, plataforma y clave pública de minisign (decisión del usuario U3, 2026-11-09).

## Fuera de alcance
- `unlink` (0220). `restore` (0205). Instaladores (0207, 0208).

## Criterios de aceptación
```gherkin
Escenario: vincular pidiendo el código por teclado
  Dado un agente sin vincular y un código de "lucia" generado en la PWA
  Cuando ejecuta devicecloud-agent link https://cloud.casa y escribe el código cuando lo pide
  Entonces el CLI toma el bloqueo, vincula, guarda la credencial con el machine-id, muestra el Dispositivo y sus Jobs, sale con 0 y el código no aparece en la línea de órdenes del proceso

Escenario: status sin red
  Dado un agente vinculado sin conexión con el servidor
  Cuando ejecuta devicecloud-agent status --json
  Entonces muestra el estado local, los Jobs de la última copia, la última Ejecución y el aviso de falta de conexión, y sale con 0

Escenario: run-now con el proceso en segundo plano en marcha
  Dado el proceso en segundo plano en marcha
  Cuando ejecuta devicecloud-agent run-now Fotos --wait
  Entonces la orden se encola, el proceso la ejecuta y el CLI muestra el progreso hasta el informe

Escenario: version muestra la clave pública
  Dado el agente instalado
  Cuando ejecuta devicecloud-agent version
  Entonces muestra la versión, la plataforma y la clave pública de minisign del proyecto

Escenario: error, código inválido
  Dado un código caducado
  Cuando ejecuta link
  Entonces sale con 2, explica que el código no es válido o ha caducado y no guarda nada

Escenario: error, URL http
  Dado la URL http://cloud.casa
  Cuando ejecuta link
  Entonces sale con 1 sin contactar con el servidor

Escenario: error de uso, opción desconocida (Q94)
  Dado el agente instalado
  Cuando ejecuta devicecloud-agent status --jsn
  Entonces sale con 1, muestra en español que la opción no existe y la ayuda de status, y no toma el bloqueo de instancia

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
| Unidad | Definición de las órdenes con `System.CommandLine` (opciones, argumentos, combinaciones incompatibles, errores de análisis → 1), códigos de salida, textos de `status` |
| Arquitectura | `System.CommandLine` solo en `DeviceCloud.Agent.Pc` |
| Integración | CLI y proceso en segundo plano reales en Linux contra el servidor en proceso: cada orden con y sin proceso en segundo plano; `/proc/<pid>/cmdline` sin el código |

## Notas de diseño
- El nombre del fichero conserva `unlink` por su historia; el título dice lo que de verdad hace.
- Q94 (2026-11-09) cambia lo aplicado: el analizador ya no es propio. Las acciones de `System.CommandLine` solo construyen la orden local y la entregan a `Core` (§8.2); la biblioteca no decide nada de la cola ni del bloqueo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
