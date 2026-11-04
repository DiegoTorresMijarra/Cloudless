---
id: 0043
titulo: Exponer los ajustes de Storage con sus valores por defecto y validación al arrancar
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0004, ADR-0005]
depende_de: [0042]
estado: pendiente
---

## Contexto
Storage necesita valores configurables (política por defecto, papelera, gracia del GC, cuota por defecto, límites de miniaturas, intervalos de mantenimiento y proveedor de `IBlobStore`). Igual que Identity ([Q17](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), se leen de configuración con un puerto propio. Ver [storage.md §8](../../docs/modules/storage.md#8-ajustes).

## Alcance
- Puerto `IStorageSettings` en `Storage.Application` y `StorageSettingsSnapshot`.
- Adaptador con `IOptionsMonitor` (sección `Storage`) y validación al arrancar con los rangos de §8; un valor fuera de rango impide arrancar el Host con un mensaje claro.
- Nombres de los ajustes: `DefaultVersioning`, `DefaultTrashDays`, `BlobGcGracePeriod`, `DefaultUserQuotaBytes`, `BlobGcResumeAfter` (1 h), `TransactionRetry` (3 intentos, 50 ms), `MaxNodeDepth`, `ListPageMaxSize`, `Thumbnails.*`, `Maintenance.*`, `BlobStore.*` (storage.md §8).
- Valores por defecto: versionado activado, 10 versiones, 90 días; papelera 30 días; gracia del GC 7 días; cuota de usuario por defecto null; `MaxNodeDepth` 128; `ListPageMaxSize` 500; miniaturas (256 MiB, 100 MP, 60 s, 3 intentos, concurrencia 1); intervalos de §6.13; `BlobStore.Provider = FileSystem` con `RootPath = /data/blobs`.
- `deploy/.env.example` documenta las variables (sin secretos).

## Fuera de alcance
- Edición desde la PWA ([Q17](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Credenciales del motor S3 en el compose (0012, 0047).

## Criterios de aceptación
```gherkin
Escenario: valores por defecto
  Dado una configuración sin sección Storage
  Cuando arranca el Host
  Entonces IStorageSettings devuelve versionado activado con 10 versiones y 90 días, papelera de 30 días y gracia del GC de 7 días

Escenario: valor fuera de rango
  Dado Storage:BlobGcGracePeriod = 0 días
  Cuando arranca el Host
  Entonces el arranque falla con un mensaje que nombra el ajuste y su rango

Escenario: proveedor desconocido
  Dado Storage:BlobStore:Provider = "Ftp"
  Cuando arranca el Host
  Entonces el arranque falla indicando los proveedores admitidos (FileSystem, S3)

# Sin principal: el caso de permiso denegado no aplica a este issue.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación de cada ajuste en sus límites |
| Integración | Arranque del Host con configuración válida e inválida |

## Notas de diseño
- `QuotaWarningPercent` es fijo (80, Q3): se expone como constante, no como ajuste editable.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
