---
id: 0186
titulo: Crear la estructura de proyectos del agente PC y sus reglas de arquitectura
epica: E6 Agente PC
tipo: chore
tamaño: S
adrs: [ADR-0031, ADR-0002, ADR-0017]
depende_de: [0108]
estado: pendiente
---

## Contexto
La Fase 0 dejó `DeviceCloud.Agent.Pc` como un Worker Service vacío con `UseWindowsService()` y `UseSystemd()`. ADR-0031 sustituye a ADR-0011: el agente es un proceso del usuario, no un servicio. El agente aplica las reglas hexagonales de ADR-0002 a su escala. Ver [agente-pc.md §2](../../docs/modules/agente-pc.md#2-arquitectura-hexagonal-del-agente).

## Alcance
- Proyectos `DeviceCloud.Agent.Pc.Core`, `DeviceCloud.Agent.Pc.State.Sqlite`, `DeviceCloud.Agent.Pc.Platform.Windows` (TFM `net10.0-windows10.0.19041.0`) y `DeviceCloud.Agent.Pc.Platform.Linux` en `src/Agents/`, añadidos a `DeviceCloud.slnx`; carpetas `Backup/`, `Restore/`, `Scheduling/`, `Commands/`, `Updates/`, `Platform/` y `Export/` (vacía, reservada para E10) en `Core`.
- `DeviceCloud.Agent.Pc` como raíz de composición y ejecutable `devicecloud-agent` (`AssemblyName`), sin `Microsoft.Extensions.Hosting.WindowsServices` y sin `AgentWorker.cs`; `Program` que distingue el CLI de `run --background` (sin lógica todavía).
- Publicación autocontenida para `win-x64` y `linux-x64` en la CI normal (`dotnet publish`), como ya pedía 0013.
- Reglas de [agente-pc.md §2.2](../../docs/modules/agente-pc.md#22-reglas-de-dependencia-tests-de-arquitectura) en `tests/Architecture.Tests`, incluida la lista de paquetes permitidos por proyecto de [§2.5](../../docs/modules/agente-pc.md#25-dependencias-aprobadas-q94) (Q94, resuelta el 2026-11-09): un paquete fuera de esa lista (y de los del *Generic Host* y sus abstracciones `Microsoft.Extensions.*` que la sección también permite) en un proyecto del agente, o uno aprobado en un proyecto que no le toca, hace fallar el test; `DeviceCloud.Client` sigue sin paquetes fuera de .NET. Los paquetes se añaden en el issue que los usa (0192, 0195, 0196, 0203).
- Carpetas de tests `tests/Unit/Agent`, `tests/Unit/Client`, `tests/Contracts/Agent` e `tests/Integration/Agent`; categoría `Windows` para lo que solo corre en Windows (se omite en Linux).

## Fuera de alcance
- Lógica (0187 en adelante). Proyectos `tests/Agent.E2E` y `tests/Agent.Windows` (0212, 0213).

## Criterios de aceptación
```gherkin
Escenario: la solución compila en Linux y en Windows
  Dado la solución con los proyectos nuevos
  Cuando la CI ejecuta dotnet build y dotnet publish -r win-x64 y -r linux-x64 del agente
  Entonces los tres terminan sin avisos y el ejecutable se llama devicecloud-agent

Escenario: error, Core referencia un adaptador
  Dado un cambio de prueba en el que Agent.Pc.Core referencia Platform.Linux
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan con el nombre de la regla

Escenario: error, el cliente referencia el servidor
  Dado un cambio de prueba en el que DeviceCloud.Client referencia DeviceCloud.Backup.Contracts
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan

Escenario: permiso denegado a APIs de plataforma en Core
  Dado un cambio de prueba que usa System.IO.File en Agent.Pc.Core
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan con la regla de acceso al sistema de ficheros fuera de los adaptadores

Escenario: error, paquete no aprobado (Q94)
  Dado un cambio de prueba que añade Serilog a DeviceCloud.Agent.Pc o System.CommandLine a Agent.Pc.Core
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan con el proyecto y el paquete no permitidos

Escenario: sin servicio de Windows
  Dado el proyecto del agente
  Cuando se buscan sus referencias de paquetes
  Entonces no aparece Microsoft.Extensions.Hosting.WindowsServices
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Arquitectura | Reglas de §2.2 con ArchUnitNET y, para paquetes, la comprobación de csproj de 0099 si ya existe |
| CI | Build y publicación de ambos RID |

## Notas de diseño
- `Microsoft.Extensions.Hosting.Systemd` se mantiene (ADR-0031, que sustituye a ADR-0011: `UseSystemd()` funciona con unidades de usuario).
- El TFM de Windows solo lo tiene `Platform.Windows`; `DeviceCloud.Agent.Pc` usa varios TFM o compila condicionalmente según el RID (lo decide la implementación y lo anota en el PR).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
