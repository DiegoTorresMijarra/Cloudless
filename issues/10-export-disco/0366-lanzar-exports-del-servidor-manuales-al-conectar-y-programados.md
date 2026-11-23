---
id: 0366
titulo: Lanzar exports del servidor a mano, al conectar el disco o en la siguiente ventana programada
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0025, ADR-0042]
depende_de: [0365]
estado: pendiente
---

## Contexto
Decisión de ADR-0019: disparo configurable por disco (manual, al conectar, programado en la siguiente ventana con el disco conectado); perfil por defecto que cada ejecución manual puede sobrescribir. Ver [replication.md §9.5](../../docs/modules/replication.md#95-disparos).

## Alcance
- `RequestExportRun` con `override` opcional (mismas reglas del perfil; añadir el volcado exige reautenticación `export_dump`) y `RequestVerifyRun`; `CancelExportRun`; consultas `ListExportRuns`, `GetExportRun`, `ListExportRunIssues`.
- Al conectar: la detección (0360) dispara si el marcador es `Valid`, el Destino tiene `fsUuid` (decisión del usuario U3: sin él, «al conectar» queda desactivado en el servidor) y pasó `OnConnectMinInterval` (1 h).
- Ningún disparo automático en un Destino `Disabled` (también `server_restored`).
- Programado: trabajo `ScheduleExports` (cada minuto) con el cron y la zona del Destino; `ScheduleDueSince`; una sola Ejecución por ventanas acumuladas; se limpia al terminar `Completed` o `CompletedWithErrors`.
- Auditoría `replication.export.started`, `.finished` y `.cancelled`.

## Fuera de alcance
- Disparos del PC (0382), atraso (0386).

## Criterios de aceptación
```gherkin
Escenario: programado con el disco desconectado
  Dado un Destino programado los domingos a las 03:00 y el disco desconectado
  Cuando pasan dos domingos y el disco se conecta el martes
  Entonces se lanza una sola Ejecución con Trigger Scheduled

Escenario: al conectar con reconexiones
  Dado un Destino "al conectar" que terminó una Ejecución hace 20 minutos
  Cuando el disco se desconecta y se vuelve a conectar
  Entonces no se lanza otra Ejecución

Escenario: al conectar sin UUID
  Dado un Destino del servidor heredado con Trigger OnConnect y sin fsUuid
  Cuando se conecta su disco
  Entonces no se lanza nada; el manual y el programado sí funcionan

Escenario: override con volcado
  Dado un Destino de servidor completo sin volcado
  Cuando el superadmin lanza una Ejecución con override que añade el volcado y sin reauthProof
  Entonces 403 reauthentication_required

Escenario: permiso denegado, usuario normal
  Cuando "luis" (user) pide POST /api/exports/targets/{id}/runs de un Destino del servidor
  Entonces 404 target_not_found

Escenario: error, Ejecución en curso
  Dada una Ejecución Running del Destino
  Cuando se pide otra
  Entonces 409 export_run_active con su runId
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Ventanas del cron con zona y cambio de hora, acumulación, `OnConnectMinInterval` (reloj falso) |
| Integración | Rutas y trabajos con PostgreSQL y un `tmpfs` |

## Notas de diseño
- Las Ejecuciones automáticas del servidor no tienen principal humano: se auditan como Sistema con el Destino; la configuración la hizo un superadmin en Sesión `Pwa`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
