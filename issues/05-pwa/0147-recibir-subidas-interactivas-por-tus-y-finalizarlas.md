---
id: 0147
titulo: Recibir subidas interactivas por tus y finalizarlas con su política de conflicto
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0012, ADR-0004]
depende_de: [0117, 0124, 0126, 0146]
estado: pendiente
---

## Contexto
La subida interactiva usa el mismo endpoint tus `/uploads`, el mismo staging y la misma finalización que la de backup, con las diferencias de [ingest.md §12.4 y §12.5](../../docs/modules/ingest.md#124-transferencia): principal `Pwa` del mismo usuario, solo `uploadId` obligatorio en los metadatos, hash del cliente opcional ([Q93](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), límites por usuario y política de conflicto al crear la Versión.

> **Nota de cambio (auditoría de coherencia, 2026-11-24, hallazgo I4)**: el filtro de versión de 0108 solo actúa sobre las Sesiones `Device`, así que las peticiones de la Sesión `Pwa` a `/uploads` y `/api/uploads/*` no reciben `426` aunque no lleven `DeviceCloud-Protocol`.

## Alcance
- Creación del recurso tus para `Kind = Interactive`: principal `Pwa` y propietario de la subida (si no, `404`); sin `DeviceCloud-Protocol`; metadatos `uploadId` obligatorio y `size`, `mtime` y `sha256` comparados si vienen; `MaxOpenUploadsPerUser`, `MaxStagedBytesPerUser` (`429 user_staging_limit`) y admisión global en el staging.
- `PATCH` con la puerta de concurrencia por usuario (`MaxConcurrentPatchesPerUser`).
- Finalización: hash recalculado (con comparación solo si la concesión trae `Sha256`), `StoreBlobAsync`, `EnsureFolderPathAsync` y `CommitVersionAsync` con `NamePolicy` y `MakeCurrent = true` (0145) y sin reserva; resultados a estados de ingest.md §12.5. Con `MakeCurrent`, una «nueva Versión» de un fichero más antiguo que la actual pasa igualmente a ser la actual (decisión del usuario en [Q89](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, 2026-11-07).
- `GET /api/uploads/{uploadId}` y `POST /api/uploads/{uploadId}/finalize` para el propietario `Pwa` de una interactiva, con `finalName`, `isCurrent`, `nodeId` y `versionId`.
- Límite `InteractiveTusRequestsPerMinute` por usuario en el limitador de 0126.

## Fuera de alcance
- Intercalados de concurrencia completos (0174). Cliente tus de la PWA (0158).

## Criterios de aceptación
```gherkin
Escenario: subida completa sin hash del cliente
  Dado una subida interactiva Ready de "a.pdf" (3 MB) en "Docs" con AddVersion
  Cuando el cliente tus de pruebas con un bearer de Sesión Pwa de "lucia" crea el recurso solo con uploadId y envía los 3 MB en dos PATCH
  Entonces se crea la Versión, GET /api/uploads/{uploadId} devuelve committed con finalName "a.pdf", isCurrent true y versionId, y el Blob tiene el SHA-256 recalculado

Escenario: reanudación tras un corte
  Dado una subida interactiva a medias por un corte de red
  Cuando el cliente hace HEAD y continúa desde el Upload-Offset
  Entonces la Versión se crea con el contenido íntegro

Escenario: mantener ambos al finalizar
  Dado "informe.pdf" existente y una subida de "informe.pdf" con CreateWithSuffix
  Cuando termina
  Entonces se crea "informe (1).pdf" y finalName lo indica

Escenario: Versión más antigua que la actual
  Dado "foto.jpg" con Versión actual de mtime 2024-05-01 y una subida interactiva con AddVersion y mtime 2023-01-01
  Cuando termina
  Entonces la Versión nueva es la actual, con SourceMTime igual a la hora del commit (no 2023-01-01), GET /api/uploads/{uploadId} devuelve isCurrent true y la de 2024-05-01 queda como no actual con SupersededAt = ahora

Escenario: reintento de la finalización
  Dado una subida interactiva cuya Versión ya se confirmó con MakeCurrent
  Cuando la finalización se repite (POST /api/uploads/{uploadId}/finalize)
  Entonces no se crea otra Versión y GET /api/uploads/{uploadId} sigue devolviendo committed con isCurrent true

Escenario: error, hash del cliente distinto
  Dado una subida registrada con sha256 que no coincide con el contenido
  Cuando termina el último PATCH
  Entonces responde 460 hash_mismatch y el staging se borra

Escenario: error, límite de staging por usuario
  Dado MaxStagedBytesPerUser = 1 GiB y 900 MiB en subidas abiertas de "lucia"
  Cuando crea el recurso de una de 200 MiB
  Entonces responde 429 user_staging_limit

Escenario: permiso denegado, uploadId de otro usuario o de otra clase
  Dado una subida interactiva de "lucia" y una de backup de su Dispositivo
  Cuando "pablo" en Sesión Pwa crea el recurso de la de "lucia", y "lucia" en Sesión Pwa crea el de la de backup
  Entonces ambas responden 404 upload_not_found y se audita ingest.access.denied

Escenario: permiso denegado, nueva Versión de un fichero con deny write
  Dado "pablo" con write por ACL en "Fotos familia/Docs" de "lucia" y Deny = write sobre "Docs/a.txt"
  Cuando sube "a.txt" con AddVersion y termina el último PATCH
  Entonces la subida queda Failed(denied), no se crea ninguna Versión y el staging se borra (decisión del usuario D5, 2026-11-07)

Escenario: permiso denegado al finalizar por una ACE revocada
  Dado una subida de "pablo" a "Docs" y su write retirado antes del último PATCH
  Cuando termina
  Entonces la subida queda Failed(denied) y el staging se borra
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Finalización con cada resultado de `CommitVersionAsync` y cada `NamePolicy`; con y sin hash del cliente; `MakeCurrent = true` en todas las interactivas |
| Integración | Los escenarios con el cliente tus de pruebas de 0115 usando un bearer de Sesión `Pwa`; la suite de contrato tus (0115) también contra una subida interactiva |

## Notas de diseño
- Sin cabeceras nuevas en la respuesta tus: el resultado se lee con `GET /api/uploads/{uploadId}` (decisión local, ingest.md §12.5).
- `Upload.IsCurrent` se conserva en el modelo (0146), aunque con `MakeCurrent` una interactiva confirmada siempre queda como actual (Q89).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
