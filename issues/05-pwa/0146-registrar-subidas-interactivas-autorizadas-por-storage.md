---
id: 0146
titulo: Registrar subidas interactivas autorizadas por Storage
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0012, ADR-0007, ADR-0025]
depende_de: [0100, 0107, 0138, 0145]
estado: pendiente
---

## Contexto
Decisión del usuario ([ADR-0028](../../docs/adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)): Ingest acepta una segunda clase de entrada, la **subida interactiva**, autorizada por Storage (`write` sobre la carpeta destino); comparte staging, recálculo de hash, límites y caducidad; la cuota se comprueba contando lo reservado por los backups. Este issue pone el modelo y el registro; la transferencia y la finalización llegan en 0147. Ver [ingest.md §12.1–§12.3](../../docs/modules/ingest.md#121-dos-clases-de-subida).

## Alcance
- Cambios aditivos en `Upload`: `Kind{Backup|Interactive}`, `DeviceId?`, `Sha256?`, `ComputedSha256?`, `NamePolicy?`, `FinalName?`, `IsCurrent?`, índice (`UserId`, `Kind`, `State`); migración del esquema `ingest`. Las de backup no cambian.
- Fachadas aditivas de Storage: `IStorageIngestion.AuthorizeInteractiveUploadAsync(principal, parentNodeId)` y `IStorageIngestion.CheckQuotaAsync(spaceId, userId, bytes)` (sin bloquear ni reservar).
- Caso de uso `RegisterInteractiveUploads` y `POST /api/uploads/interactive` (ingest.md §12.3): solo Sesión `Pwa`; validación del lote con errores por elemento; autorización; comprobación previa de cuota (`507` para todo el lote); `MaxRegisteredUploadsPerUser`; subidas en `Ready` con `batchId`.
- `GET /api/uploads/limits`.
- `POST /api/uploads/{uploadId}/cancel` y `DELETE /api/uploads/interactive/{batchId}` (solo interactivas propias).
- Caducidad de las interactivas `Ready` sin usar a las `InteractiveGrantMaxAge` en `ExpireInactiveUploads`.
- `UploadCommitted` y `UploadFailed` ganan `Kind`; los manejadores de Backup ignoran los de `Kind = Interactive`.

## Fuera de alcance
- tus y finalización de las interactivas (0147). Cliente y pantallas (0158, 0159).

## Criterios de aceptación
```gherkin
Escenario: registrar un lote
  Dado "lucia" en Sesión Pwa con write en "Docs"
  Cuando llama a POST /api/uploads/interactive con dos ficheros "a.pdf" (1 MB) e "img/b.jpg" (2 MB)
  Entonces responde 201 con un batchId y un uploadId por fichero, y las dos subidas están Ready con Kind Interactive, sin DeviceId ni reserva

Escenario: errores por elemento
  Dado el mismo lote con un tercer elemento "x/../y.txt" y un cuarto repetido "a.pdf"
  Cuando se registra
  Entonces esos dos tienen error invalid_path y duplicate_entry y los otros dos tienen uploadId

Escenario: error, no cabe en la cuota contando lo reservado por los backups
  Dado "Docs" en un Espacio con cuota 10 GB, 7 GB usados y 2,5 GB reservados por una Ejecución de backup
  Cuando "lucia" registra un lote de 1 GB
  Entonces responde 507 quota_exceeded con scope space y missingBytes, y no se registra nada

Escenario: el superadmin sube a un Espacio ajeno
  Dado el superadmin en Sesión Pwa
  Cuando registra una subida en "Lucía/Docs"
  Entonces se registra y se audita storage.superadmin.access

Escenario: permiso denegado sin write
  Dado "pablo" con solo read en "Docs"
  Cuando registra una subida en "Docs"
  Entonces responde 403 node_action_denied y se audita

Escenario: permiso denegado a un Token y a una Sesión Device
  Dado un Token de "lucia" con write y un Dispositivo de "lucia"
  Cuando cada uno llama a POST /api/uploads/interactive
  Entonces el Token recibe 403 interactive_session_required y el Dispositivo, 403 session_kind_not_allowed

Escenario: cancelar un lote
  Dado un lote registrado de "lucia"
  Cuando llama a DELETE /api/uploads/interactive/{batchId}
  Entonces sus subidas no terminales pasan a Cancelled; con el batchId de otro usuario responde 404
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Validación del lote (tabla); máquina de estados con `Kind` |
| Aplicación | Registro con cada error y permiso; comprobación previa de cuota; límites por usuario |
| Integración | Los escenarios con PostgreSQL; migración sin tocar las subidas de backup existentes; la suite de E4 sigue en verde |
| Arquitectura | Ingest sigue sin referenciar `Backup.Contracts` |

## Notas de diseño
- La comprobación previa usa el tamaño completo aunque el destino tenga el versionado desactivado; es conservadora (ingest.md §12.3).
- En la Sesión `Pwa`, el superadmin y el admin asignado usan sus bases, auditadas; ninguna otra sesión registra subidas interactivas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
