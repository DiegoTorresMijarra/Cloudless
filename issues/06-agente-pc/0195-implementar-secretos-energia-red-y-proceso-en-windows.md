---
id: 0195
titulo: Implementar en Windows los secretos con DPAPI, las condiciones de energía y red, el proceso y la papelera
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0031, ADR-0017]
depende_de: [0191]
estado: pendiente
---

## Contexto
Decisiones del usuario para E6 en Windows: credencial cifrada con **DPAPI del usuario**; proceso del usuario arrancado al iniciar sesión con una **tarea programada oculta**; CPU y E/S en baja prioridad; condiciones de la pauta con «sin dato = cumplida»; `--overwrite` mueve a la papelera si es posible. Ver [agente-pc.md §2.4](../../docs/modules/agente-pc.md#24-adaptadores-por-plataforma).

## Alcance
- `ICredentialStore` con `ProtectedData` (`CurrentUser`, entropía fija del producto) en `%LOCALAPPDATA%\DeviceCloud\Agent\credential.bin`, escritura `WriteThrough` y `File.Replace`; `CheckAsync` de la ACL de la carpeta (sin `Everyone`, `Users` ni `Authenticated Users`).
- `IDeviceConditions`: coste de la conexión con la API WinRT (`Unknown` si no hay perfil) y `GetSystemPowerStatus`.
- `IStartupRegistration`: tarea oculta «DeviceCloud Agent» al iniciar sesión de este usuario, solo con sesión iniciada, reinicio ante fallo; si Windows deniega crearla sin administrador, la clave `Run` de `HKCU` ([Q96](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), confirmada por el usuario el 2026-11-09: nunca se pide administrador) y lo anota en `status`.
- `IProcessEnvironment`: `PROCESS_MODE_BACKGROUND_BEGIN`, `agent.lock` con `FileShare.None` junto a la credencial (revisión del PR #14, N3), rutas de `%LOCALAPPDATA%`, `MachineGuid`, detección de `SYSTEM` y de administrador elevado.
- Reinicio de la tarea ante fallo cada 1 min hasta 3 veces (propuesta local).
- `ITrashBin` con `SHFileOperationW` y `FOF_ALLOWUNDO`.
- Paquete `System.Security.Cryptography.ProtectedData` ([Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), aprobada; [agente-pc.md §2.5](../../docs/modules/agente-pc.md#25-dependencias-aprobadas-q94)).

## Fuera de alcance
- Sistema de ficheros (0194). MSI (0207).

## Criterios de aceptación
```gherkin
Escenario: la credencial solo la descifra el usuario
  Dado una credencial guardada por el usuario de pruebas A
  Cuando la carga A y la intenta cargar el usuario B del mismo runner
  Entonces A la recupera y a B le falla el descifrado

Escenario: tarea programada sin administrador
  Dado un usuario estándar sin elevación en el runner
  Cuando se llama a RegisterAsync
  Entonces existe la tarea oculta al iniciar sesión de ese usuario o, si Windows la deniega, la entrada Run de HKCU, y GetStateAsync dice cuál

Escenario: error, ACL insegura
  Dado una carpeta de la credencial con lectura para Users
  Cuando se llama a CheckAsync
  Entonces la corrige si el usuario es el propietario o devuelve Insecure

Escenario: papelera
  Dado un fichero en una unidad NTFS local
  Cuando se llama a MoveToTrashAsync
  Entonces el fichero está en la Papelera de reciclaje y no en su carpeta

Escenario: permiso denegado como SYSTEM
  Dado el agente ejecutado como SYSTEM o elevado
  Cuando consulta IsPrivilegedUser
  Entonces es true y el arranque se niega sin --allow-privileged

Escenario: sin dato de energía
  Dado GetSystemPowerStatus con ACLineStatus 255
  Cuando se pregunta si está enchufado
  Entonces devuelve Unknown
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites de 0191 en el runner de Windows (categoría `Windows`), con un segundo usuario local creado por el *workflow* para la prueba de DPAPI |

## Notas de diseño
- Llamadas nativas con `LibraryImport`; la API de coste usa la proyección de WinRT del TFM de Windows (sin paquetes).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
