---
id: 0201
titulo: Ejecutar el agente en segundo plano como instancia única, en baja prioridad y con cola de órdenes
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0017]
depende_de: [0188, 0192, 0193, 0194, 0195, 0199, 0200]
estado: pendiente
---

## Contexto
ADR-0031: el agente es un proceso del usuario sin puerto local; CPU y E/S siempre en baja prioridad; varios usuarios del mismo PC tienen cada uno su agente. Dos instancias para el mismo usuario no deben convivir (dos refrescos del mismo refresh token serían una reutilización). Ver [agente-pc.md §8.2, §3.1 y §6](../../docs/modules/agente-pc.md#82-coordinación-sin-puerto-bloqueo-de-instancia-y-cola-de-órdenes).

## Alcance
- `devicecloud-agent run --background`: *Generic Host* con `UseSystemd()` en Linux; composición de `Core`, `State.Sqlite`, la plataforma del sistema y `DeviceCloud.Client`.
- Arranque: comprobación de usuario privilegiado (`--allow-privileged`), permisos de las carpetas de estado y credencial, bloqueo de instancia (si falla, sale con código 3), baja prioridad, estado local, reconstrucción de `AgentConfig` desde la credencial si hace falta, primer refresco.
- Bucle: poller, cola de vencimientos, Ejecuciones; parada ordenada en un punto seguro (fin del `PATCH` en curso o del lote) con un tiempo máximo de 30 s.
- Cola de órdenes (`LocalCommand` + `commands.signal` + consulta cada 5 s): ejecuta las órdenes del CLI; `Cancelled` desde el CLI se respeta.
- Proveedor de log propio a ficheros diarios en `logs/` (10 MiB, 7 ficheros) más consola, con redacción de secretos ([Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Fuera de alcance
- Órdenes del CLI (0203, 0205). Observador de cambios (0202). Aviso de versiones (0206).

## Criterios de aceptación
```gherkin
Escenario: arranque normal
  Dado un agente vinculado
  Cuando se lanza run --background
  Entonces toma agent.lock, entra en baja prioridad, refresca la credencial y consulta los Jobs

Escenario: segunda instancia del mismo usuario
  Dado un proceso en segundo plano en marcha
  Cuando se lanza otro run --background del mismo usuario
  Entonces el segundo sale con código 3 y "ya hay un agente en marcha" sin tocar el estado ni la credencial

Escenario: dos usuarios del mismo PC
  Dado los usuarios "lucia" y "pedro" del mismo equipo, cada uno con su agente vinculado
  Cuando arrancan los dos
  Entonces cada uno usa su propia carpeta de estado y su propio Dispositivo y ninguno lee la del otro

Escenario: orden desde el CLI
  Dado el proceso en segundo plano en marcha
  Cuando el CLI encola run-now de "Fotos"
  Entonces el proceso la recoge en menos de 5 s y abre una Ejecución manual

Escenario: error, permisos inseguros que no se pueden corregir
  Dado la carpeta de la credencial de otro propietario con lectura para todos
  Cuando se lanza run --background
  Entonces no arranca y el log explica el motivo

Escenario: permiso denegado como root
  Dado el agente lanzado como root sin --allow-privileged
  Cuando arranca
  Entonces sale con un error que explica que debe correr como el usuario

Escenario: parada ordenada
  Dado una subida en curso
  Cuando el sistema pide parar el proceso
  Entonces termina el PATCH en curso, guarda la Location y sale en menos de 30 s
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Host real en Linux con directorios temporales: bloqueo de instancia entre dos procesos, cola de órdenes, parada ordenada, redacción en los logs |
| Contrato | Lo de Windows se repite en 0213 |

## Notas de diseño
- Solo el propietario del estado usa la credencial; el CLI nunca la lee si el proceso en segundo plano está en marcha.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
