---
id: 0138
titulo: Leer desde Settings los ajustes de negocio de Identity, Storage, Backup e Ingest
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0029, ADR-0022]
depende_de: [0019, 0043, 0050, 0106, 0107, 0137]
estado: pendiente
---

## Contexto
Cada módulo lee hoy sus ajustes de la configuración con su puerto (`IIdentitySettings`, `IStorageSettings`, `IBackupSettings` e `IIngestSettings`). Con [ADR-0029](../../docs/adr/0029-ajustes-de-negocio-en-base-de-datos.md), los ajustes de negocio del catálogo de [settings.md §2](../../docs/modules/settings.md#2-catálogo-de-ajustes) pasan a leerse de Settings sin cambiar los puertos ni a sus llamantes; los de infraestructura siguen en configuración.

## Alcance
- Una `ISettingCatalogContribution` por módulo con sus entradas del catálogo (Storage, Backup, Identity e Ingest) y las `ISettingRuleContribution` de settings.md §2 (`MaxPatchBytes ≤ MaxFileBytes ≤ MaxStagedBytesPerDevice` y `≤ MaxStagedBytesPerUser`).
- Adaptadores de los puertos de ajustes de cada módulo: combinan `ISettingsReader` (negocio) con `IOptionsMonitor` (infraestructura) en un objeto tipado cacheado por `Revision`. Los valores de negocio dejan de validarse al arrancar en su módulo (los valida Settings); los de infraestructura, no.
- Los ajustes nuevos de E5 que son de negocio: `Storage:Zip:MaxBytes`, `Storage:Zip:MaxFiles`, `Ingest:MaxConcurrentPatchesPerUser`, `Ingest:MaxOpenUploadsPerUser`, `Ingest:MaxStagedBytesPerUser` (los usan 0142 y 0146–0147).
- Documentar en el `.env.example` de `deploy/` que esas variables solo siembran el valor inicial.

## Fuera de alcance
- Ajustes que siguen en configuración (settings.md §2, «Fuera del catálogo»), incluida la retención de la auditoría (`Audit:RetentionDays`), que solo se cambia por configuración y con reinicio (decisión del usuario D1, 2026-11-07). Pantalla (0167).

## Criterios de aceptación
```gherkin
Escenario: un valor por defecto editado se aplica sin reiniciar
  Dado Storage:DefaultTrashDays = 30
  Cuando el superadmin lo cambia a 7 y después crea un Espacio
  Entonces el Espacio nuevo tiene TrashDays = 7 y los Espacios existentes conservan el suyo

Escenario: el umbral de borrado masivo editado llega a Backup sin reiniciar
  Dado Backup:MassDeletionMaxFiles = 100
  Cuando el superadmin lo cambia a 50
  Entonces IBackupSettings.Current.MassDeletionMaxFiles devuelve 50 en el siguiente caso de uso, y un caso de uso que empezó antes termina con 100

Escenario: error, regla entre ajustes de Ingest
  Dado Ingest:MaxFileBytes = 10 GiB
  Cuando el superadmin intenta fijar Ingest:MaxPatchBytes = 20 GiB
  Entonces responde 400 invalid_setting_value con la regla MaxPatchBytes ≤ MaxFileBytes

Escenario: un ajuste de infraestructura no aparece
  Dado el superadmin
  Cuando llama a GET /api/admin/settings
  Entonces la lista no incluye Storage:BlobStore:Provider, Ingest:Staging:RootPath, Identity:PublicUrls ni Identity:LockoutScope

Escenario: permiso denegado, un admin no cambia la política de bloqueo
  Dado un admin en Sesión Pwa
  Cuando llama a PUT /api/admin/settings/Identity:LockoutDuration
  Entonces responde 403 superadmin_required y el bloqueo sigue con su duración
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada adaptador devuelve el valor de Settings para los de negocio y el de configuración para los de infraestructura; caché por `Revision` |
| Integración | Los escenarios con el Host completo; las suites de Identity, Storage, Backup e Ingest siguen en verde con los valores sembrados |
| Arquitectura | Solo las `Infrastructure` de los módulos referencian `Settings.Contracts` |

## Notas de diseño
- El catálogo exacto está confirmado por el usuario ([Q91](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07); añadir o quitar un ajuste solo cambia la contribución del módulo.
- Bajar un límite no corta operaciones en curso (settings.md §2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
