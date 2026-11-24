---
id: 0387
titulo: Avisar de exports fallidos, atrasados y discos casi llenos, y dejar el éxito en el centro de avisos
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0020]
depende_de: [0316, 0346, 0386]
estado: pendiente
---

## Contexto
Tipos nuevos del catálogo de Notifications: [notifications.md §17](../../docs/modules/notifications.md#17-ampliaciones-de-e10).

## Alcance
- Tipos `export.run_failed` (con `Failed`, `CompletedWithErrors` o `Interrupted`, nunca con `Cancelled`; decisión del usuario D10, auditoría de coherencia del 2026-11-24), `export.run_completed` (solo centro de avisos), `export.overdue` y `export.disk_low` con sus destinatarios (dueño del Dispositivo; superadmins activos para los del servidor), gravedades, plantillas, `{disco}` saneado y oculto con «Ocultar nombres», catálogo cerrado de motivos y enlaces `export-target` y `export-run` (en Android, `inbox`).
- Agregación por Destino y episodio: el episodio de `export.disk_low` es el `DiskLowSince` del evento `ExportDiskLow` (`NoticeSource` `export.disk_low:<targetId>:<diskLowSince>:<userId>`); reconciliación con `IReplicationQueries` y sus `NoticeSource`.
- Preferencias por tipo como el resto del catálogo.

## Fuera de alcance
- Pantallas (0391).

## Criterios de aceptación
```gherkin
Escenario: export fallido del PC
  Cuando una Ejecución del portátil de "ana" acaba Failed(disk_full)
  Entonces "ana" recibe «El export a «Disco azul» falló: disco lleno» con enlace a /exports/runs/{runId}

Escenario: éxito solo en el centro de avisos
  Cuando una Ejecución acaba Completed
  Entonces hay un aviso en el centro de avisos de "ana" y ninguna entrega por sus canales

Escenario: Destino del servidor
  Cuando un export del servidor acaba CompletedWithErrors
  Entonces lo reciben los superadmins activos y no "ana"

Escenario: permiso denegado, nombres de ficheros
  Dada una Ejecución con incidencias sobre ficheros con nombre
  Cuando se crea el aviso
  Entonces no contiene nombres de ficheros ni rutas

Escenario: un aviso por episodio de disco casi lleno
  Dado un ExportDiskLow con DiskLowSince 10:00 repetido por la reconciliación, y otro con DiskLowSince del día siguiente
  Cuando los procesa Notifications
  Entonces hay un export.disk_low por episodio y la repetición no crea otro

Escenario: export interrumpido
  Dado un Destino del PC de "lucia" cuya Ejecución termina Interrupted(disk_disconnected)
  Cuando se publica ExportRunFinished
  Entonces "lucia" recibe export.run_failed con el motivo «disco desconectado»; con Cancelled no se crea ningún aviso

Escenario: error, evento perdido
  Dado un ExportRunFinished Failed que no llegó a Notifications
  Cuando corre la reconciliación
  Entonces se crea el aviso una sola vez
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Destinatarios, plantillas, ocultación, agregación |
| Integración | Reconciliación y entregas con PostgreSQL |

## Notas de diseño
- El admin gestor no recibe avisos de sus asignados (Q123).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
