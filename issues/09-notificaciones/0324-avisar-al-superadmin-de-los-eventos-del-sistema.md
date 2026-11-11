---
id: 0324
titulo: Avisar a los superadmins del disco casi lleno, del mantenimiento fallido y de los Jobs atrasados, sin datos ajenos
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0025]
depende_de: [0318, 0322, 0323]
estado: pendiente
---

## Contexto
Decisión del usuario: canal del sistema para el superadmin (disco lleno, mantenimiento fallido, backups atrasados de cualquier Dispositivo), sin datos de ficheros ajenos; cada usuario solo recibe lo suyo. Ver [notifications.md §2.2](../../docs/modules/notifications.md#22-destinatarios-por-rol).

## Alcance
- Destinatarios: los superadmins `Active` (`IIdentityQueries.ListUsersAsync`) en el momento del evento.
- `BlobStoreCapacityLow`/`StagingCapacityLow` → `system.disk_low` (`Critical`, renotifica a las 24 h por episodio).
- `*MaintenanceFailed` → `system.maintenance_failed` (agrupado por módulo y trabajo).
- `BackupJobOverdue` de cualquier Dispositivo → `system.backups_overdue` agregado por superadmin y hora: «{n} Jobs atrasados en {m} Dispositivos».
- Textos sin nombres de Dispositivos, usuarios, Espacios ni rutas; enlace `health`.

## Fuera de alcance
- Configurar los canales (0325 y PWA 0338, 0339).

## Criterios de aceptación
```gherkin
Escenario: disco casi lleno
  Dados dos superadmins activos
  Cuando se publica BlobStoreCapacityLow
  Entonces cada uno recibe system.disk_low «Queda poco espacio en el almacén de Blobs…» con enlace a /admin/health

Escenario: Jobs atrasados agregados
  Cuando se publican 3 BackupJobOverdue de 2 Dispositivos de usuarios distintos en la misma hora
  Entonces cada superadmin tiene un aviso «3 Jobs atrasados en 2 Dispositivos» sin nombres

Escenario: permiso denegado, usuarios y admins
  Dado "marta" (admin) y "ana" (user)
  Cuando se publica StorageMaintenanceFailed
  Entonces no reciben aviso

Escenario: superadmin desactivado
  Dado un superadmin desactivado
  Cuando se publica un evento del sistema
  Entonces no recibe aviso

Escenario: error, ningún superadmin con el tipo activado
  Cuando todos desactivaron system.maintenance_failed
  Entonces no se crea nada y el manejador no falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Destinatarios por rol y estado; agregación por hora; ausencia de nombres |

## Notas de diseño
- El superadmin ve los detalles en el panel de salud (0168), en su Sesión `Pwa`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
