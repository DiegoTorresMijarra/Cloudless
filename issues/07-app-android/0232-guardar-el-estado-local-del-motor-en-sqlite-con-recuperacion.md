---
id: 0232
titulo: Guardar el estado local del motor en SQLite con recuperación sin borrados y la concesión de una sola Ejecución
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
ADR-0010: índice local en SQLite. Tablas y reglas de [app-android.md §5](../../docs/modules/app-android.md#5-estado-local-sqlite), basadas en las de E6 ([agente-pc.md §3](../../docs/modules/agente-pc.md#3-estado-local-sqlite)). Un índice perdido o corrupto nunca propaga borrados.

## Alcance
- Adaptador `SqliteEngineStateStore` en `:devicecloud-backup` con el SQLite del *framework* (sin Room, Q105) en `noBackupFilesDir/engine/state.db`: WAL, `synchronous=FULL`, `foreign_keys=ON`, `secure_delete=ON`; migraciones numeradas.
- Tablas de §5.2: `AgentConfig`, `JobCopy`, `SourceState` (con `Kind`, `AccessState`, `VolumeIdentities`), `IndexEntry`, `LocalRun`, `LocalPendingPlan`, `LocalRunBatch`, `LocalRunEntry`, `LocalRunIssue`, `StatusNote`, `RunLease`, `AlertState`, `UpdateState`.
- `PRAGMA quick_check` al abrir; base corrupta o migración fallida → renombrar a `state.db.corrupt-<fecha>` (se conserva una), base nueva, `AgentConfig` desde la credencial y **todas** las fuentes sin línea base. Esquema más nuevo que el motor → no arranca y deja el motivo en el estado.
- Pasa la suite de contrato de `EngineStateStore` (0227) en Robolectric.
- **`RunGate`** en `:engine` (movido aquí desde 0243 en la revisión del PR #16, B4, para que exista antes de la pauta de 0241): `Mutex` del proceso más la fila `RunLease` (y `PendingUserRun`) tomada con `BEGIN IMMEDIATE`; `OwnerBootId` = `AppEnvironment.processBootId`: una concesión de **otro arranque** queda libre al momento (N5); dentro del mismo arranque, renovación cada 30 s y caducidad a los 90 s (**propuesta local**); `tryAcquire`, `renew`, `release` y la anotación de un «copiar ahora» rechazado ([app-android.md §7.6](../../docs/modules/app-android.md#76-una-sola-ejecución-a-la-vez)).

## Fuera de alcance
- Uso de las tablas y de `RunGate` por el motor y los trabajos (0237–0243).

## Criterios de aceptación
```gherkin
Escenario: transacción por resultado
  Dado una entrada del lote clasificada unchanged
  Cuando el motor guarda el resultado
  Entonces LocalRunEntry y IndexEntry cambian en la misma transacción

Escenario: error, base corrupta
  Dado state.db con páginas corruptas
  Cuando se abre
  Entonces se renombra, se crea una base nueva, AgentConfig se rehace desde la credencial y ninguna fuente tiene línea base

Escenario: índice rehecho no borra
  Dado la base rehecha tras una corrupción
  Cuando el motor prepara la siguiente Ejecución con ficheros que faltan respecto al servidor
  Entonces no hay ningún candidato a borrado

Escenario: error, esquema más nuevo
  Dado una base de un esquema mayor que el del motor (APK anterior instalado a mano)
  Cuando se abre
  Entonces el motor no arranca y el estado dice que hay que instalar la versión correcta

Escenario: permiso denegado al resto de apps
  Dado la base en noBackupFilesDir
  Cuando otra app intenta abrirla
  Entonces el sistema se lo deniega

Escenario: concesión de un arranque anterior
  Dado una RunLease con OwnerBootId de un proceso que ya murió y HeartbeatAt de hace 10 s
  Cuando un tramo del nuevo arranque llama a tryAcquire
  Entonces la obtiene al momento, sin esperar a los 90 s

Escenario: permiso denegado a una segunda Ejecución
  Dado una RunLease del arranque actual renovada hace 10 s
  Cuando otro trabajo del mismo proceso llama a tryAcquire para «copiar ahora» el Job "Fotos"
  Entonces no la obtiene y "Fotos" queda en PendingUserRun

Escenario: sin secretos en la base
  Dado una base tras vincular y hacer una Ejecución
  Cuando se buscan el refresh token y el access token en el fichero
  Entonces no aparecen
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `EngineStateStore` con Robolectric |
| Integración (Robolectric) | Migraciones desde cada versión, base corrupta, esquema más nuevo, búsqueda de secretos en el fichero |
| Unidad (JVM) | `RunGate` con el reloj controlable: otro arranque, mismo arranque renovado y caducado, rechazo y anotación |

## Notas de diseño
- `CorruptStateCopiesKept` = 1 (**propuesta local**): el móvil tiene menos espacio que un PC.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
