---
id: 0125
titulo: Detectar Jobs atrasados y publicar BackupJobOverdue
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0013, ADR-0020]
depende_de: [0123]
estado: pendiente
---

## Contexto
Decisión del usuario: el servidor no dispara nada, pero detecta los Jobs atrasados (sin Ejecución correcta en N veces el intervalo) y publica un evento para E9. Ver [backup.md §6.12](../../docs/modules/backup.md#612-trabajos-periódicos).

## Alcance
- Trabajo `DetectOverdueJobs` (cada hora, con `IBackupMaintenanceLock`): Jobs activos de Dispositivos `Active` cuya referencia —`max(LastSuccessfulRunAt, CreatedAt, última activación)`— es anterior a `OverdueFactor` (3, propuesta local) × intervalo nominal (0104).
- Un episodio por Job: `OverdueSince = ahora` y `BackupJobOverdue` solo si `OverdueSince` era null; se limpia con la siguiente Ejecución correcta (0119: `Completed`, o `CompletedWithErrors` con algún `link` o subida confirmados, o sin entradas nuevas y sin ningún `denied`; [Q78](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), provisional).
- `overdueSince` en las respuestas de Jobs (0109).
- `kind = detect-overdue` en `POST /api/admin/backup/maintenance/{kind}` (0123).

## Fuera de alcance
- Aviso al usuario (E9). Panel de estado (0127).

## Criterios de aceptación
```gherkin
Escenario: Job atrasado
  Dado un Job con pauta de 60 minutos y su última Ejecución correcta hace 4 h
  Cuando corre DetectOverdueJobs
  Entonces OverdueSince queda fijado y se publica BackupJobOverdue una vez

Escenario: no se repite el aviso
  Dado ese Job ya marcado como atrasado
  Cuando vuelve a correr DetectOverdueJobs
  Entonces no se publica otro evento

Escenario: una Ejecución con errores y alguna subida confirmada limpia el atraso (Q78)
  Dado el Job atrasado
  Cuando el agente completa una Ejecución completed_with_errors con al menos una subida confirmada
  Entonces OverdueSince vuelve a null

Escenario: Job con cron
  Dado un Job con cron "0 3 * * *" y su última Ejecución correcta hace 2 días
  Cuando corre DetectOverdueJobs
  Entonces no está atrasado (3 × 24 h); a los 3 días y 1 hora sí

Escenario: error, Jobs que no cuentan
  Dado un Job desactivado y otro de un Dispositivo revocado, ambos sin Ejecuciones desde hace una semana
  Cuando corre DetectOverdueJobs
  Entonces no se publica nada

Escenario: permiso denegado al lanzar la detección a mano
  Dado un usuario user
  Cuando llama a POST /api/admin/backup/maintenance/detect-overdue
  Entonces responde 403 y se audita backup.access.denied

Escenario: una Ejecución en la que todo falla no limpia el atraso (Q78)
  Dado el Job atrasado
  Cuando el agente completa una Ejecución completed_with_errors sin ninguna entrada confirmada
  Entonces OverdueSince no cambia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Detección con fakes y reloj controlado: intervalo, cron, episodios |
| Integración | PostgreSQL con `TimeProvider` controlado |

## Notas de diseño
- `OverdueFactor` y la frecuencia: propuestas locales. El intervalo nominal de un cron es el mayor hueco entre disparos en los próximos 14 días (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
