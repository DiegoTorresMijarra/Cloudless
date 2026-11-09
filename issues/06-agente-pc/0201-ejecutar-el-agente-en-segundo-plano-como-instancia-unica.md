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
- Arranque: comprobación de usuario privilegiado (`--allow-privileged`), permisos de las carpetas de estado y credencial, rechazo de carpetas en un sistema de ficheros de red, `machineId` de la credencial frente al de la máquina (si no coincide, no hace ninguna petición y pide revincular), bloqueo de instancia junto a la credencial, baja prioridad, estado local, reconstrucción de `AgentConfig` desde la credencial si hace falta, primer refresco (revisión del PR #14, N3).
- **Bloqueo ocupado** (N2): `run --background` no sale; espera y lo vuelve a intentar cada `InstanceLockPollInterval` (30 s, propuesta local).
- Bucle: poller, cola de vencimientos, Ejecuciones; parada ordenada en un punto seguro (fin del `PATCH` en curso o del lote) con un tiempo máximo de 30 s (propuesta local).
- Cola de órdenes (`LocalCommand` + `commands.signal` + consulta cada 5 s, propuesta local): ejecuta las órdenes del CLI; `Cancelled` desde el CLI se respeta.
- Log a la consola con redacción de secretos (el proveedor a ficheros llega en 0219, revisión del PR #14, N13).

## Fuera de alcance
- Órdenes del CLI (0203, 0205, 0220). Observador de cambios (0202). Aviso de versiones (0206). Log a ficheros (0219). Adaptadores reales de condiciones y papelera de Linux (0218): hasta entonces, la composición de Linux usa `Unknown` (condición cumplida) y `NotAvailable` (renombrado `.dc-replaced-<fecha>`).

## Criterios de aceptación
```gherkin
Escenario: arranque normal
  Dado un agente vinculado
  Cuando se lanza run --background
  Entonces toma agent.lock, entra en baja prioridad, refresca la credencial y consulta los Jobs

Escenario: segunda instancia del mismo usuario espera (N2)
  Dado un proceso en segundo plano en marcha
  Cuando se lanza otro run --background del mismo usuario
  Entonces el segundo no toca el estado ni la credencial, sigue vivo esperando y, al parar el primero, toma el bloqueo en menos de 30 s y continúa

Escenario: error, credencial de otra máquina (N3)
  Dado la carpeta de configuración copiada desde otro equipo (otro machine-id)
  Cuando se lanza run --background
  Entonces no hace ninguna petición al servidor y status pide revincular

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
| Integración | Host real en Linux con directorios temporales: bloqueo de instancia entre dos procesos (espera y relevo), cola de órdenes, parada ordenada, `machine-id` distinto, carpeta de estado en un montaje de red simulado, redacción en la consola |
| Contrato | Lo de Windows se repite en 0213 |

## Notas de diseño
- Solo el propietario del estado usa la credencial; el CLI nunca la lee si el proceso en segundo plano está en marcha.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
