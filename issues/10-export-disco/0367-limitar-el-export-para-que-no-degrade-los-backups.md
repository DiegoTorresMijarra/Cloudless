---
id: 0367
titulo: Limitar el export del servidor para que no degrade los backups
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0019, ADR-0013]
depende_de: [0366]
estado: pendiente
---

## Contexto
Decisión del usuario: un export enorme no puede degradar los backups. Ver [replication.md §9.8](../../docs/modules/replication.md#98-prioridad-y-límites-dos).

## Alcance
- `IExportThrottle` **único para toda la instancia** (cubo de fichas *singleton*, compartido después por el endpoint de contenido del PC, 0377) con `MaxReadBytesPerSecond` (64 MiB/s en total) y `ThrottledReadBytesPerSecond` (8 MiB/s) mientras `IBackupQueries.CountActiveUploadingRunsAsync()` > 0 (consulta nueva en Backup, cada 30 s).
- Un export del servidor a la vez (`MaxConcurrentServerExports`); `MaxRunDuration` (72 h) → `Interrupted(max_duration)`.
- Cifras como configuración (**propuestas locales**).

## Fuera de alcance
- Límites de los endpoints del PC (0377).

## Criterios de aceptación
```gherkin
Escenario: backup en curso
  Dado un export leyendo a 64 MiB/s
  Cuando empieza una Ejecución de backup en Uploading
  Entonces en menos de 30 s el export baja a 8 MiB/s y vuelve a subir cuando termina

Escenario: dos Destinos del servidor
  Cuando se lanzan exports en dos Destinos del servidor
  Entonces el segundo espera en Preparing hasta que termine el primero

Escenario: permiso denegado, cambiar los límites
  Cuando un admin intenta cambiar MaxReadBytesPerSecond desde la API de ajustes
  Entonces no existe como ajuste de negocio (configuración de infraestructura)

Escenario: error, Ejecución demasiado larga
  Cuando una Ejecución supera MaxRunDuration
  Entonces acaba Interrupted(max_duration) y la siguiente sigue por hash
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Cubo de fichas con reloj falso y cambio de tasa |
| Integración | Medida de la tasa con un backup simulado en curso |

## Notas de diseño
- `CountActiveUploadingRunsAsync` es aditiva en `IBackupQueries` ([backup.md §19](../../docs/modules/backup.md#19-ampliaciones-de-e10)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
