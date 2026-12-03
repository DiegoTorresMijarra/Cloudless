---
id: 0421
titulo: Disparar la réplica por pauta o a demanda, con ventana horaria, ancho de banda, limitador compartido y atraso
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0015]
depende_de: [0367, 0417]
estado: pendiente
---

## Contexto
Decisiones del usuario: pauta por vínculo (intervalo o cron simple, diaria por defecto) y «ejecutar ahora»; límite de ancho de banda y ventana horaria opcionales por Destino; el `IExportThrottle` compartido de E10 evita degradar los backups. Ver [replication-s3.md §13](../../docs/modules/replication-s3.md#13-disparos-pauta-ventana-y-ancho-de-banda).

## Alcance
- `ScheduleReplicas` (cada minuto): `ScheduleDueSince` al vencer la pauta; una Ejecución por vínculo cuando el Destino puede; las ocurrencias perdidas no se acumulan. Entre varios vínculos vencidos, el de `ScheduleDueSince` más antiguo (a igualdad, `Position`).
- **Espera tras un fallo** por vínculo (revisión del PR #23): tras `Failed` o `Interrupted` (salvo `window_closed`, `Cancelled` y `lease_lost`), sin automáticas hasta `RetryNotBefore = fin + min(15 min × 2^(n − 1), 24 h)`; una Ejecución correcta pone el contador a 0; «ejecutar ahora» no espera.
- `RequestReplicaRun` por vínculo o por Destino (vínculos activos en orden), con `MaxRunOpensPerTargetPerHour`; rutas `…/runs`.
- Ventana: no se arranca fuera; al cerrarse, parada limpia en 2 min como mucho → `Interrupted(window_closed)` sin aviso.
- `IReplicaUploadThrottle` por Destino; la lectura con el `IExportThrottle` de la instancia (bajada a 8 MiB/s con backups subiendo).
- `ManualRunRequired`: sin automáticas hasta una Ejecución manual de un humano.
- `DetectReplicaOverdue` (cada hora): `OverdueSince` con `max(3 × periodo, 48 h)` y `ReplicaOverdue` una vez por episodio.

## Fuera de alcance
- Eventos y avisos (0432, 0433), MCP (0435).

## Criterios de aceptación
```gherkin
Escenario: pauta diaria
  Dado un vínculo con Interval de 24 horas cuya última Ejecución terminó ayer a las 03:00
  Cuando son las 03:01 de hoy
  Entonces se crea una Ejecución

Escenario: sin acumular
  Dado un Destino deshabilitado tres días con un vínculo diario
  Cuando se habilita
  Entonces se lanza una sola Ejecución

Escenario: vínculo que falla siempre
  Dado dos vínculos vencidos del mismo Destino, A que acaba de fallar por tercera vez y B vencido desde hace 2 horas
  Cuando ScheduleReplicas elige
  Entonces lanza B, y A no vuelve a lanzarse antes de 60 minutos

Escenario: el vencido más antiguo primero
  Dado los vínculos C vencido hace 5 horas y D vencido hace 1 hora, sin fallos
  Cuando solo cabe una Ejecución
  Entonces se lanza C

Escenario: ventana
  Dado una ventana de 01:00 a 06:00
  Cuando la pauta vence a las 14:00
  Entonces la Ejecución espera a la 01:00

Escenario: cierre de la ventana
  Dado una Ejecución en curso a las 05:59 con una ventana hasta las 06:00
  Cuando llegan las 06:00
  Entonces termina Interrupted(window_closed) y lo subido queda registrado

Escenario: backups en curso
  Dado una Ejecución de backup en Uploading
  Cuando la réplica lee Blobs
  Entonces la lectura total no supera 8 MiB/s

Escenario: ancho de banda
  Dado un Destino limitado a 1 MiB/s
  Cuando sube 60 MiB
  Entonces tarda al menos 55 s

Escenario: atrasado
  Dado un vínculo diario sin Ejecución correcta en 73 horas
  Cuando se ejecuta DetectReplicaOverdue
  Entonces se marca OverdueSince y se publica ReplicaOverdue una vez

Escenario: permiso denegado
  Dado un admin en su Sesión Pwa
  Cuando pide ejecutar ahora un vínculo
  Entonces 403 superadmin_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Pauta, ventana que cruza la medianoche, cambio de hora, atraso con reloj falso |
| Integración | Disparos, limitadores y parada por ventana con el motor local |

## Notas de diseño
- El periodo de un cron para el atraso es el intervalo entre sus dos próximas ocurrencias.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
