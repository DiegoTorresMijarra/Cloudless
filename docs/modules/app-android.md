# App Android (`devicecloud-pwa` en Capacitor y plugin `devicecloud-backup`)

Épica: **E7 App Android** · ADRs: [0002](../adr/0002-monolito-modular-hexagonal.md), [0003](../adr/0003-stack-tecnologico.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0010](../adr/0010-agente-android-capacitor.md), [0012](../adr/0012-protocolo-subida-tus.md), [0013](../adr/0013-motor-backup-incremental.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0026](../adr/0026-link-solo-con-prueba-de-posesion.md), [0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md), [0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md), [0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md), [0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), [0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md), [0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md), [0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md) · Issues: [07-app-android](../../issues/README.md#e7-app-android-07-app-android) · Documentos hermanos: [agente-pc.md](agente-pc.md) (el modelo de E6, que este documento cita en lugar de repetir), [protocolo-backup.md](protocolo-backup.md) (el contrato con el servidor) y las secciones «Ampliaciones de E7» de [identity.md](identity.md#14-ampliaciones-de-e7), [backup.md](backup.md#16-ampliaciones-de-e7), [protocolo-backup.md](protocolo-backup.md#9-ampliaciones-de-e7) y [pwa.md](pwa.md#15-ampliaciones-de-e7)

> Las decisiones del usuario para E7 (entrevista del 2026-11-10, registro en [epica-07.md](../prompts/epica-07.md)) se aplican tal cual. Lo que no sale de ellas ni de los ADRs está marcado como **(decisión local)**, y las cifras propias como **propuesta local**. Lo que depende de medidas en un móvil real va marcado **«propuesta local, a revisar con S3»**: se especifica ya con cifras provisionales y se revisa con el spike S3 ([0006](../../issues/00-spikes/0006-medir-subida-de-5-gb-con-cortes-en-android-real.md)) en los issues 0258 y 0257. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas) (Q105–Q107). En la revisión independiente del PR #16 el usuario decidió U1–U4 (2026-11-10): inicio de sesión en un WebView aislado ([ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)), `keep` propuesto para «Cámara y galería», ficheros sueltos y `org.json` en el motor; se marcan como «decisión del usuario U*n*». Las decisiones U1–U4 de la revisión de E6 (PR #14) se citan como «U*n* de E6».

## 1. Responsabilidad y límites

La **app Android** es la misma PWA de E5 empaquetada con Capacitor 8 (target API 36, mínimo **API 29**) más el plugin Kotlin propio **`devicecloud-backup`**, que contiene el **motor de backup completo** ([ADR-0010](../adr/0010-agente-android-capacitor.md), [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md)). Hace:
- La **vinculación automática** del móvil como Dispositivo desde la app, con la Sesión `Pwa` del usuario, y la custodia de la credencial del Dispositivo **solo en el plugin** (§8).
- Los **orígenes** de Android: árboles SAF, «Cámara y galería» por MediaStore y rutas directas con el acceso a todos los archivos, con sus salvaguardas de borrados (§4).
- El **motor** de ADR-0013 con el protocolo de E4 y sus ampliaciones de E6: índice SQLite, prefiltro, SHA-256 en streaming, plan por lotes, cierre, cliente tus con reanudación, `replan`, `complete` y reconciliación semanal (§6).
- La **ejecución en segundo plano** con la app cerrada: pauta con WorkManager, condiciones «solo Wi-Fi» y «solo cargando», servicio en primer plano `dataSync` o UIDT, Doze y reanudación (§7).
- El **estado** de las copias del móvil dentro de la PWA a través del puente (§9), las **notificaciones locales** (§10) y el **aviso e instalación de actualizaciones** del APK sin autoactualización (§11).

Angular solo configura y muestra el estado a través del puente; el motor funciona con la app cerrada (ADR-0010).

**No** hace (y dónde se hace):

| Fuera de la app Android de E7 | Dónde |
|---|---|
| Crear o editar Jobs, confirmar borrados masivos, ver Ejecuciones e informes | La PWA (E5), también dentro del APK: la Sesión `Device` solo lee sus Jobs ([backup.md §5.1](backup.md#51-permisos)) |
| Restaurar desde el plugin | **No en E7** (decisión del usuario): se descarga desde la PWA con la Sesión del usuario; dentro del APK las descargas se abren en el navegador del sistema (§3.1) |
| Web Push, consulta periódica de avisos del servidor, webhooks | E9 ([ADR-0020](../adr/0020-notificaciones.md)); E7 solo genera avisos locales de sus propias Ejecuciones (§10) |
| Proveedores de documentos en la nube por SAF (Drive, OneDrive…) como origen | Fuera del MVP, como las unidades de red de E6: `client_source_unsupported` (§4.1) **(decisión local)** |
| Autoactualización silenciosa | No existe: instala el usuario con el instalador del sistema (§11) |
| Google Play, FCM | Fuera (ADR-0010, ADR-0020) |
| Cliente `DeviceCloud.Client` | Es .NET; la app usa el **mismo protocolo** con su propio cliente Kotlin (§2) |

### Términos

Se usan los del [glosario](../research/01-glosario.md) (Dispositivo, Job, Ejecución, Origen, Pauta, Plan, Índice local, Manifiesto, Subida, `DeviceRoot`, Versión, SAF, WorkManager, UIDT) y los de [agente-pc.md §1](agente-pc.md#términos) (**línea base de un origen**, **paquete del agente**). Términos propios:

| Término | Definición |
|---|---|
| **Motor** | El código Kotlin que hace el backup (`:engine` y los adaptadores del plugin). Corre en el proceso de la app aunque no haya ninguna pantalla abierta |
| **Puente** | El canal de Capacitor entre la PWA (JavaScript del marco principal) y el plugin (`DeviceCloudBackup`). Solo transporta órdenes y estado (§9) |
| **Concha** | El proyecto Android de la app (`:app`): `MainActivity`, configuración de Capacitor, CSP, navegación, actualización (§3) |
| **Tramo** | Trozo de una Ejecución que corre dentro de un trabajo de WorkManager limitado en el tiempo y que deja todo guardado al terminar para que el siguiente tramo continúe (§7.3) |
| **Confirmación nativa** | Diálogo de Android (no HTML) que el usuario acepta antes de una orden sensible del puente (§3.5) |
| **Origen MediaStore** | El origen especial «Cámara y galería»: imágenes y vídeos que indexa MediaStore, en todos los volúmenes (§4.1) |

## 2. Arquitectura de la app y del plugin

ADR-0002 rige el servidor; la app aplica las mismas reglas a su escala, como el agente PC **(decisión local)**: el motor y sus casos de uso no dependen de Android, todo lo que toca el sistema es un puerto con su adaptador y cada puerto tiene una suite de contrato (ADR-0017).

### 2.1 Piezas y módulos Gradle

Todo vive en `src/Web/devicecloud-pwa/android/` (el proyecto de Capacitor, [arquitectura §2](../research/03-arquitectura-propuesta.md#estructura-de-solución-sugerida)) **(organización: decisión local)**:

| Módulo | Tipo | Contenido | Depende de |
|---|---|---|---|
| `:engine` | Kotlin/JVM puro (sin el SDK de Android en el *classpath*) | Motor: modelo del índice, escaneo sobre puertos, filtros, salvaguardas, plan, cierre, subidas, reconciliación, pauta (cálculo de vencimientos), concesión de una sola Ejecución, credencial y sesión del Dispositivo, canal HTTP, cliente del protocolo y del catálogo, cliente tus, DTOs del protocolo (`app.devicecloud.engine.protocol.v1`) y los **puertos** (§2.3) | OkHttp, `kotlinx-coroutines-core` y `org.json:json` (§2.5) |
| `:devicecloud-backup` | Biblioteca Android, plugin de Capacitor `DeviceCloudBackup` | Adaptadores de plataforma (§2.4), estado SQLite del *framework*, `Worker` y `JobService`, servicio en primer plano, notificaciones, instalador y **puente** (`DeviceCloudBackupPlugin`) | `:engine`, `@capacitor/android`, WorkManager |
| `:app` | Aplicación (`applicationId` **`app.devicecloud.android`**, decisión local) | Concha: `MainActivity`, `capacitor.config`, `BridgeWebViewClient` propio (CSP, navegación), `AuthActivity` del inicio de sesión en su propio proceso (ADR-0034), configuración de seguridad de red y reglas de copia de seguridad | `:devicecloud-backup` |

La PWA es la misma de `src/Web/devicecloud-pwa`, construida con la configuración `android` (§3.1) y copiada a los recursos de `:app` por `npx cap sync android`. En Angular, todo lo nativo pasa por `src/app/shared/native/` (envoltorio tipado del puente, §9); ninguna otra carpeta importa `@capacitor/*`.

### 2.2 Reglas de dependencia

Comprobadas en la CI (issue 0224):
- `:engine` es un módulo JVM: **no puede** referenciar `android.*`, `androidx.*` ni Capacitor (lo impide el compilador). Solo admite las dependencias de §2.5.
- Los adaptadores del plugin (`app.devicecloud.backup.platform`) no importan Capacitor ni `WebView`; solo el paquete `app.devicecloud.backup.bridge` los conoce (prueba que recorre los fuentes, sin dependencia nueva).
- El puente no expone ningún tipo con secretos: los DTOs de `bridge` no tienen campos de token ni de credencial (prueba por reflexión de nombres de campo prohibidos: `token`, `refresh`, `credential`, `secret`, `password`).
- La lista de dependencias resueltas de cada módulo se compara con `android/dependency-allowlist.txt`; una dependencia nueva hace fallar la CI hasta que se apruebe (Q105).
- En la PWA, la prueba de estructura de 0152 se amplía: solo `shared/native` importa `@capacitor/*`.

### 2.3 Puertos de plataforma

En `:engine` (`app.devicecloud.engine.platform`) **(firmas: decisión local)**. Las rutas relativas que cruzan un puerto son las del protocolo (con `/`), ya calculadas por el adaptador. Un nombre cuyos bytes no se pueden decodificar llega como una entrada `UndecodableName` con la ruta de la carpeta que lo contiene: nunca se copia y es `client_invalid_name`.

```kotlin
// Un adaptador por tipo de origen (§4): SAF, MediaStore y ruta directa.
interface SourceReader {
    val kind: SourceKind                                         // Saf | MediaStore | Path
    fun accepts(clientPath: String): Boolean
    suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe   // §4.5: NotFound | AccessLost | Unsupported | Changed | Ok (+ volúmenes ausentes)
    fun enumerate(source: SourceRef): Flow<SourceEntry>          // relativePath, size, mtimeUtc, hidden, virtual, volume; nunca lee contenido
    fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry>  // sin lo que hay bajo una carpeta rechazada; por defecto filtra el listado completo
    fun volumeOf(relativePath: String): String?                  // volumen de una entrada del índice; null fuera de MediaStore
    fun isSingleDocument(source: SourceRef): Boolean             // un documento suelto: su ausencia nunca se confirma
    suspend fun confirmMissing(source: SourceRef, folder: String, names: Set<String>,
                               probe: ProbeCache): Map<String, MissingCheck>          // por carpeta padre; Missing | Present | Unknown | EmptyFolder; regla B2 de §4.5
    suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle        // InputStream con tamaño y mtime al abrir
}

// Credencial del Dispositivo (§8.2).
interface CredentialStore {
    suspend fun load(): StoredCredential?                        // CredentialUnreadable si el Keystore no puede descifrar
    suspend fun save(credential: StoredCredential)               // atómica y durable
    suspend fun delete()
}

// Estado local (§5). Lo implementa el plugin con el SQLite del framework.
interface EngineStateStore { /* transacciones sobre las tablas de §5.2 */ }

// Red y energía (§7.2). Unknown = el sistema no da el dato.
interface DeviceConditions {
    fun unmeteredNetwork(): ConditionState                       // Met | NotMet | Unknown
    fun externalPower(): ConditionState
    fun batteryOptimizationExempt(): Boolean
    fun powerSaveOrIdle(): Boolean                               // Doze o ahorro de batería, para el estado
}

// Programación y ejecución en segundo plano (§7).
interface BackgroundScheduler {
    fun ensurePeriodicTick(intervalMinutes: Int)                 // WorkManager periódico, único
    fun enqueueRun(request: RunRequest)                          // trabajo único por Dispositivo, con restricciones
    fun enqueueUserInitiatedRun(request: RunRequest)             // UIDT (API 34+) o servicio en primer plano desde la app visible
}
interface ExecutionContext {                                     // lo que el sistema da a un tramo en curso
    val deadline: Deadline?                                      // fin del tramo o aviso de onTimeout
    val stopSignal: StopSignal                                   // WorkManager onStopped, onTimeout, «Detener»
    suspend fun promoteToForeground(progress: RunProgress): Boolean   // false si el sistema no lo permite
    suspend fun reportProgress(progress: RunProgress)
}

interface Notifier { fun alert(alert: EngineAlert); fun clear(kind: AlertKind, key: String) }   // §10
interface UpdateInstaller {                                      // §11
    suspend fun inspectApk(file: LocalFile): ApkInspection        // paquete, versionCode, minSdk, certificados de firma
    fun ownSigningCertificatesSha256(): Set<String>
    suspend fun launchInstall(file: LocalFile): InstallLaunch    // NeedsUnknownSourcesPermission | Launched
}
interface AppEnvironment { val appVersion: String; val versionCode: Long; val abi: String; val sdkInt: Int; val paths: EnginePaths
                           val processBootId: String                     // aleatorio por arranque del proceso (§7.6)
                           val legacyExternalStorage: Boolean }         // API 29 con requestLegacyExternalStorage activo (§4.6)
interface EngineClock { fun wallNow(): Instant; fun elapsedRealtime(): Duration }   // elapsedRealtime cuenta el tiempo dormido
```

### 2.4 Adaptadores (en `:devicecloud-backup`)

| Puerto | Adaptador |
|---|---|
| `SourceReader` (SAF) | `DocumentsContract` sobre el árbol (`buildChildDocumentsUriUsingTree`), sin `DocumentFile` (una consulta por carpeta con las columnas necesarias); permisos persistentes con `takePersistableUriPermission` y comprobación en `persistedUriPermissions` (§4.3) |
| `SourceReader` (MediaStore) | `MediaStore.Files` del volumen de cada elemento, filtrado por `MEDIA_TYPE` imagen y vídeo; `MediaStore.getExternalVolumeNames` y `MediaStore.getVersion(context, volumen)` (API 30+; en la API 29, `getVersion(context)` global); lectura con `openFileDescriptor` y `Os.fstat` al abrir (§4.4) |
| `SourceReader` (Documento SAF) | `DocumentsContract` sobre la URI del documento con permiso persistente (§4.1) |
| `SourceReader` (ruta directa) | `java.nio.file.Files.newDirectoryStream`, `android.system.Os.lstat` y `open` con `O_NOFOLLOW`, con `MANAGE_EXTERNAL_STORAGE` (API 30+) o en el modo heredado de la API 29 (§4.6); volumen con `StorageManager.getStorageVolume(File)` y su UUID |
| `CredentialStore` | `AndroidKeyStore` (AES-256-GCM) y fichero en `noBackupFilesDir` (§8.2) |
| `EngineStateStore` | SQLite del *framework* (`SQLiteDatabase`, sin Room) en `noBackupFilesDir/engine/state.db` (§5) |
| `DeviceConditions` | `ConnectivityManager` (`NET_CAPABILITY_NOT_METERED` de la red por defecto), `BatteryManager`/`ACTION_BATTERY_CHANGED` (`EXTRA_PLUGGED`), `PowerManager.isIgnoringBatteryOptimizations`, `isDeviceIdleMode` y `isPowerSaveMode` |
| `BackgroundScheduler`, `ExecutionContext` | WorkManager (`CoroutineWorker`, `setForeground` con tipo `dataSync`) y `JobScheduler` con `setUserInitiated(true)` para UIDT en API 34+ (§7.3) |
| `Notifier` | `NotificationManager` del *framework* con los canales de §10 (con API 29 como mínimo, `NotificationManagerCompat` no aporta nada) |
| `UpdateInstaller` | `PackageManager.getPackageArchiveInfo(…, GET_SIGNING_CERTIFICATES)` y `PackageInstaller` (sesión) |
| `AppEnvironment`, `EngineClock` | `BuildConfig`, `Build.SUPPORTED_ABIS`, `SystemClock.elapsedRealtime()` |

### 2.5 Dependencias (Q105)

Ningún ADR enumera las dependencias de la app. Lista mínima aceptada por el usuario ([Q105](../research/05-preguntas-resueltas.md#q105), resuelta el 2026-11-10), la mínima que exigen las decisiones ya tomadas:

| Dependencia | Dónde | Por qué |
|---|---|---|
| Capacitor 8 (`@capacitor/core`, `@capacitor/android`, `@capacitor/cli`) | PWA y `:app` | ADR-0003, ADR-0010 |
| `androidx.work:work-runtime-ktx` | `:devicecloud-backup` | WorkManager (ADR-0010); trae `kotlinx-coroutines` |
| `com.squareup.okhttp3:okhttp` | `:engine` | `HttpURLConnection` no admite `PATCH`, que tus necesita; OkHttp es JVM puro y respeta la configuración de seguridad de red de Android |
| `org.jetbrains.kotlinx:kotlinx-coroutines-core` | `:engine` | El motor usa corrutinas (`Flow`, `Mutex`, `NonCancellable`) y, al ser JVM, tiene que declararla de forma explícita (decisión del usuario U4, 2026-11-10) |
| `org.json:json` | `:engine`, como `compileOnly` y `testImplementation` | JSON de los DTOs. En el APK se usa la copia de `org.json` que ya trae Android (el artefacto no entra en el APK, para no duplicar clases de la plataforma); en los tests JVM, el artefacto (decisión del usuario U4, 2026-11-10) |
| `androidx.appcompat:appcompat` | `:app` | `MainActivity` extiende la `BridgeActivity` de Capacitor, que es una `AppCompatActivity`; ya la trae Capacitor y se declara como dependencia directa ([Q147](../research/05-preguntas-resueltas.md#q147)) |
| `androidx.webkit` | `:app`, `:devicecloud-backup` | Ya la trae Capacitor; se usa para comprobar `WEB_MESSAGE_LISTENER` (§3.5) |
| Tests: JUnit 4, Robolectric, AndroidX Test (`runner`, `core`, `ext-junit`), UI Automator, `okhttp3:mockwebserver`, `androidx.work:work-testing` | Solo tests | Decisión del usuario (Robolectric, emulador); UI Automator para los selectores del sistema en el emulador; `work-testing`, para probar los trabajos de extremo a extremo, nunca en el APK (Q147) |

**Sin dependencia** (conservador): JSON con `org.json` (sin kotlinx.serialization ni Moshi), SQLite del *framework* (sin Room), cliente tus propio (como Q95 en E6), glob propio (§6.2), inicio de sesión sin AppAuth ni `@capacitor/browser`/`@capacitor/app` (un WebView propio de la concha, §3.3), sin `androidx.browser` (Custom Tabs). El emulador de la CI se lanza con el SDK de Android y un *script* propio, sin acciones de terceros. Las versiones se fijan en el catálogo de versiones de Gradle (`libs.versions.toml`) y en `package-lock.json`.

## 3. La PWA dentro del APK

### 3.1 Origen, carga y navegación

Aceptado por el usuario ([Q106](../research/05-preguntas-resueltas.md#q106), resuelta el 2026-11-10; ADR-0033):
- La PWA se **empaqueta** en el APK y Capacitor la sirve desde su origen local **`https://localhost`** (`androidScheme: "https"`, `hostname: "localhost"`, sin `server.url`). Se construye con `ng build --configuration android`, que fija `runtime: 'capacitor'`.
- La PWA del APK llama a la API del servidor **vinculado** por URL absoluta: `shared/api` recibe la URL base de un `InjectionToken` (`API_BASE_URL`), que en el navegador es `''` (mismo origen, como hasta ahora) y en el APK la da la concha (`getShellConfig()`, §9). El servidor admite CORS para ese origen ([identity.md §14.2](identity.md#142-cors-para-el-origen-de-la-app)).
- **`allowNavigation` vacío**: cualquier navegación del marco principal fuera de `https://localhost` (enlaces, `window.open`, descargas con ticket) la abre el **navegador del sistema**, nunca el WebView. El `Intent` lleva un selector que solo resuelven los navegadores (así otra app con un filtro para el host del NAS no recibe un ticket), sin navegador instalado no pasa nada y se abre como mucho una vez cada 2 s. Así las descargas de E5 (tickets `attachment` de un solo uso, [storage.md §12.4](storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)) se completan en el navegador y quedan en su carpeta de descargas.
- **Marco principal solo en `https://localhost/`** (revisión del PR #16, N1): el `BridgeWebViewClient` de la concha deja cargar en el marco principal **solo** URL cuyo esquema, host y puerto sean exactamente `https://localhost` (puerto por defecto). Las URL `https` de otros orígenes se abren en el navegador del sistema; todo lo demás (`blob:`, `data:`, `javascript:`, `file:`, `content:`, `intent:`, `about:` salvo `about:blank` interno, otros esquemas) se **rechaza** sin abrir nada y se registra **(decisión local)**.
- **Vista previa en el APK** (N2): `<img>`, `<video>` y `<audio>` del contenido de usuario llevan `crossorigin="anonymous"` (el servidor responde con CORS a los tickets de contenido, [identity.md §14.2](identity.md#142-cors-para-el-origen-de-la-app)); **no hay `iframe`** (`frame-src 'none'`): lo que E5 muestra en un `iframe sandbox` (texto, HTML, PDF) se abre en el navegador del sistema, y el **PDF siempre** ahí. `Cross-Origin-Resource-Policy` y `frame-ancestors` del servidor no cambian. La prueba de estructura de la PWA prohíbe en la plataforma nativa cualquier `iframe`, y en el navegador un `iframe` del mismo origen sin `sandbox` **(decisión local)**.
- **Sin *service worker*** en el APK: los recursos ya están en el APK; `provideServiceWorker` solo se registra si no es la plataforma nativa **(decisión local)**.
- **Versión**: la PWA del APK es la de la versión de la app. Al arrancar compara su versión con la del catálogo del servidor (`GET /api/agent-releases`, `version`): si el servidor es más nuevo, aviso «Actualiza la app» (§11); si es más antiguo, aviso «El servidor tiene una versión anterior: algunas funciones pueden fallar». No bloquea **(decisión local)**.

### 3.2 CSP

La CSP de E5 ([pwa.md §12](pwa.md#12-seguridad-del-frontal)) se mantiene, con las fuentes del servidor vinculado. Como la URL del servidor no se conoce al compilar, la **concha** añade la cabecera `Content-Security-Policy` a la respuesta del documento HTML en su `BridgeWebViewClient` (`shouldInterceptRequest` del `index.html`), con los orígenes exactos configurados **(decisión local)**:

```
default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data: <servidores>;
media-src 'self' <servidores>; connect-src 'self' <servidores>; font-src 'self'; object-src 'none';
frame-src 'none'; base-uri 'self'; form-action 'none'; require-trusted-types-for 'script';
trusted-types angular angular#bundler
```

`<servidores>` son los orígenes (`https://host[:puerto]`) de la URL principal y las alternativas. Sin servidor configurado, la CSP no tiene `<servidores>` (la app solo muestra la pantalla de configuración). `base-uri` es `'self'` ([Q147](../research/05-preguntas-resueltas.md#q147), como la PWA servida por el Host): con `'none'` el WebView ignora `<base href="/">` y la recarga en una ruta anidada no pinta la app. Si la cabecera no se pudiera inyectar en alguna versión del WebView, la prueba de 0244 falla y se usa una `<meta>` equivalente generada al arrancar (sin `frame-ancestors`, que no aplica dentro del APK).

En los WebView sin *document start script*, Capacitor inserta su script del puente dentro del `index.html`; en ese caso `script-src` añade el `'sha256-…'` de los scripts en línea de la respuesta, calculado al servirla. La cabecera va en todas las respuestas del origen de la app, y las rutas internas `_capacitor_*` se bloquean (implementado en 0244).

### 3.3 Inicio de sesión (ADR-0034)

Decisión del usuario U1 (2026-11-10, revisión del PR #16; [ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md), que sustituye en este punto la propuesta provisional de Q106):
- Cliente OAuth de primera parte **`devicecloud-android`** ([identity.md §14.1](identity.md#141-cliente-oauth-devicecloud-android)): público, PKCE `S256`, `redirect_uri` exacta **`https://app.devicecloud.invalid/oauth/callback`** (dominio reservado que nunca resuelve), mismos *scopes* que la PWA y **Sesión `Pwa`**.
- `angular-auth-oidc-client` (Q22) se configura con la autoridad del servidor vinculado y ese cliente. Al iniciar sesión, en lugar de navegar, la PWA pide al plugin `openAuthorization({url})`; el plugin solo acepta una URL cuyo origen sea uno de los servidores configurados, cuya ruta sea `/connect/authorize` y cuyos `client_id` y `redirect_uri` sean los de la app.
- La concha abre **`AuthActivity`**: una Activity en su **propio proceso** (`android:process=":auth"`, `WebView.setDataDirectorySuffix("auth")`) con un `WebView` **sin** Capacitor ni ninguna interfaz JavaScript. Su almacén de cookies no se comparte con el WebView de Capacitor y se borra al terminar. `MainActivity` es `singleTop` y la aplicación tiene `taskAffinity=""`, para que ir al gestor de contraseñas y volver por el icono no cierre el inicio de sesión; una segunda `MainActivity` abierta desde el icono sobre la tarea se cierra sin crear el `Bridge`.
- El servidor muestra su propia PWA en `/login` dentro de ese WebView (mismo flujo de E1: cookie `__Host-dc.auth` en el origen del servidor, bloqueo y política de contraseñas sin cambios). `shouldOverrideUrlLoading`, que también ve las redirecciones, compara cada URL con la `redirect_uri` **exacta** (esquema, host, puerto y ruta): si coincide, no la carga, devuelve `code` y `state` y cierra la Activity; si es de los orígenes del servidor, la deja cargar; cualquier otra se bloquea. El plugin emite `authCallback` con la URL reconstruida y la PWA llama a `checkAuth(url)`, que valida `state` y canjea el código en `/connect/token` (CORS) con el `code_verifier`. Cancelar (atrás) cierra la Activity sin resultado.
- Implementación (0245): la promesa de `openAuthorization` se resuelve cuando `AuthActivity` se cierra con la redirección, y el evento `authCallback` se retiene hasta que alguien lo escuche. Se rechaza con `cancelled_by_user` al cerrar sin resultado o si ya hay un inicio de sesión abierto, con `invalid_server_url` si la URL no cumple lo anterior y con `not_configured` si no hay servidor. La URL reconstruida lleva solo `code` (o `error`), `state` e `iss`; una redirección sin `state`, sin `code` ni `error` o con parámetros repetidos se trata como cancelada. `AuthActivity` vacía su almacén al empezar y, al cerrar o cancelar, **antes** de `finish()` (también con `WebStorageCompat.deleteBrowsingData` donde el WebView lo admite); si el sistema la destruye sin cerrarse, lo vacía entonces salvo que haya un inicio de sesión más nuevo, y al arrancar la app borra los restos de un proceso `:auth` que haya muerto si ese proceso no está en marcha.
- Ninguna otra app puede recibir el código: no hay esquema ni enlace que el sistema despache. Se aparta de RFC 8252 (agentes embebidos); por qué se acepta, en ADR-0034.
- El refresh token de la Sesión `Pwa` lo guarda la biblioteca en el almacenamiento del WebView del origen `https://localhost`, que es privado de la app y está excluido de las copias de seguridad (§14). El *access token* sigue solo en memoria. El refresco entre pestañas con Web Locks sigue igual (hay una sola).
- Cerrar sesión en la PWA revoca la Sesión `Pwa` (`POST /api/auth/logout`) y **no** toca la credencial del Dispositivo: las copias siguen.

### 3.4 URL del servidor y certificados (Q107)

- **Primera vez**: la PWA muestra «Conectar con tu servidor» y llama a `configureServer({url, altUrl?})`. El plugin valida `https` (o `http` solo a *loopback* en compilaciones de depuración), sin credenciales ni fragmento (si no, `invalid_server_url`); comprueba que responde `/.well-known/openid-configuration` (si no, `server_not_reachable`) y muestra una **confirmación nativa** con el host, que dice cuál es la «Principal» y cuál la «Alternativa» y marca «(sin comprobar)» la que no respondió; el diálogo ignora los toques si hay algo encima, «Conectar» se activa al cabo de 1 s y en la API 31+ oculta las superposiciones de otras apps (permiso normal `HIDE_OVERLAY_WINDOWS`). No se admite como servidor el origen de la propia app, y la comprobación de que no haya un Dispositivo vinculado y el guardado van en la misma transacción, bajo un bloqueo que compartirá `link`. Lo implementa el issue 0244. Las URL se guardan en el estado del plugin (no son secretas) y la concha recarga la PWA con la CSP nueva. Implementación (0244): la URL es solo el origen (sin ruta, salvo `/`; los literales IPv6 se rechazan porque la CSP no los expresa), basta con que responda una de las dos, la comprobación no sigue redirecciones y una segunda llamada mientras hay otra en curso se rechaza con `cancelled_by_user`.
- Cambiar de servidor con un Dispositivo vinculado exige desvincular antes (§8.5): el plugin lo rechaza con `server_change_requires_unlink`.
- **Varias URL** (ADR-0018): la principal y una alternativa. El motor prueba la principal y, ante error de red (no HTTP), la alternativa, como E6. La PWA usa la que respondió al arrancar **(decisión local)**.
- **Certificados** ([Q107](../research/05-preguntas-resueltas.md#q107), resuelta el 2026-11-10): `network_security_config.xml` confía en las CA del **sistema** y en las **instaladas por el usuario** (`<certificates src="user"/>`), con `cleartextTrafficPermitted="false"`. Así el perfil LAN con CA propia (mkcert) funciona instalando la CA en Ajustes de Android. No hay forma de desactivar la validación ni de aceptar errores TLS en el WebView (`onReceivedSslError` siempre cancela). Las compilaciones de depuración añaden en `<debug-overrides>` una CA de pruebas (§16) que genera la propia compilación, cuya clave privada se descarta tras emitir el certificado de `localhost` de los instrumentados; no llega a publicación.

### 3.5 Puente: quién puede llamar al plugin

Capacitor solo despacha llamadas al plugin que llegan por `addWebMessageListener` desde el **marco principal** y desde los orígenes permitidos (el de la app, más `server.url` y `allowNavigation`, que aquí no existen). Reglas **(decisión local)**:
- `android.useLegacyBridge = false`. Si el WebView no admite `WEB_MESSAGE_LISTENER` (Capacitor caería a `addJavascriptInterface`, que expone el objeto también a los `iframe`), el plugin **se desactiva**: responde `bridge_unsupported` a todo salvo `getDeviceStatus`, y la app pide actualizar el WebView del sistema. Con la API 29 mínima y el WebView actualizable por la tienda del fabricante o por APK, es un caso raro.
- **Respuestas tras el mensaje** **(decisión local)**: Capacitor 8.7.2 entrega el primer mensaje de un documento al plugin antes de guardar a qué documento responder, en la misma tarea del hilo principal. El plugin ejecuta cada llamada después de esa tarea; sin ello, una respuesta rápida (`getShellConfig` al recargar tras configurar el servidor) se perdía y la app quedaba en blanco.
- **WebView mínimo** (0244) **(decisión local)**: la app necesita **Chrome 119** (`WebViewNotice.MINIMUM_VERSION`), que es a lo que compila `ng build --configuration android` y supera lo que pide `WEB_MESSAGE_LISTENER`; `check` falla si el objetivo del build sube por encima (`check-webview-minimum.mjs`). Con un WebView anterior, o sin WebView (no instalado o desactivado), la concha no carga la PWA ni crea el puente y muestra un aviso en español sin JavaScript que dice qué paquete actualizar, con enlace a su ficha si es «Android System WebView» de Google o Chrome; sin WebView, el aviso es texto nativo. Una versión que no se puede leer, y el WebView de Huawei (numeración propia), no bloquean. Las copias en segundo plano no dependen del WebView. No se usa `android.minWebViewVersion` de Capacitor: su página de error la sustituye la carga de la concha y falla sin WebView.
- Ninguna página del servidor puede invocar el plugin: no es el marco principal ni el origen de la app. Un `iframe` de **otro origen** no alcanza el puente, pero uno del **mismo origen** equivale a la página: no tiene `androidBridge` propio, y lo que envía por `parent.androidBridge` Capacitor lo despacha como una llamada del marco principal (desvincular así saca la confirmación nativa; observado en el emulador, 0256). Lo que protege es que en el APK no hay `iframe` (`frame-src 'none'`, §3.1) y que lo delicado pide confirmación nativa.
- **Plugins incluidos de Capacitor** (N1) **(decisión local)**: `CapacitorHttp` y `CapacitorCookies` se **desactivan** en `capacitor.config` con `disabled: true`, que impide registrarlos (`enabled: false` solo evita que sustituyan `fetch` y `document.cookie`, y seguirían siendo invocables): la PWA usa `fetch` del WebView y no necesita compartir cookies. Capacitor registra en código otros dos, que la concha sustituye por plugins propios del mismo nombre que responden `unimplemented` (lista cerrada, con prueba): `SystemBars` (el componente original se carga antes y mantiene los márgenes de las barras del sistema) y `WebView`. El plugin incluido **`WebView`** (`setServerBasePath`, `persistServerBasePath`) permitiría a un XSS cambiar la carpeta desde la que se sirve el origen de la app (por ejemplo, a una del almacenamiento compartido con el acceso a todos los archivos) y heredar el puente: la concha registra un plugin propio con el mismo nombre que responde `unimplemented` a esos métodos y, al arrancar, borra cualquier ruta base guardada, de modo que siempre se sirven los recursos del APK. 0244 comprueba que la sustitución funciona con la versión de Capacitor fijada; si no, se anota en el PR y se abre una pregunta.
- **Confirmación nativa** (`AlertDialog`, no HTML) antes de `configureServer` (muestra el host), de **confirmar** un `link` (tras el canje muestra el nombre del Dispositivo, el host y la **cuenta dueña**, §8.1), de `unlink` y de la instalación de una actualización. Así un XSS en la PWA no puede vincular el móvil a otra cuenta ni a otro servidor sin que el usuario lo vea.
- El puente **nunca** devuelve tokens ni la credencial; tampoco los acepta (la PWA no le pasa su *access token*): el plugin habla con el servidor con su propio cliente HTTP y su propia Sesión `Device`.
- Las rutas que la concha abre desde una notificación (§10) son identificadores de una lista cerrada (`device-status`, `job-runs`, `pending-deletions`, `relink`, `update`) con parámetros validados (UUID); nunca una URL.

## 4. Orígenes

### 4.1 Tipos y `clientPath`

`ClientPath` sigue el formato Android de E5 ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes), validado por 0148): ruta absoluta o URI `content://`. El servidor no cambia **(representación: decisión local)**:

| Tipo | `clientPath` | Permiso | Qué copia |
|---|---|---|---|
| **Árbol SAF** | La URI del árbol tal como la devuelve `ACTION_OPEN_DOCUMENT_TREE`, p. ej. `content://com.android.externalstorage.documents/tree/primary%3ADCIM` | Permiso persistente de lectura sobre la URI | Todo el árbol, recursivo |
| **Cámara y galería** (MediaStore) | Exactamente **`content://media/external/file`** | `READ_MEDIA_IMAGES` y `READ_MEDIA_VIDEO` (API 33+); `READ_EXTERNAL_STORAGE` (API 29–32); además `ACCESS_MEDIA_LOCATION` (§4.3) | Imágenes y vídeos de **todos** los volúmenes externos que indexa MediaStore |
| **Documento SAF** (decisión del usuario U3, 2026-11-10) | La URI del documento tal como la devuelve `ACTION_OPEN_DOCUMENT`, p. ej. `content://com.android.externalstorage.documents/document/primary%3ADocuments%2Finforme.pdf` | Permiso persistente de lectura sobre la URI del documento | Ese fichero; la raíz del origen es el propio documento |
| **Ruta directa** | Ruta absoluta de una carpeta o de un **fichero suelto** (U3), p. ej. `/storage/emulated/0/Documents` o `/storage/1A2B-3C4D/Fotos/a.jpg` | `MANAGE_EXTERNAL_STORAGE` («Acceso a todos los archivos», API 30+), que el usuario activa en Ajustes del sistema; en la API 29, el modo heredado (§4.6) | Todo el árbol (o el fichero), sin el límite de permisos persistentes de SAF y también donde SAF no deja elegir (raíz del almacenamiento, `Download`) |

- **La URI se guarda byte a byte** (revisión del PR #16, N7): la PWA y el servidor guardan `clientPath` exactamente como lo devuelve el selector, sin decodificar ni normalizar (el validador de 0148 ya lo trata como texto opaco); el motor compara la URI por igualdad de cadena.
- **Fichero suelto**: la ruta relativa en el protocolo es el **nombre** del fichero (`COLUMN_DISPLAY_NAME` o el último segmento de la ruta), como un fichero suelto de E6.
- **Proveedores SAF admitidos**: solo `com.android.externalstorage.documents` (almacenamiento interno, tarjetas SD y memorias USB OTG). Un árbol o documento de otro proveedor (Drive, OneDrive, un proveedor de terceros) se omite con `client_source_unsupported`: leerlo descargaría cada fichero de la red **(decisión local, análoga a las unidades de red de E6)**. El **proveedor de descargas** (`com.android.providers.downloads.documents`) queda **excluido** también (N8): sus identificadores (`msf:`, `raw:`) no son estables ni dicen el volumen; la carpeta `Download` se copia como árbol del almacenamiento local o como ruta directa, y el selector rechaza un documento de ese proveedor pidiendo elegirlo desde el almacenamiento interno **(decisión local)**. Los documentos virtuales (`FLAG_VIRTUAL_DOCUMENT`) se omiten con `client_cloud_placeholder_skipped`.
- **`/sdcard` y enlaces** (N8): en las rutas directas se **canoniza solo la raíz** del origen (`File.getCanonicalPath()`: `/sdcard/DCIM` → `/storage/emulated/0/DCIM`) al elegirla en el selector y en cada sonda; los enlaces que aparezcan **dentro** del origen siguen sin seguirse (`client_symlink_skipped`) **(decisión local)**.
- **Perfiles de usuario de Android**: cada perfil (principal, secundario, de trabajo) tiene su propia instalación de la app, su estado, su Keystore y su almacenamiento (`/storage/emulated/<id de usuario>`), así que es **otro Dispositivo**. La app solo lee lo que Android expone a su perfil; una ruta escrita a mano de otro perfil da `client_source_not_found` **(decisión local)**.
- Un `clientPath` que no casa con ningún tipo (por ejemplo, una ruta relativa guardada antes de E5) se omite con `client_source_not_found`.

### 4.2 Selector

Cuando la PWA edita los Jobs de **este** móvil (el Dispositivo del formulario es el del plugin, `getDeviceStatus().deviceId`), el formulario de orígenes de 0169 ofrece, además de escribir la ruta a mano (Q104 para el PC, resuelta aquí para Android):
- **«Elegir carpeta…»**: `pickFolder()` abre `ACTION_OPEN_DOCUMENT_TREE`, toma el permiso persistente y devuelve `{clientPath, displayName, local}`. Con el acceso a todos los archivos activo y una carpeta de un volumen montado, el plugin devuelve en su lugar la **ruta directa** equivalente (`primary:DCIM` → `/storage/emulated/0/DCIM`) y no toma el permiso persistente, para no gastar uno (si otro origen ya lo tiene, se conserva) **(decisión local)**.
- **«Elegir fichero…»** (U3): `pickDocument()` abre `ACTION_OPEN_DOCUMENT`, comprueba el proveedor (§4.1), toma el permiso persistente y devuelve `{clientPath, displayName}`. Con el acceso a todos los archivos activo, devuelve la ruta directa del fichero, como `pickFolder`.
- **«Cámara y galería»**: pide el permiso de medios y, con él, `ACCESS_MEDIA_LOCATION` (§4.3) y añade el origen `content://media/external/file` con el nombre «Cámara y galería» (editable). Decisión del usuario U2 (2026-11-10): al añadirlo, el formulario **propone `keep`** y explica la diferencia con `propagate`: «Liberar espacio» de Google Fotos o la papelera de la galería borran del móvil fotos que siguen en el servidor, y con `propagate` también irían a la papelera del servidor. El usuario puede elegir `propagate`.
- **«Ruta (acceso a todos los archivos)»**: carpeta o fichero; solo si el permiso está concedido; si no, el botón explica qué es y abre Ajustes (`ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION`). Es la «opción avanzada» de la decisión del usuario, y solo se ofrece aquí, nunca en la configuración inicial (ADR-0033). En la **API 29** se ofrece solo si el modo heredado está activo (§4.6); si no, se oculta.
- **Volver a conceder un permiso perdido** (N7): `pickFolder({regrantFor})` y `pickDocument({regrantFor})` abren el selector con `EXTRA_INITIAL_URI` = la URI del origen y solo aceptan el resultado si es **idéntico** byte a byte; así el origen conserva su `clientPath` y su línea base. Si el usuario elige otra cosa, el selector lo dice y no cambia nada (para cambiar de carpeta, se edita el origen y empieza sin línea base).
- **Permisos sin origen**: tras una respuesta buena de los Jobs en `refreshJobs`, el plugin suelta los permisos SAF persistentes que ningún origen use (contando los Jobs desactivados) y que tengan más de 24 h (`persistedTime`), para no quitar el de una elección aún sin guardar ni agotar el límite del sistema. Con una respuesta fallida, sin vínculo o con un Job de la copia ilegible no se suelta ninguno (0248).

Para otro Dispositivo, el formulario sigue con la ruta escrita a mano.

### 4.3 Permisos y su pérdida

| Caso | Detección | Qué pasa |
|---|---|---|
| Permiso SAF revocado (el usuario lo quita, se desinstala el proveedor, se borra la carpeta raíz del árbol), en un árbol o en un documento | La URI no está en `persistedUriPermissions` con lectura, o `SecurityException` al consultar | Sonda `AccessLost`; **sin borrados**; incidencia **`client_source_access_lost`** (nueva, §6.8); el estado del móvil pide volver a conceder el permiso (§4.2) |
| Permiso de medios denegado | `checkSelfPermission` | `AccessLost` para el origen MediaStore |
| `ACCESS_MEDIA_LOCATION` denegado o retirado, con el permiso de medios concedido (salvo API 34+ con acceso a todos los archivos) | El lector lo comprueba **antes de escanear** y vuelve a comprobarlo al acabar de listar y antes de confirmar una ausencia | `AccessLost` para el origen «Cámara y galería» entero: no se calculan hashes ni se envía su plan, **una sola** incidencia `client_source_access_lost`, **sin borrados**, y se conservan línea base e índice. Los demás orígenes se copian igual. Al concederlo, la siguiente Ejecución copia lo que falte (Q147) |
| Acceso **parcial** a fotos (API 34+, «seleccionar fotos»: `READ_MEDIA_VISUAL_USER_SELECTED` sin `READ_MEDIA_IMAGES`) | Comprobación de los tres permisos | Se copian solo los elementos visibles, **sin borrados** y con `client_source_access_lost`: con acceso parcial, todo lo no seleccionado parecería borrado **(decisión local)** |
| Acceso a todos los archivos retirado (API 30+), o `READ_EXTERNAL_STORAGE` denegado o modo heredado inactivo (API 29) | `Environment.isExternalStorageManager()`; en la API 29, `checkSelfPermission` y `Environment.isExternalStorageLegacy()` | `AccessLost` para las rutas directas |

Ninguna pérdida de permiso produce borrados ni cambia la línea base.

**Ubicación de las fotos y los vídeos** (decisión del usuario, 2026-12-25): la app declara `ACCESS_MEDIA_LOCATION`, lo pide junto al permiso de medios y abre cada elemento de MediaStore con `MediaStore.setRequireOriginal`, para no subir en silencio una copia con la ubicación borrada. Sin el permiso, MediaStore rechaza **todo** elemento ajeno, tenga o no ubicación y sea foto o vídeo, así que «Cámara y galería» no se copia hasta que se conceda (Q147). Desde la API 34, el acceso a todos los archivos también da los originales y entonces no se exige el permiso; en las API 29–33 solo vale el permiso. Las rutas directas no se ven afectadas (el acceso a todos los archivos lee el fichero tal cual) y los árboles SAF los lee `ExternalStorageProvider`, que tiene ese mismo acceso. Lo anterior sale del código de MediaProvider de AOSP (Android 11 a 14); falta comprobarlo en un móvil real.

### 4.4 Rutas relativas, nombres y fechas

| Tipo | Ruta relativa en el protocolo | `mtime` |
|---|---|---|
| Árbol SAF | Nombres de documento (`COLUMN_DISPLAY_NAME`) unidos con `/` desde la raíz del árbol | `COLUMN_LAST_MODIFIED` (ms) |
| MediaStore | **`interno/<RELATIVE_PATH><DISPLAY_NAME>`** para el volumen `external_primary` y **`sd-<volumen>/<RELATIVE_PATH><DISPLAY_NAME>`** para los demás (p. ej. `sd-1a2b-3c4d/DCIM/Camera/IMG_1.jpg`). MediaStore exige que `RELATIVE_PATH` empiece por una carpeta estándar (`DCIM/`, `Pictures/`, `Movies/`…), así que el prefijo no colisiona con carpetas del usuario **(decisión local)** | `DATE_MODIFIED` (**segundos**; se envía con `.000Z`); si falta, `DATE_ADDED` |
| Ruta directa | Ruta respecto a la raíz, con `/` | `lstat` (ms, truncado) |

- Las reglas de E4 de rutas y nombres son las de [agente-pc.md §4.5](agente-pc.md#45-rutas-y-nombres-frente-a-las-reglas-de-e4): segmentos de 1–255 caracteres tras NFC, sin control, como mucho 1024 caracteres y 64 niveles (`client_path_too_long`, `client_invalid_name`); dos nombres que solo difieren en mayúsculas o NFC los resuelve el servidor.
- **Fuente de `size` y `mtime`** (revisión del PR #16, N6) **(decisión local)**: el prefiltro del escaneo y la comprobación que se repite **tras** el hash usan la **misma** fuente, para que no se vea un cambio que no existe: en SAF y en MediaStore, las columnas del proveedor (`COLUMN_SIZE`/`COLUMN_LAST_MODIFIED`; `SIZE`/`DATE_MODIFIED`), consultadas otra vez para la repetición; en las rutas directas, `lstat`. Además, al abrir el fichero para el hash se hace `Os.fstat` del descriptor (API 30+, o siempre en rutas directas): el **tamaño que va en el plan es el de los bytes leídos** al calcular el hash, y si no coincide con el de la fuente se repite el hash (como mucho 3 veces, §6.3).
- **`mtime` fijo o poco fiable**: un documento SAF sin `COLUMN_LAST_MODIFIED`, o un elemento de MediaStore cuya `DATE_MODIFIED` no cambia aunque cambie el contenido, se trata siempre como candidato (se calcula su hash en cada Ejecución). Cuando su hash cambia respecto al del índice, se envía como `mtime` la **fecha en que el motor vio el cambio**, guardada en el índice (`IndexEntry.ChangeSeenAtUtc`), y no la del proveedor: así una secuencia A → B → A crea tres Versiones con fechas crecientes y la última no queda como `unchanged` frente a una anterior. Sin `mtime` del proveedor y sin cambio de hash, se reenvía la fecha guardada **(decisión local)**.
- Enlaces simbólicos en rutas directas: no se siguen (`client_symlink_skipped`). Ficheros `IS_PENDING = 1` de MediaStore (se están escribiendo) se omiten sin incidencia y entran en la siguiente Ejecución.

### 4.5 Identidad de la raíz y salvaguardas

Las salvaguardas de E6 ([agente-pc.md §4.7](agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes)) se aplican igual: sin línea base no hay borrados; solo un escaneo **completo** con sonda `Ok` fija la línea base y produce candidatos; la comprobación final (`confirmMissing`) justo antes de enviar el lote; los excluidos se olvidan sin borrar; el umbral de borrado masivo lo aplica el servidor. Si la raíz cambia durante el escaneo, la sonda del final falla o se reconstruye un volumen, el escaneo queda **anulado**: está incompleto y sus candidatos no se usan. Un escaneo incompleto solo por carpetas ilegibles sí copia lo que ha visto; bloquea únicamente los borrados y la línea base ([agente-pc.md §4.2](agente-pc.md#42-escaneo)). Como en el PC, una entrada cuyo fichero solo cambió de mayúsculas o de forma Unicode (misma ruta en el servidor) se olvida del índice **sin** informar un borrado. Cada escaneo lleva un `scanId` nuevo, también al reanudar una Ejecución local. Lo propio de Android **(mecanismo: decisión local)**:

| Tipo | Identidad de la raíz | Sonda |
|---|---|---|
| Árbol SAF | (autoridad, id del documento raíz del árbol). Para el almacenamiento local, el id empieza por el volumen (`primary:` o `1A2B-3C4D:`) | `NotFound` si el volumen no está montado (`StorageManager.getStorageVolumes`, estado `mounted`) o la raíz no existe; `AccessLost` (§4.3); `Unsupported` si el proveedor no es local; `Changed` si la identidad no es la de la línea base; `SuspiciousEmpty` como en E6 |
| Documento SAF (U3) | (autoridad, id del documento) | Como el árbol, con el documento como raíz: `NotFound` si su volumen no está montado o el documento no existe; `AccessLost` si se revocó el permiso. Un documento que no existe **nunca** se informa como borrado sin la regla B2 de abajo (volumen montado con la misma identidad, permiso concedido y carpeta padre listada sin el nombre); como un documento SAF no deja listar su carpeta padre, en la práctica su ausencia es `Unknown` y **un Documento SAF nunca produce borrados**; el estado del móvil dice que el documento falta **(decisión local)** |
| MediaStore | Por **volumen**: (nombre del volumen, `MediaStore.getVersion(context, volumen)`, API 30+). La versión cambia cuando MediaStore **rehace su base de datos**. En la **API 29**, que solo tiene `getVersion(context)` (global), la identidad de todos los volúmenes es esa versión global: si cambia, `Changed` para todos | `NotFound` solo si no hay **ningún** volumen montado, aunque falten todos los de la línea base. Por volumen: si el volumen no está en `getExternalVolumeNames()` (tarjeta extraída), sus entradas del índice **no** son candidatas (como `NotFound` solo para ese volumen); si su versión cambió, **`Changed` para ese volumen** (sin borrados, la línea base se rehace con el escaneo); `AccessLost` (§4.3); `SuspiciousEmpty` si un volumen con línea base no devuelve ningún elemento |
| Ruta directa | En el almacenamiento interno, `primary` + tipo de raíz (carpeta o fichero) + `st_ino` de la raíz canonizada (**propuesta local, a revisar con S3**: si el `st_ino` de la raíz no es estable en el almacenamiento emulado sobre FUSE, se usa solo lo demás). En una tarjeta o USB, UUID del volumen (`StorageVolume.getUuid()`) + tipo de raíz, sin inodo: en FAT/exFAT puede cambiar en cada montaje (agente-pc.md §4.4). Allí la comprobación por carpeta del escaneo usa el dispositivo y la ausencia de enlaces, y un nombre solo es `Missing` si falta en dos listados seguidos. Para un fichero suelto, la raíz es el fichero | Como E6 en Linux |

**Comprobación final de un borrado (regla B2, revisión del PR #16)** **(mecanismo: decisión local)**. `confirmMissing` devuelve **`Missing` solo si se cumplen las tres condiciones**; en cualquier otro caso devuelve `Unknown` (o `Present` si encuentra el fichero), y un `Unknown` **nunca** se informa como borrado (la entrada queda `Confirmed` y se vuelve a evaluar en la siguiente Ejecución):
1. **Sonda nueva** de la raíz del origen y, en MediaStore, del volumen del elemento (cacheada por lote en `ProbeCache`, como mucho una por origen y volumen y lote) que da `Ok` con la **misma identidad** que la línea base.
2. El **permiso** sigue concedido (SAF persistente, medios completo, acceso a todos los archivos o modo heredado).
3. La **carpeta padre** existe y su listado **no** contiene el nombre; si el padre no existe, se sube por los antepasados hasta encontrar uno que exista y no contenga el siguiente segmento, y la **raíz** tiene que existir.

Cómo se aplica **(mecanismo: decisión local)**:
- `confirmMissing` recibe **juntos los nombres de una misma carpeta padre** (`folder` es `""` o la ruta sin `/` final) y la lista una sola vez. El permiso y el listado se comprueban en cada llamada, y el permiso y el volumen (o la raíz) **se vuelven a comprobar después de listar**, antes de dar `Missing`.
- La sonda es una por lote, así que el adaptador comprueba además en cada llamada que la **raíz viva** sigue siendo la de la línea base (es barato: un `stat` o una consulta del documento raíz). Lo mismo con la versión de MediaStore y el acceso parcial.
- Los nombres se comparan en **NFC y sin distinguir mayúsculas** (`sameName`), el del fichero y los de las carpetas padre.
- Si el nombre lo ocupa ahora una carpeta, o un padre es ahora un fichero, la respuesta es `Unknown`. En MediaStore, un `.pending-<n>-<nombre>` en el disco da `Unknown`.
- Cualquier fallo del listado (excepción, `SecurityException`, cursor nulo, `File.list()` nulo, `EXTRA_ERROR` o `EXTRA_LOADING`) da `Unknown`; en `enumerate`, una entrada `UnreadableDirectory`.
- **En SAF, un listado vacío no es evidencia de ausencia** (decisión del usuario, 2026-12-25): el proveedor de almacenamiento local devuelve un cursor vacío, sin `EXTRA_ERROR`, cuando no ha podido leer la carpeta. Si el listado que probaría la ausencia (la carpeta padre o, si esta ya no está, el antepasado más cercano) viene vacío, la respuesta es `Unknown`. Una carpeta eliminada sigue dando `Missing` si ese antepasado lista algo. Consecuencia aceptada: vaciar una carpeta sin eliminarla (o eliminar la única entrada de su antepasado) no propaga esos borrados. `SafSourceReader` responde en ese caso `EmptyFolder`, que se trata como `Unknown` a todos los efectos y además deja **una** incidencia `client_source_suspicious_empty` por carpeta y Ejecución (Q147): `relativePath` es la carpeta padre por la que se preguntó (vacío para la raíz), aunque la que venga vacía sea un antepasado.
- Si al enumerar no hay permiso, o se pierde a mitad, o falta la raíz (SAF y ruta), `enumerate` emite `UnreadableDirectory` con ruta `""`: una fuente sin acceso nunca parece una carpeta vacía.
- La suite de contrato solo deja omitir a un adaptador las capacidades que su tipo de origen no tiene.

En SAF, un `FileNotFoundException` o un error de E/S al consultar el documento **no** cuenta: sin las tres comprobaciones es `Unknown`. Así una tarjeta expulsada entre el escaneo y el envío del lote no produce borrados (la sonda nueva da `NotFound`). La misma regla vale para el agente PC ([agente-pc.md §19](agente-pc.md#19-ampliaciones-de-e7)).

- **MediaStore que reindexa**: además del cambio de versión y de la regla anterior, `confirmMissing` de un elemento MediaStore vuelve a consultar MediaStore por volumen, `RELATIVE_PATH` y `DISPLAY_NAME` (incluidos los `IS_PENDING`) **y** comprueba que el fichero no sigue en el disco: lista la carpeta del disco (`File.list()`, la «carpeta padre» de la condición 3) y, antes de dar `Missing`, hace `lstat` de la ruta exacta (tal como está en el índice, en NFC y en NFD). El listado no basta: desde la API 30, sin acceso a todos los archivos, solo muestra lo que MediaStore deja ver a la app (una carpeta con `.nomedia` o una tarjeta a medio reindexar lo ocultan). Si el `lstat` encuentra algo, `Present`; solo `ENOENT` permite `Missing`; cualquier otro error, `Unknown`. Ese acceso con `File` a las rutas de MediaStore está permitido con el permiso de medios **desde la API 30**; en la **API 29** solo con el modo heredado (§4.6), y sin él la comprobación devuelve `Unknown` (sin borrados de MediaStore). Un elemento enviado a la papelera de la galería (`IS_TRASHED`, se renombra a `.trashed-…`) sí cuenta como borrado.
- **Tarjeta SD o USB extraída a mitad de escaneo**: los errores de E/S marcan el subárbol como incompleto (E6 §4.2): ningún borrado.
- **Limitación aceptada**: SAF no da un identificador de fichero estable, así que una carpeta SAF borrada y vuelta a crear con el mismo nombre no se detecta como `Changed`; la cubren `SuspiciousEmpty` (si queda vacía) y el umbral de borrado masivo del servidor.
- **Identidad de fichero**: no se usa en Android; el prefiltro es solo (tamaño, `mtime`) (ADR-0013) **(decisión local)**.

### 4.6 Android 10 (API 29)

Comprobado en la documentación de Android (revisión del PR #16, B3): `MediaStore.getVersion(context)` existe desde la API 29 y `getVersion(context, volumen)` desde la API 30; `MANAGE_EXTERNAL_STORAGE` aparece en Android 11 (API 30); el acceso con `File` a las rutas de los medios del almacenamiento compartido llega en la API 30, y en Android 10 la vía documentada es `android:requestLegacyExternalStorage="true"` con `READ_EXTERNAL_STORAGE` (el atributo se ignora en Android 11 o posterior cuando la app apunta a la API 30 o superior). Decisión **(del agente)**:
- El manifiesto declara **`requestLegacyExternalStorage="true"`**. Solo tiene efecto en Android 10; en la API 30+ no cambia nada. Se comprueba en tiempo de ejecución con `Environment.isExternalStorageLegacy()`.
- Con el modo heredado activo y `READ_EXTERNAL_STORAGE` concedido (el mismo permiso que pide «Cámara y galería» en la API 29), la comprobación final de MediaStore usa `File` como en la API 30+ y se ofrece la **ruta directa** («Ruta (acceso al almacenamiento)», con el mismo aviso de opción avanzada). Sin el modo heredado, la comprobación final de MediaStore devuelve `Unknown` (nunca hay borrados de MediaStore) y la ruta directa se oculta.
- Por qué el modo heredado y no solo `Unknown`: mantiene `propagate` útil en Android 10 con la misma comprobación que en la API 30+, es la vía que documenta Android y no añade dependencias. El coste: en Android 10, el permiso de medios ya da lectura de todo el almacenamiento compartido; no da más de lo que la ruta directa daría en la API 30+, y la app sigue sin leer el almacenamiento de otras apps.
- La identidad de MediaStore usa `getVersion(context)` global (§4.5).

## 5. Estado local (SQLite)

### 5.1 Ficheros

Todo en el almacenamiento interno de la app, en `noBackupFilesDir` (excluido de la copia de seguridad de Android) **(decisión local)**:

| Qué | Dónde |
|---|---|
| Estado e índice | `noBackupFilesDir/engine/state.db` (modo WAL, `synchronous=FULL`, `foreign_keys=ON`, `secure_delete=ON`), con su marca `state.db.mark` (§5.3) |
| Credencial | `noBackupFilesDir/credential/credential.bin` (§8.2) |
| Descargas de actualización | `noBackupFilesDir/updates/` (§11) |
| Log | `noBackupFilesDir/logs/` (ficheros diarios, 5 MiB y 5 ficheros como mucho, con redacción de secretos; **propuesta local**) |

### 5.2 Tablas

Las de [agente-pc.md §3.2](agente-pc.md#32-tablas) con estos cambios: **no** existen `LocalCommand` ni `RestoreItem` (no hay CLI ni restauración); `SourceState` gana `Kind{SafTree|SafDocument|MediaStore|Path}` y `AccessState{Ok|Lost|Partial}`, y su `RootIdentity` guarda la identidad de la raíz y, en MediaStore, las de los volúmenes (`volumes`: versión por volumen, o la global en la API 29; en `:engine`, `RootIdentity(root, volumes)`); `IndexEntry` no usa `FileIdentity` y gana `ChangeSeenAtUtc?` (§4.4); `LocalRunEntry` y `LocalPendingPlan` ganan `SourceMtimeUtc?` y `ChangeSeenAtUtc?`, para que la confirmación deje en el índice lo que vio el escaneo (versión 2 del esquema); `SourceState` gana `IndexIdentity?`, la identidad de la raíz de la que se leyeron los hashes del índice, aparte de la línea base, para notar una carpeta sustituida en un origen que nunca la tuvo (versión 3); y se añaden:

```
RunLease(Id PK = 1, OwnerId, OwnerBootId, Kind{Worker|UserInitiated|Foreground}, AcquiredAt, HeartbeatAt)
     -- una sola Ejecución a la vez (§7.6); OwnerBootId = AppEnvironment.processBootId
PendingUserRun(JobId PK, RequestedAt)
     -- «Copiar ahora» que llegó con la concesión ocupada (§7.6)
AlertState(Kind, Key, LastShownAt, PK(Kind, Key))
     -- evita repetir avisos (§10)
UpdateState(Key PK, Value)
     -- versión publicada, fichero descargado, hash verificado (§11)
StoreMeta(Id PK = 1, DbId, Commits)
     -- identidad de la base y número de transacciones que escribieron, copiados a la marca (§5.3)
```

`RunLease` guarda además `HeartbeatElapsed` (reloj monótono), que es con el que caduca: un salto de la hora del móvil no la libera ni la alarga.

`AgentConfig` guarda además `appOrigin`, `serverUrls` y `lastServerVersion`. Ningún secreto vive en `state.db`.

**Retención** (la de [agente-pc.md §3.2](agente-pc.md#32-tablas)): tras cada respuesta buena de la consulta de Jobs, también un `304` y nunca si falla, se borran las entradas y lotes de las Ejecuciones terminadas y las Ejecuciones más allá de las 100 más recientes de cada Job. De un Job que lleva 30 días sin aparecer en las respuestas se borran `SourceState`, `IndexEntry`, `LocalRun`, `LocalPendingPlan` y `PendingUserRun`, también si le quedó una Ejecución sin terminar, que así se cierra en el móvil; mientras figure en la lista no se toca nada. «Borrar los datos de la copia» (§8) quita también las marcas de ausencia. Si la retención no se puede escribir (disco casi lleno), se anota la clase del error y la pasada encola las copias igual. La versión 4 del esquema añade el índice `LocalRun(JobId, StartedAt)`; el tick y las alertas leen el historial por páginas, no entero.

### 5.3 Integridad y reconstrucción

Como [agente-pc.md §3.3](agente-pc.md#33-integridad-y-reconstrucción): `PRAGMA quick_check` al abrir; si falla, la base se renombra a `state.db.corrupt-<fecha>` (se conserva una, **propuesta local**), se crea otra, se reconstruye `AgentConfig` desde la credencial y **todas** las fuentes quedan sin línea base. Un índice perdido o rehecho **nunca** propaga borrados. Si la base es de un esquema más nuevo (se instaló un APK anterior a mano), el motor no arranca y el estado lo dice.

En Android **(decisión local)**:

- Junto a la base se guarda, fuera de ella, `state.db.mark` (`DbId`, `Commits` e `indexGeneration`), escrita después de cada transacción confirmada. Una base que pasa `quick_check` pero es otra o va por detrás de la marca (WAL perdido o ajeno, fichero vaciado) se trata como corrupta; por delante es normal (el proceso murió antes de escribir la marca). Una marca dañada o ausente no invalida la base, y no poder escribirla tras confirmar no es un error.
- Toda base rehecha tiene un `indexGeneration` mayor que el anterior.
- Con la base van a la copia `-wal`, `-shm` y `-journal`; los que queden sin base se borran.
- Un disco lleno, una base ocupada o un error de E/S no son corrupción: se propagan. La corrupción detectada con la base abierta se propaga y se aparta en la siguiente apertura.

## 6. Motor de backup

### 6.1 Ciclo de una Ejecución

El de [agente-pc.md §4.1](agente-pc.md#41-ciclo-de-una-ejecución): pauta o «copiar ahora» → condiciones → apertura → sonda y escaneo de cada origen → candidatos y borrados → lotes → cierre (repetir mientras `202`) → subidas tus con `replan` tras `460` → `complete` con las incidencias `client_*`. Un Job a la vez por Dispositivo. Cada paso guarda su progreso en `LocalRun*` antes de hablar con el servidor, para que el siguiente **tramo** (§7.3) continúe.

**Escaneo cortado.** Una `LocalRun` en `Scanning` no se abandona: el tramo siguiente la adopta (también si el servidor abrió otra Ejecución) y repite el escaneo, pero reutiliza el hash ya guardado de los ficheros con igual ruta, tamaño y `mtime` si la raíz del origen es la misma (`clientPath` y, fuera de MediaStore, su identidad).

### 6.2 Escaneo y filtros

- Escaneo completo de cada origen en cada Ejecución (fuente de verdad, ADR-0013). Sin observador de cambios en E7: `FileObserver` no sirve para SAF ni MediaStore y la consulta de MediaStore ya es barata **(decisión local)**.
- **El motor no se copia a sí mismo**: el almacenamiento interno de la app no es accesible como origen, y además se excluyen siempre `Android/data/app.devicecloud.android/` y `Android/media/app.devicecloud.android/` de las rutas directas (como B3 de E6).
- **Filtros** del Job y de cada origen con la semántica de [agente-pc.md §4.3](agente-pc.md#43-filtros) (`*`, `**`, `?`, `exclude` gana, sin `include` entra todo, un `exclude` que casa con una carpeta excluye su subárbol, en `include` un patrón solo casa con ficheros, `[ ] { } !` literales). Implementación **propia** en `:engine` sin dependencias (`JobFilterMatcher`), probada con la **tabla de casos en JSON** compartida (`tests/Fixtures/job-filters/cases.json`), que **crea 0196 (E6)** y lee también la suite Kotlin de 0237, con filas propias de `android` **(decisión local; auditoría de coherencia, 2026-11-24)**. En Android la comparación **no distingue mayúsculas**, como el almacenamiento emulado y FAT/exFAT **(decisión local)**. `excludeHidden`: nombre que empieza por `.`.

### 6.3 Prefiltro y hash

Como [agente-pc.md §4.4](agente-pc.md#44-prefiltro-y-hash), sin identidad de fichero: si la entrada del índice está `Confirmed` con el mismo tamaño y el mismo `mtime` exactos, no se lee. Los candidatos se leen en streaming con `MessageDigest` SHA-256 y un búfer de 1 MiB, de uno en uno (`HashParallelism` 1, **propuesta local**). Si el tamaño o el `mtime` cambian tras el hash (misma fuente que el prefiltro), o los bytes leídos no coinciden con el tamaño de la fuente, se repite hasta 3 veces y después `client_file_changing`; el tamaño del plan es el de los bytes leídos (§4.4). Un fichero mayor que `limits.maxFileBytes` se omite con `client_too_large` sin leerlo.

### 6.4 Borrados

Las reglas de [agente-pc.md §4.7](agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes) (candidatos, `keep`, `DeletionReported`, umbral del servidor) con las sondas de §4.5. Además, **ningún** borrado de un origen con `AccessState` distinto de `Ok`, de un volumen ausente, de un volumen MediaStore cuya versión cambió ni de un Documento SAF, y ningún borrado cuya comprobación final no dé `Missing` según la regla B2 de §4.5.

### 6.5 Plan, cierre y subidas

Como [agente-pc.md §4.8](agente-pc.md#48-plan-cierre-y-subidas) (lotes con `batchId` guardado antes de enviarlo, plan demasiado grande con `LocalPendingPlan` y continuación, cierre con `202`, `409 plan_incomplete`, `507`, subidas, `460` y `replan`, errores de tus, `abandoned` por `max_duration`). Cifras propias de Android (**propuesta local, a revisar con S3**): como mucho **2** subidas a la vez (`MaxParallelUploads`) y trozos de `min(limits.maxPatchBytes, 8 MiB, límite de ancho de banda × 60 s)`, con un mínimo de 256 KiB. En el plan **(decisión local)**: los candidatos de un escaneo anulado, una entrada de borrado que la comprobación final ya no da por `Missing`, o un lote que el servidor no aceptó al cerrarse el plan, quedan en `LocalRunEntry` con el resultado local `withdrawn` y no se suben ni confirman nada. El **límite de subida por Dispositivo** de E6 ([backup.md §15.1](backup.md#151-ajustes-del-dispositivo-límite-de-ancho-de-banda)) se aplica igual, con un limitador de cubo de fichas.

Las subidas pendientes del servidor solo se listan cuando el dispositivo puede no conocerlas: al retomar una Ejecución que aquí no existía (la marca queda en la `LocalRun` hasta guardar el listado entero) o tras un `replan` sin respuesta (la entrada se guarda sin `uploadId` antes de pedirlo; si el servidor tampoco la lista, se vuelve a pedir). Una Ejecución que planificó el propio dispositivo no las lista en cada tramo.

### 6.6 Actualización del índice

La tabla de [agente-pc.md §4.9](agente-pc.md#49-actualización-del-índice), sin cambios.

### 6.7 Reconciliación del índice

La de [agente-pc.md §4.12](agente-pc.md#412-reconciliación-del-índice-con-el-servidor) (decisión del usuario U4 de E6): cada **7 días** por origen y siempre que cambie el `deviceRootNodeId` del Job o el nombre del origen; plan completo con el hash del índice para lo que no cambió.

Al cambiar el nombre del origen o el `deviceRootNodeId`, las entradas quedan `Pending` con su hash (no se releen y no cuentan como confirmadas hasta que el servidor conteste). Si la raíz de un origen que no es de MediaStore resulta ser otra, su índice pierde hash y confirmación: no sirve de prefiltro. La reconciliación se da por hecha al cerrar en todo origen leído (sonda `Ok` o `Changed`, o `SuspiciousEmpty` en MediaStore), aunque alguna carpeta no se haya podido listar.

### 6.8 Incidencias del cliente

Los códigos de [agente-pc.md §4.10](agente-pc.md#410-incidencias-del-cliente-client_) que aplican en Android (`client_source_not_found`, `client_source_unsupported`, `client_source_changed`, `client_source_suspicious_empty`, `client_unreadable`, `client_file_changing`, `client_symlink_skipped`, `client_cloud_placeholder_skipped`, `client_invalid_name`, `client_path_too_long`, `client_too_large`) y uno **nuevo**, aditivo en el protocolo ([protocolo-backup.md §9.2](protocolo-backup.md#92-incidencias-del-cliente)):

| Código | Cuándo |
|---|---|
| `client_source_access_lost` | La app perdió el permiso sobre el origen (SAF revocado, medios denegados o parciales, ubicación de las fotos denegada, acceso a todos los archivos retirado). No hay borrados; el usuario tiene que volver a conceder el permiso |

`client_file_locked` no aplica en Android.

## 7. Ejecución en segundo plano

Todo este apartado es **propuesta local, a revisar con S3** (estrategia de servicio en primer plano frente a UIDT, duración de los tramos, comportamiento en Doze, reanudación). Tras la revisión del PR #16 (B4) se separa en dos: la **mecánica** (tramos, `RunWorker`, «Copiar ahora» con servicio en primer plano o UIDT, señales de parada) la implementa **0242 con las cifras provisionales, sin esperar a S3**; la concesión de una sola Ejecución va antes, en 0232 (fase B); y el **ajuste** de la estrategia y de las cifras con el resultado de la medición lo hace **0258**, que sí depende de 0006 (después, 0257 lo comprueba en el móvil real).

### 7.1 Pauta con WorkManager

- Un **trabajo periódico único** (`devicecloud-tick`, `ExistingPeriodicWorkPolicy.KEEP`) cada `TickInterval` (15 min, el mínimo de WorkManager, ADR-0010) con cualquier red (§7.2). En cada tick: consulta de Jobs con `If-None-Match` (como `JobsPollInterval` de E6), cálculo de vencimientos con la pauta y, si hay un Job vencido, `enqueueRun`. WorkManager vuelve a programar el tick tras un reinicio del móvil o una actualización de la app.
- **Pauta `interval` y `cron`**: el cálculo de [agente-pc.md §5](agente-pc.md#5-pauta-y-condiciones) (reloj de pared; disparos perdidos recuperados una sola vez; salto de reloj detectado con `elapsedRealtime`, que cuenta el tiempo dormido). Una pauta más frecuente que 15 min se aplica como 15 min.
- **`runRequested`** (botón «Ejecutar ahora» de la PWA): abre una Ejecución `manual` en el siguiente tick (como mucho unos 15 min, o al momento si la app está abierta, porque la PWA llama a `refreshJobs()`), y **salta** las condiciones como en E6.
- **«Copiar ahora» en la app** (`runNow` del puente): Ejecución `manual` **iniciada por el usuario** (§7.3), que también salta las condiciones.
- La reconciliación semanal vence como cualquier Ejecución de la pauta.
- **Un solo `devicecloud-run` para todos los Jobs vencidos**: se encola con las condiciones **de uno de ellos**, nunca una mezcla: de las que no incluyen a otras, unas que el móvil cumpla ahora y, a igualdad, las que no piden estar enchufado (con un Job «solo Wi-Fi» y otro «solo cargando» no queda un trabajo sin restricciones), y como `manual` si alguno tiene `runRequested`. Por eso el trabajo de la Ejecución comprueba las condiciones de cada Job antes de abrir su Ejecución. Si ya hay uno en espera, **toma las condiciones de la petición más reciente** (`updateWork`, mismo identificador): así ningún Job espera las condiciones más duras de otro que venció antes.
- **Sin respuesta del servidor no se encola nada**: un fallo de red hace que el tick pida reintento (exponencial desde 30 s), como mucho 4 veces seguidas (**propuesta local**): después termina bien y sigue a su intervalo de 15 min, porque un reintento pendiente retrasa también el tick periódico. Lo mismo vale para `devicecloud-run`; y cuando llega una respuesta buena y hay Jobs vencidos, un `devicecloud-run` que espera un reintento (`runAttemptCount > 0`) se reemplaza en lugar de conservarse. La consulta de Jobs hace un solo intento de como mucho 30 s, sin los reintentos del canal: el tick la espera con su cerrojo tomado y quien repite es WorkManager. La excepción: si la conexión reutilizada se cerró sin que llegara ninguna respuesta (el servidor cierra las ociosas), la consulta se envía una vez más, al momento y al mismo servidor, dentro de los mismos 30 s; con `429`, `503`, tiempo agotado o una conexión nueva que falla, no, y un `POST` o un `PATCH` tampoco. Sin Dispositivo enlazado, o con la sesión en `RelinkRequired`, no hay peticiones; en `ProtocolUnsupported` cada tick y cada `refreshJobs()` hacen una sola consulta de Jobs (§11). Ante `run_limit_exceeded` u otra espera del servidor se respeta `Retry-After` (medido con `elapsedRealtime`; 1 h si no viene, 24 h como mucho).
- La concha asegura el tick al cargar el plugin.

### 7.2 Condiciones

Decisión del usuario: «solo Wi-Fi» = red **no medida** (`NET_CAPABILITY_NOT_METERED`, en la red por defecto; sin red activa no se cumple); «solo cargando» = enchufado (`EXTRA_PLUGGED` distinto de 0). `Unknown` cuenta como cumplida. El trabajo de la Ejecución se encola con las restricciones del Job vencido (`setRequiredNetworkRequest` y `setRequiresCharging`), de modo que WorkManager espera a que se cumplan sin despertar la app. El servidor está en casa, así que también vale una Wi-Fi sin salida a internet ([Q147](../research/05-preguntas-resueltas.md#q147)): la petición de red **no** exige `INTERNET` ni `VALIDATED`, ni `NOT_VPN`, y con «solo Wi-Fi» pide `NOT_METERED`. El tick usa la misma petición sin `NOT_METERED`. Se declara además el `NetworkType` equivalente (`UNMETERED` o `CONNECTED`), que WorkManager 2.11 solo usa por debajo de la API 28, donde no admite la petición (la app pide la 29).

Limitaciones conocidas:
- JobScheduler solo mira la red **por defecto**: una Wi-Fi sin internet sirve cuando es la red por defecto. Con los datos móviles activos, Android suele preferir los datos y la Ejecución espera (o, sin «solo Wi-Fi», va por los datos, desde donde un servidor de la red local no responde).
- En la API 29 el seguimiento propio de WorkManager da por cumplida la petición con **cualquier** red que la cumpla, no solo la red por defecto. No se gastan datos por ello: antes de abrir cada Ejecución la condición del Job se comprueba en la red por defecto.
 Durante las subidas se vuelven a comprobar cada 60 s: si dejan de cumplirse, el tramo **pausa** y termina en un punto seguro; WorkManager lo relanza cuando vuelvan a cumplirse.

### 7.3 Tramos, servicio en primer plano y UIDT

| Disparo | API | Cómo corre |
|---|---|---|
| Pauta, `runRequested` o continuación | Todas | `RunWorker` (WorkManager, único `devicecloud-run`). El tick lo encola con `ExistingWorkPolicy.KEEP` (si ya hay uno, no se duplica). Corre en **tramos** de como mucho `SliceMaxDuration` (8 min, por debajo de los 10 min de WorkManager): al llegar al límite termina en un punto seguro, guarda y encola el siguiente tramo con **`ExistingWorkPolicy.APPEND_OR_REPLACE`** sobre el mismo nombre, de modo que el siguiente tramo empiece después de que termine el actual y no lo descarte un `KEEP` mientras el actual sigue en marcha (revisión del PR #16, N4) **(decisión local)**. Si la app está exenta de la optimización de batería o está en primer plano, el tramo **se promueve** a servicio en primer plano `dataSync` (`setForeground`) y no tiene límite de 8 min |
| «Copiar ahora» en la app | 34+ | **UIDT** (`JobScheduler` con `setUserInitiated(true)`, permiso `RUN_USER_INITIATED_JOBS`, restricción de red y notificación propia): sin el límite diario de `dataSync` |
| «Copiar ahora» en la app | 29–33 | Servicio en primer plano `dataSync` arrancado con la app visible (permitido) |

- **Límite de `dataSync` (API 35+)**: 6 h cada 24 h. Cuando el sistema llama a `onTimeout`, el **servicio en primer plano se para ya** (`stopForeground` y `stopSelf`, o el fin del trabajo promovido, dentro del propio `onTimeout`, sin esperar al motor), y el motor recibe la `StopSignal` y termina **fuera** del primer plano, en un punto seguro, en menos de 5 s; después el siguiente tramo sigue como trabajo normal (revisión del PR #16, N9; **propuesta local, a revisar con S3**). Nunca se pierde lo subido: cada trozo confirmado por el servidor ya está en su `Upload-Offset`.
- **Punto seguro**: entre dos trozos tus (el `PATCH` en curso se cancela; al reanudar, `HEAD`), entre dos lotes ya guardados, o tras una transacción del índice. Nunca a mitad de una rotación del refresh (§8.3), que corre en un contexto no cancelable con su propio tiempo máximo.
- **Promoción a primer plano denegada** (Android 12+ no deja arrancar un servicio en primer plano desde segundo plano sin exención): `promoteToForeground` devuelve `false` y el tramo sigue limitado a 8 min.

Concretado al implementar la plataforma (0242):
- El tramo se intenta promover solo con la app visible, o exenta de la optimización de batería y sin la cuota de `dataSync` agotada; si `setForeground` lanza `IllegalStateException`, sigue limitado. «Detener» y `unlink` llegan por el mismo control a todos los tramos en curso, y la concesión se libera siempre, también si el tramo lanza.
- La orden de «copiar ahora» (`PendingUserRun`) se borra (`userRunDone`) cuando su Job termina, al pulsar «Detener», al desenlazar o si el tramo lanza; una parada del sistema, una continuación, una espera o las condiciones la conservan.
- Encolado siguiente según el resultado del tramo: `Continue` sigue en el mismo trabajo si no tiene límite (promovido, servicio o UIDT) y si no, encola la continuación; `Wait` con plazo encola la continuación con ese retraso; `Wait` sin plazo devuelve `Result.retry()` en un trabajo limitado; condiciones incumplidas, continuación con 60 s de retraso. La continuación lleva las condiciones del Job en curso, salvo la de condiciones incumplidas, que lleva las de **un** Job de los que esperan, las menos exigentes, como el encolado de §7.1 (nunca una mezcla de dos Jobs, con la que el trabajo correría sin que ninguno pudiera copiar; entre las que no se incluyen, antes la que el móvil ya cumple y antes esperar Wi-Fi que corriente). `Wait` sin plazo en un trabajo sin límite encola la continuación a los 30 s.
- UIDT: identificadores de `JobScheduler` a partir de `0x0DC00000`, fuera del rango de WorkManager. Si `schedule` lo rechaza, se usa el servicio `dataSync`. El identificador sale del `jobId` sin que dos Jobs compartan uno, y un trabajo ya programado o en curso no se vuelve a programar (una segunda pulsación no lo mata).
- El servicio de la API 29–33 mantiene un `PARTIAL_WAKE_LOCK` (permiso `WAKE_LOCK`) solo mientras copia, con un límite de 6 h, y lo libera en todos los caminos.
- «Detener» y `onTimeout`: el servicio, el trabajo y la notificación terminan como mucho a los 5 s aunque el motor tarde; la concesión se conserva mientras el motor siga y, si se pierde, el tramo recibe `SystemStopped`. Con la parada levantada no se publica la notificación.
- **Límite de `dataSync` agotado**: WorkManager absorbe `ForegroundServiceStartNotAllowedException` y `setForeground` no falla, así que el `ForegroundTimeout` se anota y no se promueve ningún trabajo hasta 24 h después o hasta que la app sea visible. Si el servicio de «Copiar ahora» se quedó sin primer plano, al terminar quita él la notificación de progreso.
- Las órdenes de «Copiar ahora» pendientes se miran al cerrar cualquier tramo que no haya parado el usuario o el sistema. La orden se anota al pulsar, antes de pedir nada al sistema, y el tick que encuentra alguna pendiente encola `devicecloud-run` sin condiciones aunque no haya Jobs vencidos: así no se pierde si el móvil se reinicia con el UIDT esperando o el proceso muere antes de abrir la Ejecución.
- **«Detener»** deja abierta la Ejecución y la retiene hasta la siguiente pauta de su Job (con sus condiciones) o hasta «Copiar ahora»; la retención está en el almacén y sobrevive a la muerte del proceso, y termina en cuanto el servidor vuelve a aceptar la Ejecución (por ejemplo, con «Ejecutar ahora» desde la web: sus continuaciones ya no se retienen), cuando la Ejecución acaba y al desenlazar. También borra las órdenes pendientes. Alcanza también a los trabajos UIDT de «Copiar ahora» que el sistema aún no ha arrancado, que se retiran (en API 29-33, las órdenes aún no entregadas al servicio quedan fuera). La parada no alcanza a lo pedido después: el tramo que se detiene, al cerrar, deja una continuación para esas órdenes, y un UIDT con la parada pedida no cuenta como vivo para una pulsación nueva.

Cómo recorre un tramo los Jobs (`BackupSlice`, 0242):
- Primero el Job de «Copiar ahora» (`manual`, sin condiciones), después los vencidos según `Scheduler.due()`: al final los que llevan algún tramo seguido sin poder avanzar y, entre los demás, antes los que tienen una Ejecución abierta y, dentro de cada grupo, por último inicio. Un Job cuyas condiciones no se cumplen no abre Ejecución y no frena a los demás.
- Con el primer Job se promueve el tramo y, después, se arma el plazo: al vencer (`deadlineWait`) se convierte en una `StopSignal` para el motor.
- El progreso se lee del almacén como mucho una vez por segundo; los totales son nulos hasta que la Ejecución sube.
- Una Fuente que ningún lector acepta queda como incidencia `client_source_not_found`; el tramo sigue.
- La subida de un fichero que desaparece se abandona en el servidor (`FileUploader.abandon`), para no agotar las subidas abiertas. Si el informe de una Ejecución completada trae `quota_exceeded`, la nota de estado de cuota se conserva.

| Resultado de la Ejecución (`RunOutcome`) | El tramo |
|---|---|
| `Completed`, `Ended`, `Failed`, `Rejected` | Sigue con el siguiente Job (la orden «Copiar ahora» de ese Job se da por cumplida) |
| `Paused` (condiciones) | Sigue con el siguiente; al final, condiciones incumplidas |
| `JobOutdated` | Vuelve a pedir los Jobs y reintenta una vez; si sigue igual, `Wait` sin plazo al final |
| `Stopped` por plazo o parada | Termina con `Continue` (sin ellos, `Done`) |
| `Deferred` | Termina con `Wait` del plazo del servidor, o 1 h si no lo da |
| `Interrupted` de un solo Job: respuesta de error del servidor (salvo 401, 426 y 429), ficheros que quedan sin subir o plan caducado 3 veces | Sigue con el siguiente; al final, `Wait` sin plazo |
| `Interrupted` de todo el Dispositivo (red, respuesta ilegible, sesión, 426, límites) | Revinculación, sin vínculo o 426, `Done`; el resto, `Wait` sin plazo. Por plazo o parada, cualquier `Interrupted` es `Continue` |

Los tramos seguidos en los que un Job no avanza se cuentan en `Config` (`job.failures:<jobId>`; un 502, 503 o 504 no cuenta) hasta que termina una Ejecución suya; a partir del tercero se avisa como de una Ejecución fallida, con el mismo tope de una por Job cada 24 h (§10). El Job en el que un tramo tuvo que pararse con `Wait` se anota (`slice.haltedJob`) y en el siguiente va detrás de los demás (antes solo de los atascados). Una subida que el servidor contesta pero no puede terminar cuenta como del Job, no como falta de red.

Al acabar los Jobs: si alguno quedó para reintentar, `Wait` sin plazo; si no, si alguno no cumplía sus condiciones, condiciones incumplidas; si no, `Done`.

### 7.4 Doze, cuotas y exención de batería

- En **Doze** y con el móvil en reposo, WorkManager difiere los trabajos a las ventanas de mantenimiento y la red no está disponible para la app salvo en un servicio en primer plano. El backup avanza a ese ritmo; el estado del móvil muestra «Optimización de batería activa: las copias pueden retrasarse» con la fecha de la última Ejecución correcta.
- **Exención opcional** (decisión del usuario): el estado del móvil la ofrece con un texto que explica el efecto («las copias podrán usar la red con el móvil en reposo y seguir en primer plano; consume algo más de batería») y, si el usuario acepta, `ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` (permiso `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`). Nunca se pide sin que el usuario pulse el botón.
- **Cuotas de *App Standby*** (los grupos de espera de Android) y fabricantes que matan procesos: la medición de S3 dice si hace falta algo más; mientras, el estado avisa si no hay ninguna Ejecución correcta en `3 ×` el intervalo del Job (el servidor ya marca el Job atrasado, [backup.md §6.12](backup.md#612-trabajos-periódicos)).
- **«Forzar detención»** desde Ajustes cancela los trabajos programados hasta que el usuario abre la app; al abrirla, la concha vuelve a programar el tick.

### 7.5 Cancelación de WorkManager y señales de parada

`onStopped` de WorkManager (restricciones perdidas, cuota agotada, la app actualizada; el motivo es `ForegroundTimeout` si es el límite del primer plano y `SystemStopped` en los demás, y `STOP_REASON_USER` del UIDT es `UserStopped`), `onTimeout`, la acción «Detener» de la notificación y `unlink` llegan al motor como la misma `StopSignal`. El motor termina en un punto seguro y **no** cancela la Ejecución en el servidor (salvo `unlink`, que la cancela con `user_stopped`): la siguiente apertura recibe `resumed: true` y continúa. Si el servidor la abandona por inactividad (6 h), la siguiente Ejecución sigue donde estaba (lo subido sale `unchanged`).

### 7.6 Una sola Ejecución a la vez

Dos trabajos pueden coincidir (un `RunWorker` de la pauta y un UIDT de «copiar ahora», o un tramo relanzado mientras el anterior aún termina). Regla **(decisión local)**, implementada en 0232 (fase B, antes que la pauta de 0241) y usada por 0242 y 0243:
- `RunGate` en `:engine`: un `Mutex` del proceso más la fila `RunLease` en SQLite, tomada en una transacción `BEGIN IMMEDIATE` (la fila es la que decide entre dos conexiones): quien no la obtiene termina sin hacer nada (el `RunWorker` con `Result.success()`, que no reintenta) y, si era «copiar ahora», la orden queda en `PendingUserRun` para que el dueño de la concesión ejecute ese Job a continuación. La orden se anota también cuando quien la trae obtiene la concesión, y solo se borra cuando su Job termina (`userRunDone`).
- **Sin concesión no se escribe**: todo lo que el motor escribe durante una Ejecución pasa por `RunGate.transaction(permit)`, que comprueba el dueño en la misma transacción y lanza `LeaseLost` si ya es otro. Las transacciones de `RunGate` no son cancelables, y una Ejecución cancelada mientras toma la concesión la libera. `deleteAll` no borra `RunLease`.
- **Dueño por arranque del proceso** (revisión del PR #16, N5): `OwnerBootId` es un identificador aleatorio que se genera al arrancar el proceso. Una concesión con otro `OwnerBootId` es de un proceso que ya murió y queda **libre al momento**, sin esperar a que caduque. Dentro del mismo arranque, el dueño renueva `HeartbeatAt` cada 30 s y una concesión sin renovar en 90 s se considera libre (un trabajo colgado) (**propuesta local**). 0255 mide que de la muerte del proceso a la reanudación pase menos de 1 min (**propuesta local**).
- Solo el dueño de la concesión refresca la credencial en segundo plano; la consulta de Jobs del tick y el puente comparten el mismo `Mutex` de refresco (§8.3), así que nunca hay dos refrescos con el mismo refresh token.

## 8. Credencial y sesión del Dispositivo

### 8.1 Vinculación automática

Decisión del usuario. Flujo **(mecanismo: decisión local)**:
1. Con la Sesión `Pwa` iniciada y el plugin sin credencial, la PWA muestra «Hacer copia de este móvil» con el nombre propuesto (`Settings.Global.DEVICE_NAME` o el modelo) editable.
2. La PWA pide `POST /api/devices/link-codes` con su Sesión `Pwa` ([identity.md §10.5](identity.md#105-dispositivos)).
3. La PWA llama a `link({code, deviceName, relinkDeviceId?})` (`relinkDeviceId`, aditivo: el Dispositivo para el que pidió el código al revincular). El plugin canjea el código en `/connect/token` con el grant de vinculación (`client_id=devicecloud-agent`, `platform=android`) y **guarda la credencial antes de nada** (§8.2), en el estado **`LinkPendingConfirmation`**: el motor no lee Jobs ni copia nada todavía. El código solo pasa por el puente en esta llamada; el plugin no lo guarda.
4. **Confirmación nativa tras el canje** (revisión del PR #16, N11): el plugin muestra «¿Hacer copias para esta cuenta?», con «Cuenta: <usuario>», «Servidor: <host>» y «Este móvil: <nombre>» en líneas propias y en ese orden, con el usuario dueño que devuelve la respuesta del canje (`dc_owner_user_name` y `dc_owner_display_name`, aditivo, [identity.md §14.3](identity.md#143-cuenta-dueña-en-la-respuesta-de-la-vinculación)). Si se acepta, el estado pasa a `Active` y el motor lee el protocolo y los Jobs. Si se rechaza (o se cierra el diálogo), el plugin borra la credencial y, en una vinculación **nueva**, desvincula con **`revoke`** (`POST /api/devices/me/unlink {revoke: true}`): un XSS no puede dejar el móvil copiando para otra cuenta sin que el usuario lo vea. Si el canje era de un Dispositivo que el móvil **ya tenía** (revinculación, Q148.3), no se revoca: el plugin pide `{revoke: false}` y el móvil sigue en `relink_required`, sin credencial utilizable; sin red, se borra igual y no se reintenta. El servidor no dice en el canje si el Dispositivo existía: existe si el `deviceId` del canje coincide con `relinkDeviceId`, también en un móvil que ya no lo conserva (reinstalado o con `state.db` rehecho); si no coincide o no viene, el plugin lo deduce de su estado local (**decisión local**). `relinkDeviceId` se guarda con la vinculación pendiente, así que sigue valiendo si el proceso muere con el diálogo abierto; en un canje posterior cuenta solo el que ese canje traiga.
5. La PWA muestra el Dispositivo vinculado y lleva a crear el primer Job (con el selector de §4.2).

- `400 invalid_grant`: código caducado o usado; la PWA pide otro y repite sin que el usuario haga nada más.
- **Respuesta perdida** (corte tras canjear): el plugin queda en `LinkOutcomeUnknown`. Como en E6, **elige el usuario** (N10): la PWA (con la Sesión `Pwa`) muestra la lista de sus Dispositivos Android activos (y sin conexión) y en `relink_required`, marcando como probable el que tiene ese nombre y se vinculó hace menos de 15 min (**propuesta local**); el usuario elige uno y pulsa «Terminar la vinculación», que hace `force-relink` (Q69, [identity.md §6.6](identity.md#66-vinculación-de-dispositivos); no si ya está en `relink_required`), pide un código de revinculación para ese Dispositivo y lo canjea (pasos 3 y 4). Si no elige ninguno, la PWA repite la vinculación normal.
- Si la Sesión `Pwa` es de otro usuario que el dueño del Dispositivo vinculado, la PWA lo dice («Este móvil hace copias para otra cuenta») y no ofrece gestionar su credencial.

### 8.2 Almacén de la credencial

Decisión del usuario: clave AES en el Android Keystore, credencial cifrada en el almacenamiento privado, excluida de la copia de seguridad y de la transferencia entre dispositivos, sin biometría. Detalle **(decisión local)**:
- Clave `devicecloud-credential-v1` en `AndroidKeyStore`: AES-256, `GCM/NoPadding`, `PURPOSE_ENCRYPT | PURPOSE_DECRYPT`, `setRandomizedEncryptionRequired(true)`, **sin** `setUserAuthenticationRequired` ni `setUnlockedDeviceRequired` (funciona con el móvil bloqueado), `setIsStrongBoxBacked(true)` si `FEATURE_STRONGBOX_KEYSTORE` existe (si falla al crearla, o al cifrar y descifrar una prueba con ella, se crea en el TEE). Nunca exportable.
- `credential.bin` = versión de formato (1 byte) + longitud del IV (1 byte) + IV + texto cifrado de `StoredCredential` {`refreshToken`, `deviceId`, `serverUrls`, `issuedAt`, `formatVersion`, `confirmed`} con los datos asociados `app.devicecloud.android/credential/v1`. Al estar la clave atada al móvil, una copia del fichero no sirve en otro equipo (el `machineId` de E6 no hace falta).
- **Escritura atómica y durable**: temporal en la misma carpeta, `FileOutputStream.fd.sync()`, `rename` y `Os.fsync` de la carpeta; antes, en cada escritura, `Os.fsync` de la carpeta padre. Si un `fsync` falla, `save` lanza y queda la credencial anterior o la nueva, íntegra.
- **Credencial ilegible** (clave inexistente, `KeyPermanentlyInvalidatedException`, etiqueta GCM mala o formato malo; cualquier otro fallo del Keystore, incluida `UnrecoverableKeyException`, se propaga y no borra nada). Al guardar, la clave solo se sustituye si está invalidada; una `UnrecoverableKeyException` al guardar se señala como clave inservible (`CredentialKeyUnusable`) y solo entonces, al vincular, se borra la credencial y se reintenta. `delete()` borra el fichero **y la clave**, para que una clave irrecuperable no impida revincular. El motor no hace ninguna petición, borra el fichero y pasa a `RelinkRequired` local; la PWA ofrece revincular (§8.4).
- El almacenamiento de credencial cifrada (CE) solo está disponible tras el **primer desbloqueo** después de arrancar el móvil: hasta entonces no hay copias (la app no es *direct boot aware*).
- **La confirmación de la cuenta dueña vive en la credencial**: `confirmed` es falso al canjear y pasa a verdadero al confirmar (§8.1), en un guardado atómico. `LinkPendingConfirmation` y `Active` salen siempre de la credencial, así que un `state.db` rehecho (§6) ni pide confirmar otra vez ni activa un vínculo sin confirmar; con la base rehecha no se conoce el nombre de la cuenta dueña. Los demás estados de sesión (`RelinkRequired`, `LinkOutcomeUnknown`) están en el estado local y perderlos es inocuo: el servidor vuelve a responder `invalid_grant`, o se vuelve a vincular.
- La credencial nunca se escribe en el log, en `state.db`, en el puente ni en un aviso; el canal HTTP redacta `refresh_token`, `access_token`, `link_code` y `Authorization`.

### 8.3 Refresco rotatorio, gracia y persistencia atómica

Las reglas de [agente-pc.md §7.2](agente-pc.md#72-refresco-rotatorio-gracia-y-persistencia-atómica) sin cambios: un solo refrescador (`Mutex` del proceso, §7.6); **persistir antes de usar** (si `save` falla, R2 se conserva en memoria, no se hace ninguna otra petición y se reintenta el guardado); conectividad comprobada antes de presentar el refresh; un fallo antes de enviar no abre la gracia; *timeout* de 4 s (`TokenRequestTimeout`, **propuesta local**) con la respuesta tardía **descartada** y hasta 2 reintentos con el mismo R1 dentro de la gracia de 10 s (`DeviceRefreshReuseLeeway`, a revisar con S3); fuera de la gracia, `invalid_grant` → `RelinkRequired`. Lo propio de Android:
- Los dos reintentos salen a los ~3 s y ~6,5 s del primer envío (**propuesta local**). No cuentan los intentos que no llegaron a salir ni los `429` y `503` (se respeta `Retry-After` si cabe en la gracia). Agotada la gracia, la siguiente llamada vuelve a presentar el mismo refresh token, que es lo único que queda (§7.2 de agente-pc).
- Con el disco lleno, R2 se conserva en memoria aunque tampoco se pueda escribir la nota en `state.db`.
- El refresco corre en un contexto **no cancelable** (`withContext(NonCancellable)`) con su propio tiempo máximo: una `StopSignal` de WorkManager no lo corta entre recibir y guardar R2.
- **Proceso matado entre recibir y guardar R2** (el sistema mata la app, se acaba la batería): al volver, el motor presenta R1; dentro de la gracia vale como reintento, fuera es `RelinkRequired` y aparece la notificación de revinculación (§10).

### 8.4 Revinculación y revocación

- **`relink_required`**: el motor deja de llamar al servidor y avisa (§10). En la app, con la Sesión `Pwa` del dueño, «Revincular» pide `POST /api/devices/link-codes {deviceId}` y canjea el código como en §8.1, pasando ese `deviceId` como `relinkDeviceId` (Q34, Q148.3): se conservan `deviceId`, `DeviceRoot`, Jobs, historial y el índice local.
- Rechazar la confirmación al revincular no revoca ni borra nada del Dispositivo (§8.1, Q148.3): conserva `deviceId`, Jobs, historial e índice y se puede volver a intentar.
- **Revocado** (el servidor no lo distingue de `relink_required` al refrescar): la PWA consulta `GET /api/devices`; si está revocado, ofrece «Vincular como Dispositivo nuevo». Con un `deviceId` distinto, o si el índice tiene datos y no consta de quién es, el motor borra el índice y empieza sin línea base (E6 §7.1).
- Volver a vincular guarda la credencial nueva encima de la anterior (guardado atómico): si falla, la anterior sigue sirviendo. Un canje sin respuesta no bloquea una credencial anterior que seguía activa.
- La PWA avisa, como 0037, de que si sospecha un robo debe revocar en lugar de revincular (Q65).

### 8.5 Desvincular

`unlink({mode})` con confirmación nativa (Q101, como `devicecloud-agent unlink`): `relink` (por defecto) → `POST /api/devices/me/unlink {revoke: false}`; `revoke` → `{revoke: true}`; `local` → solo borra la credencial y el estado (sin red), avisando de que en la PWA seguirá activo. Antes, sin dejar que empiece otra Ejecución (tampoco con «Copiar ahora»), detiene la que esté en curso (señal `Unlinked`, sin continuación) y espera hasta 30 s a que suelte el turno de §7.6 **(decisión local)**; si no lo suelta, no desvincula y falla con `run_in_progress`. La Ejecución detenida termina como `user_stopped`. Con la credencial todavía guardada, y salvo en `local` (que es sin red), pide `cancel` con `keepUploaded: false` y `reason: "user_stopped"` de cada Ejecución sin terminar, también de las que no tienen un tramo en marcha; espera como mucho 10 s en total (**decisión local**) y, sin red o sin respuesta, desvincula igual: el servidor la abandonará por inactividad. Después cancela los trabajos de WorkManager, retira los trabajos UIDT en espera (los «Copiar ahora» aceptados y sin empezar; solo si se ha desvinculado) y borra credencial, índice, Jobs, orígenes, Ejecuciones y avisos; al terminar retira las notificaciones de aviso y emite `statusChanged`; conserva las direcciones del servidor (§3.4). En `RelinkRequired` no se presenta el refresh token muerto (§7.2 de agente-pc): `relink` y `local` solo limpian lo local y `revoke` falla, porque ya solo se puede revocar desde la web; lo mismo si el servidor rechaza el refresco durante el propio `unlink`, aunque sea al repetir (y `rejectLink` responde `revoked: false`). Respuesta perdida: un `409 device_not_active` al repetir, o un `401` también con el token de acceso recién refrescado, cuentan como éxito (N6 de E6); si al repetir el servidor rechaza el refresco, no se afirma una revocación que no se ha comprobado: es el caso anterior.

## 9. Puente: API del plugin

Envoltorio tipado en `src/app/shared/native/device-cloud-backup.ts` (`registerPlugin('DeviceCloudBackup')`) **(firmas: decisión local)**. En el navegador (no nativo), el envoltorio responde `notAvailable` y la PWA oculta todo lo de este apartado.

| Método | Qué hace | Confirmación nativa |
|---|---|---|
| `getShellConfig()` | `{configured, serverUrls, appVersion, versionCode}` | - |
| `configureServer({url, altUrl?})` | §3.4 | Sí |
| `openAuthorization({url})` | §3.3: abre `AuthActivity` (ADR-0034); evento `authCallback` | - |
| `getDeviceStatus()` | Estado sin secretos: `credentialState` (`none`, `link_pending_confirmation`, `active`, `relink_required`, `link_outcome_unknown`, `credential_unreadable`, `protocol_unsupported`, `credential_not_persisted`), `deviceId`, `deviceName`, Jobs con próxima y última Ejecución, orígenes con su sonda y permiso, avisos (`StatusNote`), batería, permiso de notificaciones, actualización disponible | - |
| `link({code, deviceName, relinkDeviceId?})` | §8.1: canje y, después, confirmación con la cuenta dueña (si se rechaza, `revoke`) | Sí, tras el canje |
| `unlink({mode})` | §8.5 | Sí |
| `refreshJobs()` | Consulta de Jobs ahora (tras guardar un Job en la PWA o pulsar «Ejecutar ahora») | - |
| `runNow({jobId?})` | §7.1 | - |
| `stopRun()` | `StopSignal` en un punto seguro | - |
| `pickFolder({regrantFor?})`, `pickDocument({regrantFor?})`, `requestMediaAccess()`, `getAllFilesAccess()`, `openAllFilesAccessSettings()` | §4.2, §4.3, §4.6 | Selector o diálogo del sistema |
| `requestBatteryExemption()`, `requestNotificationPermission()`, `openNotificationSettings()` | §7.4, §10 | Diálogo del sistema |
| `checkForUpdate()`, `downloadUpdate()`, `installUpdate()` | §11 | Sí (instalar) |

Eventos: `statusChanged`, `runProgress {jobId, phase, files, bytes}`, `authCallback {url}`, `navigate {route, params}`. Errores con `code` estable (`bridge_unsupported`, `not_configured`, `invalid_server_url` y `server_not_reachable` (de `configureServer`, issue 0246), `server_change_requires_unlink`, `invalid_grant`, `link_outcome_unknown`, `network`, `cancelled_by_user`, `link_rejected` (el usuario rechazó la cuenta dueña; `data` dice qué pasó con el Dispositivo), `credential_not_persisted` (`link` canjeó el código pero el plugin no pudo guardar la credencial en el Keystore: no se hace ninguna petición más, el Dispositivo queda sin vincular en el motor y la PWA pide liberar espacio y ofrece repetir la vinculación con un código nuevo; §8.3, «persistir antes de usar». Distinto es el `credential_not_persisted` de la confirmación, abajo: al repetir `link` solo se vuelve a preguntar, sin canje), `permission_denied`, `unsupported_provider`, `regrant_mismatch`, `run_in_progress`, `update_signature_mismatch`, `update_hash_mismatch`, `unknown_sources_not_allowed`) que la PWA traduce.

Concreciones del puente (0246):

- **`getDeviceStatus`** responde también con el puente apagado (`bridge_unsupported`, §3.5) y solo lee estado local. Forma: `{credentialState?, deviceId?, deviceName?, ownerUserName?, ownerDisplayName?, jobs: [{jobId, name, enabled, nextRunAt?, lastRun?: {startedAt, finishedAt?, phase, endReason?}, sources: [{name, kind?, probe?, access?, missingPermissions}]}], notices: [{key, severity, at, missingBytes?}], battery: {optimizationExempt, powerSaveOrIdle}, notificationsAllowed}`. Sin `clientPath` ni el detalle de los avisos, salvo `missingBytes` en `quota_exceeded:{jobId}` cuando el servidor dijo cuánto falta (el mayor de sus ámbitos). `credentialState` se omite si la credencial no se puede leer en ese momento. `missingPermissions` son los permisos que le faltan a cada origen: `media`, `media_partial`, `media_location` (ubicación de las fotos, §4.3), `all_files`, `folder_access`. `nextRunAt` sigue la pauta de §7.1 sin sus esperas ni condiciones. «Actualización disponible» se añadirá con §11.
- **`link`**: una sola operación de vincular o desvincular a la vez (la segunda, `cancelled_by_user`). `relinkDeviceId` es opcional (ausente o vacío, no cuenta) y solo se usa para decidir qué pasa si se rechaza la cuenta (§8.1). Desde `relink_required` o `link_pending_confirmation` actúa como `unlink` con las Ejecuciones: antes de canjear el código detiene la que esté en curso y no deja empezar otra hasta terminar; si no sale a tiempo, falla con `run_in_progress` sin haber gastado el código **(decisión local)**. El nombre del dispositivo, la cuenta y el host del diálogo salen saneados (sin saltos de línea, controles ni caracteres bidireccionales, sin lo que solo se ve en blanco, con un máximo de tres marcas combinantes seguidas y 60 caracteres por nombre) y aislados con `BidiFormatter`; el nombre del dispositivo, además, sin ninguna comilla (también el que se envía al servidor). `link_rejected` lleva `data.existingDevice` y `data.revoked`. Con `existingDevice: false` (vinculación nueva), `revoked: false` significa que el servidor no se enteró y el Dispositivo hay que revocarlo desde la web. Con `existingDevice: true` (ya existía), `revoked` es siempre `false` a propósito y el móvil queda en `relink_required` (§8.4). Si el proceso muere con el diálogo abierto, el estado queda `link_pending_confirmation` (sin copias) y la siguiente llamada a `link` vuelve a preguntar sin canjear ningún código. El host de los diálogos de `link` y `unlink` es el de la dirección que respondió la última vez; si aún no respondió ninguna y hay dos, se muestran ambas. Si tras el «sí» no se puede guardar la confirmación, `link` responde `credential_not_persisted` aunque `getDeviceStatus` sigue en `link_pending_confirmation`: al repetir `link` se vuelve a preguntar, sin canje. Que no se pueda guardar el nombre del móvil no interrumpe el vínculo.
- **`unlink`**: `mode` es `relink` (por defecto), `revoke` o `local`. Con la credencial muerta, `revoke` falla sin preguntar, sin `code` y con `data.credentialState = relink_required`. Si el servidor no responde (`network`), el vínculo y el trabajo periódico siguen.
- `navigate` solo se emite para las rutas de `ShellRoute` con identificadores UUID, una vez por intent.
- `runNow` sin `jobId` pide «Copiar ahora» de cada Job activado; `stopRun` es el «Detener» de §7.3. `runProgress` se emite con la app abierta, como mucho uno por segundo y con el último avance; `phase` va en minúsculas (como en `getDeviceStatus`).
- `statusChanged` se emite al cerrar cada tramo (también si termina en error) y al pulsar «Detener», para que la PWA relea `getDeviceStatus` y no se quede en el último `runProgress`.

Concreciones del puente (0248) **(mecanismo: decisión local)**:

- **`pickFolder` y `pickDocument`** responden `{clientPath, displayName}` y, `pickFolder`, además `local: true`. `displayName` es el último segmento del id del documento; en la raíz de un volumen, «Almacenamiento interno», «Documents» (`home:`) o el UUID. Solo se toma el permiso de una elección aceptada: al cancelar (`cancelled_by_user`), con otro proveedor, con un `regrantFor` que no coincide o si la pantalla se destruye, no queda ninguno.
- **Lo que no se puede elegir**: otro proveedor, `Android/data` y `Android/obb` de un volumen, y un id con segmentos vacíos, `.` o `..`, responden `unsupported_provider`.
- **`regrantFor`** lo aporta la página: solo abre el selector si es una URI `content` del proveedor de almacenamiento externo con forma de árbol (`pickFolder`) o de documento (`pickDocument`); si no, `regrant_mismatch`. El selector se abre con `EXTRA_INITIAL_URI` = la URI de documento de esa carpeta o fichero (ignora la de árbol). El resultado conserva el `clientPath` en SAF también con el acceso a todos los archivos.
- **`requestMediaAccess`** responde `{missingPermissions, blocked}`: `missingPermissions` como en `getDeviceStatus` (`media`, `media_partial`, `media_location`; vacío es acceso completo) y `blocked` cuando Android ya no muestra el diálogo de un permiso denegado.
- **`getAllFilesAccess`** responde `{granted, available}` (`available: false` solo en la API 29 sin modo heredado). `openAllFilesAccessSettings` abre la pantalla y responde sin esperar; en la API 29, los ajustes de la app.
- Un solo selector o diálogo de permisos (o de `link`) a la vez: la segunda llamada, `cancelled_by_user`.

Concreciones del puente (0249) **(mecanismo: decisión local)**:

- **`requestBatteryExemption`** (`ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`), **`requestNotificationPermission`** (`POST_NOTIFICATIONS`) y **`openNotificationSettings`** (ajustes de notificaciones de la app) no llevan argumentos y resuelven sin datos cuando se cierra su diálogo o pantalla, sea cual sea la elección; la página vuelve a leer `getDeviceStatus`. Antes de Android 13 no hay permiso que pedir y `requestNotificationPermission` resuelve sin diálogo. Comparten el único diálogo a la vez.

## 10. Notificaciones

Decisión del usuario: la notificación obligatoria del servicio en primer plano con el progreso, y avisos locales cuando una Ejecución falla, cuando hay borrados masivos pendientes y cuando hay que revincular; canales configurables. Detalle **(decisión local)**:

| Canal | Importancia | Qué |
|---|---|---|
| `backup_progress` «Copia en curso» | Baja | La del servicio en primer plano o del UIDT: Job, fase, ficheros y bytes; acción «Detener» (§7.5) |
| `backup_alerts` «Avisos de copia» | Normal | Ejecución `failed` (incluida `quota_exceeded`) — como mucho una por Job cada 24 h —; borrados masivos pendientes (`deletions.pendingConfirmation > 0` al cerrar el plan), una por Ejecución, que abre la pantalla de confirmación de 0171; revinculación necesaria (una hasta que se resuelve); protocolo no admitido (`426`, «Actualiza la app»), una por versión |
| `app_updates` «Actualizaciones» | Baja | Versión nueva disponible, una por versión (añadido por el agente: la decisión del usuario pedía que la app avise) |

- `POST_NOTIFICATIONS` (API 33+) se pide desde el estado del móvil al activar las copias; si se deniega, el backup sigue y el estado lo dice.
- **Pantalla bloqueada**: `VISIBILITY_PRIVATE` con una versión pública sin nombres de Job, rutas ni ficheros («Device Cloud: hay un aviso de copia»).
- Al tocar un aviso, la concha abre la PWA en la ruta de §3.5 (lista cerrada, nunca una URL).
- **Cuándo se mira** (0250, decisión local): las reglas (`AlertRules`, en `engine`) se evalúan al cerrarse una Ejecución (al soltar el permiso de ejecución), al empezar sus subidas, tras cada pasada del planificador y al vincular o desvincular. Lo ya avisado se guarda con el estado del motor (`AlertState` y `Config`), así que no se repite tras la muerte del proceso ni aparece de golpe al conceder el permiso.
- **Qué no es un fallo**: una Ejecución detenida por el usuario o por el sistema, o abandonada porque el Job o el plan han cambiado. Una Ejecución completada con `quota_exceeded` en algún fichero sí avisa. Si el servidor no deja abrir la Ejecución porque el destino no está disponible o el Dispositivo no tiene permiso (`job_target_unavailable`, `job_not_authorized`), queda anotada en el móvil como fallida (también la que estuviera a medias; mientras la solicitud de ejecutar siga puesta, el mismo rechazo reutiliza su fila en vez de añadir una por tick) y avisa como tal, con el mismo tope de un aviso por Job cada 24 h; el Job espera a su siguiente pauta. `job_disabled` y `job_not_found` no dejan constancia: lo dice la siguiente consulta de Jobs.
- **Cuándo se retira**: el fallo, con la siguiente copia correcta del Job; los borrados pendientes, cuando un cierre posterior ya no los trae (confirmarlos en la web no lo retira); la revinculación, al vincular; todos los de un Job que ya no está en el móvil.
- E9 añadirá los avisos del servidor (aprobaciones, consulta periódica) sobre estos mismos canales o los suyos.

## 11. Actualización del APK

Decisión del usuario: el servidor publica el APK de la versión compatible (catálogo de E6), la app avisa y, **antes de lanzar el instalador del sistema**, comprueba que el certificado de firma del APK descargado coincide con el suyo; sin autoactualización silenciosa. Flujo **(mecanismo: decisión local)**:
1. **Comprobación**: al arrancar y cada `UpdateCheckInterval` (24 h, **propuesta local**) en el tick, `GET /api/agent-releases` con la Sesión `Device` (sin cabecera de protocolo). Hay versión nueva si existe un paquete `product: devicecloud-android`, `os: android`, `kind: apk` cuya versión SemVer es mayor que la de la app ([backup.md §16.2](backup.md#162-la-app-android-en-el-catálogo)). Aviso en el estado y en `app_updates`; la notificación se retira cuando la app ya tiene esa versión, o el catálogo la retira o la sustituye.
2. **Descarga** (al pulsar «Descargar»): `GET /api/agent-releases/packages/{fileName}` con la Sesión `Device`, reanudable con `Range`, a `noBackupFilesDir/updates/`; se comprueba el **SHA-256** del catálogo (solo detecta corrupción, `update_hash_mismatch`).
3. **Verificación**: `getPackageArchiveInfo(GET_SIGNING_CERTIFICATES)` del fichero: mismo `packageName`; **el conjunto de certificados de firma** (SHA-256 del DER) igual al de la app instalada (con `hasMultipleSigners`, todos; con rotación de clave, el historial de `SigningInfo`); `versionCode` mayor que el instalado; `minSdk` ≤ el del móvil. Si algo falla, `update_signature_mismatch` (o el motivo), se borra el fichero, se registra en el log y el estado lo explica: con el motivo `signature` (o si el rechazo no trae `data.failure`), «El APK descargado no está firmado con la misma clave que esta app: no se instala»; con los demás motivos, «Este paquete no es una actualización válida de la app instalada».
4. **Instalación** (al pulsar «Instalar», con confirmación nativa): si `canRequestPackageInstalls()` es `false`, se explica y se abre `ACTION_MANAGE_UNKNOWN_APP_SOURCES`; después se copia el fichero verificado a una sesión de `PackageInstaller` y se confirma; Android muestra su diálogo y vuelve a verificar la firma. Una actualización firmada con otra clave la rechaza también el sistema.
- **`426 protocol_unsupported`**: el motor deja de sincronizar (como E6 §10), avisa (una notificación por versión instalada) y solo consulta el catálogo y, para saber si el servidor vuelve a admitirla (una vuelta atrás del servidor), los Jobs: una vez en cada tick o `refreshJobs()`, con el token que necesite (y lo que renovarlo pide antes: los metadatos anónimos de `.well-known`). Otro `426` no trae ninguna petición más hasta la pasada siguiente; una respuesta buena (también `304`) reabre el canal sin reiniciar el proceso. Vale cualquier `426`, lo reciba el tick, la Ejecución, un lote o una subida (que no da ningún fichero por fallido): se anota en el estado al recibirlo, antes de evaluar los avisos, y la nota se retira con la siguiente petición del protocolo que el servidor acepte (ni los metadatos, ni el token, ni el catálogo lo son) o al instalarse otra versión de la app, también tras reiniciarse el proceso.
- **Tick (0251) (decisión del agente)**: `devicecloud-tick` hace la comprobación después de los Jobs; un fallo solo se registra y no reintenta el tick.
- **Ficheros (0251) (decisiones del agente)**: la descarga se guarda como `<sha256>.part` y, completa, `<sha256>.apk`; el nombre del catálogo solo sirve para la URL y no admite rutas. Solo se aceptan `200` y `206` (con su `Content-Range`), nunca una redirección, ni más bytes que los declarados. Solo una descarga cortada deja su `.part` para reanudarla; cualquier otro fallo borra el fichero. Antes de la confirmación y después de ella se repiten las comprobaciones de los pasos 2 y 3, y el puerto `UpdateInstaller.launchInstall(file, sha256)` vuelve a calcular el SHA-256 de lo que copia a la sesión (`ApkChanged` si no coincide). Al arrancar y tras actualizar se borra todo lo que no sea de la actualización pendiente. La huella del catálogo no se usa: la referencia es el certificado de la app instalada. El conjunto de certificados se compara con igualdad estricta.
- **Shell (0251) (decisiones del agente)**: la confirmación nativa (la misma protegida que la del servidor, §3.4) nombra la versión y avisa de que la app se cierra y una copia en curso se interrumpe (continúa como tras cualquier muerte del proceso, §12). La sesión de `PackageInstaller` abandona antes las que quedaran, fija el paquete propio y, desde la API 31, exige la acción del usuario; su resultado llega a un receptor no exportado que solo abre el diálogo del sistema. `installUpdate` responde `cancelled_by_user` si se rechaza la confirmación y `unknown_sources_not_allowed` sin el permiso (tras explicarlo y ofrecer los Ajustes; el fichero se conserva). El estado que devuelven los tres métodos es `{installedVersion, downloaded, available?: {version, sizeBytes}, failure?}`.
- **PWA (0251)**: la sección «Versión de la app» de `/this-device`, solo con el móvil vinculado (el catálogo necesita la Sesión `Device`), consulta al abrirse, muestra un indicador sin porcentaje y no repite las explicaciones ni la confirmación nativas; `cancelled_by_user` y `unknown_sources_not_allowed` no se muestran como errores. Si el APK no tiene los métodos (`UNIMPLEMENTED` de Capacitor) o responde `bridge_unsupported`, remite a `<servidor>/devices/install` en el navegador.
- **Motivos de fallo del estado**: `integrity` (`update_hash_mismatch`); `signature`, `package_name`, `version_code`, `min_sdk` y `unreadable` (`update_signature_mismatch`); `network` (`network`); `disk_full` (sin código). El rechazo con código de `checkForUpdate`, `downloadUpdate` e `installUpdate` lleva el motivo en `data.failure` (issue 0251).
- **minisign**: el APK se publica con su firma `.minisig` (decisión del usuario). La app no la verifica (Ed25519 no está en Android antes de la API 33, y la comprobación del certificado y el instalador ya garantizan la misma clave); minisign sirve para verificar la **primera instalación** en un PC, junto con la huella del certificado que muestran la PWA y la documentación ([pwa.md §15](pwa.md#15-ampliaciones-de-e7)) **(decisión del agente)**.

**Publicación** (0252, [backup.md §16.3](backup.md#163-apk-en-la-release-y-en-la-imagen)): el APK de la release toma `versionName` de la etiqueta y `versionCode = major*10000 + minor*100 + patch` (`-Pdevicecloud.versionName`/`-Pdevicecloud.versionCode`; sin ellas, `0.1.0`/1), se firma con `apksigner` v2 y v3 tras `zipalign` y se comprueba contra la huella de `installers/android-signing-certificate.sha256` (`scripts/android-release.sh`). Claves y secretos: [release-signing.md](../setup/release-signing.md).

## 12. Ciclo de vida y recuperación tras fallos

Además de la tabla de [agente-pc.md §12](agente-pc.md#12-recuperación-tras-fallos) (a mitad de lotes, cierre, subida, último `PATCH`, `complete`, Ejecución cerrada en el servidor, revinculación):

| Fallo | Qué pasa |
|---|---|
| Android mata el proceso a mitad de un tramo (memoria, batería, el usuario la quita de recientes) | WorkManager relanza el trabajo; el tramo continúa por su `LocalRun` (lotes con el mismo `batchId`, `HEAD` de la subida guardada); la concesión de §7.6 de un proceso que murió (otro `OwnerBootId`) queda **libre en el acto**; los 90 s solo se aplican a un trabajo colgado dentro del mismo arranque (§7.6) |
| … y la Ejecución se cancela desde la PWA mientras el proceso está muerto | Al reanudar, el motor lee la Ejecución (`GET`): si está `cancelled`, cierra la `LocalRun` y **no abre otra** hasta la siguiente pauta del Job; una orden de «copiar ahora» dada después de empezar esa Ejecución sí copia; el trabajo UIDT guarda en sus extras la hora de la orden, así que relanzado por el sistema no cuenta como una orden nueva (**decisión local**) |
| … entre recibir y guardar el refresh rotado | §8.3: gracia o `relink_required` |
| `onTimeout` del servicio `dataSync` | §7.3: punto seguro en menos de 5 s y continuación como trabajo normal |
| WorkManager para el trabajo (`onStopped`) | §7.5: punto seguro, sin cancelar la Ejecución en el servidor |
| Reinicio del móvil | WorkManager reprograma el tick; sin copias hasta el primer desbloqueo (§8.2) |
| Actualización de la app | Mismo paquete: los trabajos y el estado se conservan; el motor migra el esquema si hace falta |
| «Forzar detención» | Sin copias hasta abrir la app (§7.4) |
| Permiso SAF revocado o tarjeta extraída a mitad de Ejecución | El origen queda incompleto o `AccessLost`: sin borrados; lo ya subido se conserva; las subidas que no pueden leer el fichero se omiten con `client_unreadable` |
| MediaStore rehace su base | `Changed` en ese volumen: sin borrados; la línea base se rehace |
| Keystore inutilizable | §8.2: credencial ilegible → revincular |
| `state.db` corrupta | §5.3: sin línea base, sin borrados |

## 13. Red, reloj y servidor

Las reglas de [agente-pc.md §13](agente-pc.md#13-reloj-red-y-servidor) se aplican tal cual: aviso de reloj desajustado frente a `serverTime` (5 min, sin corregir nada; la caducidad del *access token* se mide con `elapsedRealtime`); **presupuesto propio** del 80 % de los límites de `GET /api/backup/protocol`; `429` y `503` respetan `Retry-After` y, sin él, espera exponencial con *jitter* hasta 5 min; tras 10 fallos seguidos, el Job espera al siguiente tick; nunca más de una Ejecución abierta ni de las 10 diarias; `426` y `401` paran; **lista cerrada** de peticiones que se reintentan (las idempotentes del protocolo; nunca `/connect/token` a ciegas, ni `unlink`, ni `PATCH`/`POST` de tus sin un `HEAD` antes). La política de reintentos de WorkManager es exponencial (30 s inicial, **propuesta local**) y solo se usa para fallos de red; un `429`/`503` reprograma el trabajo con `setInitialDelay` = `Retry-After`. El tick periódico nunca abre más de una Ejecución por pasada.

## 14. Seguridad

| Amenaza | Mitigación |
|---|---|
| Un fichero visto en la PWA (HTML, SVG, PDF) invoca el plugin | En el APK no hay `iframe` (`frame-src 'none'`): el contenido de usuario se ve en `<img>`/`<video>`/`<audio>` con `crossorigin="anonymous"` o en el navegador del sistema (PDF siempre); el marco principal solo carga `https://localhost/` y rechaza `blob:`, `data:`, `javascript:`, `file:`, `content:` e `intent:`; Capacitor solo despacha llamadas del **marco principal** y del origen de la app (un `iframe` del mismo origen llega a ellas por `parent`, §3.5: por eso no hay ninguno); confirmación nativa para desvincular; sin puente heredado; `allowNavigation` vacío (§3.1, §3.5). Prueba en el emulador (0256) |
| Un XSS cambia la carpeta desde la que se sirve la app (`WebView.setServerBasePath`) o usa `CapacitorHttp`/`CapacitorCookies` | `CapacitorHttp` y `CapacitorCookies` desactivados; el plugin `WebView` sustituido por uno que no cambia la ruta base, y la ruta base guardada se borra al arrancar (§3.5) |
| El código de autorización o la cookie del inicio de sesión llegan a otra app o al WebView de la PWA | Inicio de sesión en `AuthActivity`, en otro proceso y con otro almacén de datos, sin puente; redirección capturada y comparada de forma exacta; la `redirect_uri` no resuelve (ADR-0034, §3.3) |
| XSS en la PWA del APK | CSP estricta con Trusted Types y los orígenes exactos del servidor (§3.2); y aunque ocurriera, el puente no da tokens y lo sensible exige confirmación nativa (§3.5) |
| La Sesión `Pwa` y la credencial del Dispositivo en el mismo proceso | Clientes HTTP distintos (WebView y OkHttp del motor), sin compartir cookies ni cabeceras; el puente no acepta ni devuelve tokens; la Sesión `Device` no sirve para la PWA (API REST cerrada a `Device`, U1 de E6) y la Sesión `Pwa` no la ve el motor; cerrar sesión no desvincula |
| Robo de la credencial por otra app | Almacenamiento interno de la app; clave en el Keystore, no exportable; la credencial no sale del proceso |
| `allowBackup` y extracción por `adb` | `android:allowBackup="false"`, `android:fullBackupContent="false"` (API ≤ 30) y `android:dataExtractionRules` que excluyen todo de `cloud-backup` y `device-transfer` (API 31+); `debuggable=false` en la compilación de publicación (sin `run-as`); el estado en `noBackupFilesDir`. Con `allowBackup="false"`, la APK publicada queda fuera de `adb backup` y de la copia en la nube; la transferencia entre móviles (Android 12+) ignora ese atributo y aplica las reglas de extracción. Una APK **de depuración** sí entra en `adb backup`, sin aplicar ninguna regla (sale el almacenamiento del WebView, como con `run-as`; no lo de `noBackupFilesDir`). Con una copia del fichero, la clave del Keystore no viaja |
| Root o quien ejecuta código como la app | **Riesgo aceptado** (como `root` en E6): puede usar la credencial; con U1 de E6 solo sirve para subir copias y leer los `DeviceRoot` del Dispositivo ([ADR-0032](../adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)); el propietario lo revoca desde la PWA |
| Móvil con varios perfiles de usuario | Cada perfil es una instalación con su estado, su Keystore y su Dispositivo; la app solo lee lo que Android expone a su perfil (§4.1) |
| APK falsificado | Comprobación del certificado de firma, del paquete y del `versionCode` antes de lanzar el instalador; Android rechaza una actualización con otra clave; SHA-256 solo para corrupción; minisign y huella del certificado para la primera instalación (§11) |
| Borrados propagados por un permiso SAF revocado, una tarjeta SD extraída (también entre el escaneo y el lote) o MediaStore que reindexa | Sondas `AccessLost`, `NotFound` por volumen y `Changed` por versión de MediaStore; comprobación final con la regla B2 (sonda nueva con la misma identidad, permiso y carpeta padre listada; si no, `Unknown`), con MediaStore y con el disco; en la API 29 sin modo heredado, `Unknown`; un Documento SAF nunca produce borrados; línea base solo con escaneo completo; umbral de borrado masivo del servidor (§4.3, §4.5, §4.6, §6.4) |
| Proceso matado a mitad de la rotación del refresh o de una subida | Persistir antes de usar en contexto no cancelable; `HEAD` y `Upload-Offset` al reanudar (§7.3, §8.3) |
| Dos trabajos a la vez | `Mutex` y concesión en SQLite (§7.6) |
| Servidor suplantado (TLS) | Solo `https`; CA del sistema y del usuario (Q107); sin aceptar errores TLS; sin texto en claro |
| DoS al servidor | Presupuesto del 80 %, `Retry-After`, *backoff*, parada ante `426` y `401`, una Ejecución a la vez, tick único (§13); los límites de E4 en el servidor siguen siendo la defensa |
| Vincular el móvil a otra cuenta u otro servidor sin que el usuario lo sepa | Confirmación nativa del host al configurar el servidor y, tras el canje, de la cuenta dueña (si se rechaza, se revoca el Dispositivo) (§3.5, §8.1); la URL del servidor solo cambia con el Dispositivo desvinculado (§3.4) |
| Notificaciones en la pantalla bloqueada | Versión pública sin detalles (§10) |
| Datos del WebView (refresh de la Sesión `Pwa`) | Almacenamiento privado de la app, excluido de las copias; rotación con detección de reutilización (E1) |

## 15. Ajustes del motor

Constantes del motor en `EngineSettings` (no las cambia la PWA) **(propuestas locales; las marcadas con S3, a revisar con S3; `FullVerifyInterval` es la decisión del usuario U4 de E6)**: `TickInterval` 15 min; `SliceMaxDuration` 8 min (S3); `OnTimeoutStopBudget` 5 s (S3); `MaxParallelUploads` 2 (S3); `UploadChunkMaxBytes` 8 MiB (S3); `ConditionRecheckInterval` 60 s; `HashParallelism` 1; `HashRereadAttempts` 3; `TokenRequestTimeout` 4 s (S3, con la gracia de 10 s); `RequestTimeout` 100 s (los `PATCH`, con 60 s sin progreso); `RunLeaseHeartbeat` 30 s y `RunLeaseExpiry` 90 s dentro del mismo arranque (otro arranque libera al momento); objetivo de reanudación tras la muerte del proceso, menos de 1 min (lo mide 0255); `LinkOutcomeCandidateWindow` 15 min (§8.1); `UseRootInodeIdentity` activado (S3, §4.5); `RateBudgetFraction` 0,8; `MaxConsecutiveFailures` 10; `WorkBackoffInitial` 30 s; `FullVerifyInterval` 7 días; `UpdateCheckInterval` 24 h; `ClockSkewWarning` 5 min; `FailedRunAlertMinInterval` 24 h; `CorruptStateCopiesKept` 1; log de 5 MiB × 5. Lo que manda el servidor (límites del protocolo, límite de ancho de banda) no se configura aquí.

## 16. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Motor (JVM) | Filtros (tabla JSON compartida), prefiltro, salvaguardas (cada fila de §4.5 y §4.3 con fakes: árbol revocado, volumen ausente, versión de MediaStore cambiada, acceso parcial, escaneo incompleto, índice rehecho), plan y continuaciones, máquina de fases, pauta (intervalo, cron con zona horaria, recuperación única, salto de reloj), condiciones (`Unknown` = cumplida), refresco (gracia, respuesta tardía descartada, persistir antes de usar, fallo de guardado), presupuesto y `Retry-After` | `android/engine/src/test` (JUnit con `mockwebserver`) |
| Contrato por puerto | Suites abstractas de `SourceReader` (las tres variantes), `CredentialStore`, `EngineStateStore`, `DeviceConditions` y `UpdateInstaller`: las pasan los fakes (JVM) y los adaptadores reales (Robolectric donde sus *shadows* bastan; instrumentados en el emulador para SAF, MediaStore, Keystore y `PackageInstaller`) | `android/engine/src/testFixtures`, `android/devicecloud-backup/src/test` y `src/androidTest` |
| Contrato con el servidor real (CI) | Los clientes del protocolo v1 y el `TusUploader` contra la imagen del servidor en Docker: una Ejecución completa y los casos de tus de `TusServerContract` que usa el motor. Fuera de `./gradlew check` (tarea `:engine:serverContractTest`, que no necesita Docker hasta que se pide) | `android/engine/src/test/.../contract` y `android/server-contract.sh` (job `android`) |
| Paridad del protocolo | Los DTOs Kotlin leen y escriben las muestras JSON que genera una prueba de .NET desde `Shared/DeviceCloud.Contracts` (`tests/Fixtures/protocol-v1/`) | `android/engine/src/test` y `tests/Unit` |
| Integración en emulador (CI) | App de depuración en un emulador (API 36 en cada PR; API 29 en una ejecución diaria, **propuesta local**) contra la imagen del servidor en contenedor (alcanzable como `localhost` con `adb reverse`, con el certificado de `localhost` que la compilación emite con la CA de pruebas de `debug-overrides`): vincular, primera copia, incremental, borrados con `propagate` y masivos, permisos revocados, tarjeta virtual extraída, `relink_required`, `426`, actualización. Hechos los grupos `copy`, `sources`, `deletions`, `link`, `update` y `protocol` | `tests/E2E/android` (issue 0254) |
| Fallos | Proceso matado en cada fase (`am kill`), `onStopped` forzado, Doze forzado (`dumpsys deviceidle force-idle`), dos trabajos, corte entre recibir y guardar el refresh, base corrupta. Hechos los grupos `death`, `limits` y `state` | `tests/E2E/android` (issue 0255) |
| Seguridad | Puente desde contenido de usuario (HTML y SVG subidos y vistos en la PWA intentan `androidBridge.postMessage`), navegación `blob:` y `data:` en el marco principal, `parent.androidBridge` desde un `iframe`, `WebView.setServerBasePath`, aislamiento de la cookie del inicio de sesión, `adb backup` y `bmgr`, perfiles (`pm create-user`), APK con otra firma, CSP, notificaciones en la pantalla bloqueada, DoS. Hecho el grupo `security` | `tests/E2E/android` (issue 0256) |
| API 29 | Emulador con la API 29: identidad de MediaStore global, comprobación final con el modo heredado y sin él (`Unknown`), ruta directa oculta sin el modo heredado | issues 0234, 0235, 0238 y la ejecución diaria de 0254 |
| PWA | Vitest del envoltorio del puente (`notAvailable` en el navegador), pantallas nuevas con Playwright en modo navegador simulando el puente, axe | `src/Web/devicecloud-pwa`, `tests/E2E` |
| Móvil real (S3) | Ajuste de la estrategia con la medición (0258) y lista de comprobación de §16.1 | issues 0258 y 0257 (manual) |

**Emulador de los instrumentados del plugin** (parte de 0254): `android/emulator-tests.sh [--api 36|29]` instala con `sdkmanager` la imagen `google_apis` x86_64 (admite `adb root`), crea un AVD desechable, espera al arranque y al almacenamiento, desactiva las animaciones y ejecuta `:devicecloud-backup:connectedDebugAndroidTest`; también vale en local, con KVM. En la CI, job `android-instrumented`, que construye antes la PWA (`ng build --configuration android` y `cap sync`) y añade `:app:connectedDebugAndroidTest` con `--continue`, para ver y subir los fallos de ambos módulos en la misma ejecución. Los tests que bloquean el teléfono (`@LocksTheDevice`) se ejecutan al final en otra invocación de Gradle, para que un desbloqueo fallido no arrastre a los demás; los resultados del plugin de la primera quedan en `build/emulator/main-run`. Cuándo corre: API 36 en el push a la rama por defecto y en `workflow_dispatch`, que añade la API 29; no corre en los PR. La entrada `only_android` deja solo los jobs de Android.

**Extremo a extremo de la app** (issue 0254): los escenarios los conduce desde el anfitrión el ejecutor de Playwright de `tests/E2E` (`tests/E2E/android`, sin dependencias nuevas): la web de la app por su WebView (`_android`, sin instalar su *driver*) y las ventanas que no son de ella (confirmaciones nativas, inicio de sesión aislado, selector del sistema) con `uiautomator dump` e `input` por `adb`. Desde el anfitrión se reutilizan las semillas y las consultas a la API de la E2E, y el conductor sobrevive a que la app muera o se reinstale. `run.sh up` levanta la pila de `stack.sh` con TLS en `https://localhost:8443` y el certificado de la CA de pruebas; `run.sh test [grupo…]` instala la APK de depuración, hace `adb reverse` y ejecuta los grupos que se le dan (cada uno un fichero `.spec.ts`, con un usuario nuevo y la app borrada con `pm clear`) o todos. Cada paso se comprueba en el servidor (Dispositivo, `DeviceRoot`, hashes, Versiones, papelera y Ejecuciones). Antes del primer fichero, `run.sh` oculta los diálogos de error del sistema (`hide_error_dialogs`; un emulador recién arrancado puede tapar la app con «System UI isn't responding») y espera a que acaben los avisos de arranque y el lanzador siga delante sin ANR nuevos; como así un fallo de la app no se vería en pantalla, cada fichero falla al terminar si el `logcat` trae un `ANR in`, una excepción sin capturar o una caída nativa (`Fatal signal` o su volcado) de un proceso de `app.devicecloud.android`. En `security`, que adelanta el reloj del móvil, lo comprueba cada caso y distingue las líneas nuevas por su contenido y no por su hora. Los casos de un fichero son pasos de una historia en serie, salvo en `security`, `limits`, `state` y `protocol`, donde son independientes: tras un fallo, el siguiente parte de una instalación nueva. Los proxies de las pruebas mantienen las conexiones ociosas 130 s, como Kestrel. En la CI, job `android-e2e` (`emulator-tests.sh --exec`), de 30 min como mucho por cada una de las seis partes en que la matriz reparte los grupos (`copy sources`, `deletions link`, `protocol update`, `security`, `death`, `limits state`; un grupo suelto, en una sola, y la API 29, que solo comprueba el aviso, también): API 36 en cada PR, API 29 en la ejecución diaria y las dos en `workflow_dispatch`, donde `only_android_e2e` deja solo este job y `android_e2e_group` elige el grupo. Si falla sube capturas, árboles de ventanas y el `logcat` y el registro del servidor sin tokens ni contraseñas. Si el WebView de la imagen es anterior al mínimo que pide la app (§3.5; la de API 29 trae Chrome 74 y la app pide 119), solo se comprueba que sale el aviso en lugar de la web (`webview-notice.spec.ts`): el recorrido completo en Android 10 no lo cubre la CI, que lo prueba solo en API 36, y queda en las pruebas manuales ([Q148](../research/05-preguntas-resueltas.md#q148).1). En API 36 un WebView antiguo hace fallar el job. Grupo `sources`: la tarjeta es un disco virtual del sistema (`sm`) que se expulsa, y el permiso de la carpeta se revoca borrando los datos del proveedor del sistema que lo concedió (`pm clear com.android.externalstorage`); en ambos casos, con los Jobs en `propagate`, el servidor no manda nada a la papelera. Grupo `deletions`: 30 de 60 ficheros borrados quedan pendientes, se toca el aviso del sistema, que abre el Job, y se confirma en la web. Grupo `link`: la app se entera al pedir una copia con la credencial ya retirada; con la revinculación forzada por el propietario avisa, deja de llamar (20 s sin ninguna petición en el registro de peticiones del servidor, con la app en segundo plano), y al revincular desde el aviso sigue siendo el mismo Dispositivo, con su `DeviceRoot` y su Job, y solo sube lo nuevo; con el Dispositivo revocado avisa igual, deja de llamar y los ficheros siguen en el servidor. Grupo `update`: `run.sh up` compila una APK con `versionCode` 2 firmada con la clave de depuración de la instalada y una copia firmada con otra clave generada al vuelo (no se guarda), y la ejecución usa una copia del catálogo en `tests/E2E/.android/packages`; publicar en él reinicia el servidor, que lee el catálogo una vez por proceso. La de otra clave se descarga, se rechaza, se borra y no llega al instalador; la de la misma clave se instala desde el instalador del sistema (la app tiene ya permitido instalar) y la versión nueva conserva el Dispositivo, el Job y el índice: la copia siguiente sube solo lo nuevo. Grupo `protocol`: el servidor solo tiene la versión 1, así que un proxy TLS en Node entre el móvil y él (con `adb reverse` hacia el proxy y el mismo certificado) responde `426 protocol_unsupported` en las rutas del protocolo como si exigiera la 2. La app avisa «Actualiza la app», el motor no vuelve a preguntar antes del tick siguiente (20 s sin peticiones suyas en el proxy) y en el servidor no aparece ninguna Ejecución ni fichero nuevo. Grupo `security` (0256): otro proxy TLS apunta en memoria los tokens que entrega el servidor (los del Dispositivo se distinguen porque el motor no envía `Origin`) y se comprueba que no aparecen en el almacenamiento web, los ficheros de la app, la respuesta del plugin ni el `logcat`; los intentos contra el puente se cuentan en el registro de Capacitor, con una llamada legítima como control; los ficheros HTML, SVG y PDF subidos se abren en el navegador del sistema; `adb backup` de la APK de depuración no saca la credencial ni el estado (el almacenamiento del WebView sí, por ser de depuración), `bmgr backupnow` a la nube se rechaza y en una transferencia simulada con el transporte de pruebas (`is_device_transfer`) no hay nada que llevar (Android mide 0 bytes y el transporte la rechaza); una APK con otra firma no se instala; un segundo usuario del móvil se vincula como otro Dispositivo, no lee la credencial del primero y su copia de la galería no sube nada de él (se omite si la imagen no permite crearlo); la cookie se lee por DevTools, con cookies de control; los casos no van en serie: cada proceso de Playwright vincula antes de su primer caso (en `beforeEach`), solo los que necesitan ficheros copiados crean el Job y, tras un fallo, el siguiente parte de una instalación nueva; tras cerrar sesión y adelantar el reloj, la pauta copia; y el aviso de borrado masivo (30 de 60 ficheros) es `VISIBILITY_PRIVATE` sin nombres de ficheros ni de carpetas, mirado con la pantalla apagada: el emulador no tiene bloqueo seguro, así que no se ve lo que el sistema enseña en la pantalla bloqueada; el texto de la versión pública lo cubre `AndroidNotifierTest`. La sesión `Device` contra las rutas de la PWA la cubre `DeviceRestClosureTests`, el 429 con `Retry-After` y los 10 intentos `ChannelRetryTest`, y la redirección parecida `AuthorizationTest`. La transferencia real entre dos móviles queda para 0257. Grupo `death` (0255): el proxy retiene la petición de una fase, o la respuesta del servidor, y en ese punto se mata el proceso con la app atrás (`am kill`, o `kill -9` con `run-as` si Android no lo da por matable; el registro dice cuál): escaneo de 200 ficheros, lote sin recibir, cierre del plan, subida, último `PATCH` sin respuesta y `complete` sin respuesta. Las Ejecuciones se piden como «Ejecutar ahora», así que las hace `devicecloud-run`. Sin abrir la app, la Ejecución termina `completed`, no se abre otra, cada fichero queda con una sola Versión y la papelera sigue vacía; en la subida, el primer `PATCH` del tramo relanzado tiene que llegar en menos de 1 min desde la muerte, y la medida sale en el registro de la prueba. Grupo `limits` (0255): con una Ejecución retenida en su primer `PATCH` se le quita algo y se comprueba el servidor: otro «Copiar ahora» (la web deshabilita el botón, así que se llama al plugin) no abre una segunda Ejecución hasta que acaba la primera; sin red, WorkManager detiene el trabajo, la Ejecución queda abierta y al volver la red es la misma la que termina; en Doze forzado se suelta la petición y el móvil sigue 45 s en `IDLE` sin abrir otra Ejecución, y al salir termina la misma; que Android detenga el trabajo depende de si es un servicio en primer plano (§7.3) y `adb reverse` no se corta, así que el efecto de Doze en un móvil real queda para 0257; y tras `am force-stop` no queda trabajo programado ni se pide nada hasta abrir la app. En todos, una sola Versión por fichero y la papelera vacía. Grupo `state` (0255): con `state.db` sustituida por bytes aleatorios, la Ejecución siguiente la rehace sin línea base y no borra nada en un Job en `propagate`; y con la muerte del proceso entre recibir el refresh rotado y guardarlo (marca que solo lee la compilación de depuración; `verify-apk.sh --release` comprueba que la publicada no la lleva), pasado el margen del servidor la app queda en «Vuelve a vincular» y no insiste. Fuera de la CI: el fin del tiempo del servicio `dataSync` (`onTimeout`), que se prueba con Robolectric (`RunPlatformTest`, `SliceRunnerTest`), y el reinicio del móvil (`RunGateTest`, `SchedulerTest`).

### 16.1 Lista de comprobación en el móvil real

La ejecuta el usuario con el material de S3 (`spikes/s3-android/`) y la app de E7 en al menos un móvil con Android 15 o posterior, y anota los resultados en `docs/research/07-spike-s3-android.md` (que crea 0006):
1. Primera copia grande iniciada desde la app (UIDT en API 34+): tiempo, batería, que no se corta a las 6 h.
2. Copia de la pauta con la app cerrada, **sin** exención de batería, 24 h: cuántos tramos, cuánto avanza en Doze, si el fabricante mata el proceso.
3. Lo mismo **con** exención: si los tramos se promueven a primer plano y cuánto dura `dataSync` hasta `onTimeout`; si el motor para en menos de 5 s.
4. Cortes de red y modo avión a mitad de subida: reanudación sin repetir bytes confirmados.
5. Matar la app (recientes y `am kill`) en cada fase: continuación.
6. Revocar el permiso SAF, extraer la tarjeta SD y «borrar el almacenamiento» de MediaStore entre dos Ejecuciones: ningún borrado propagado.
7. Estabilidad de `st_ino` de la raíz en rutas directas tras reiniciar (decide §4.5).
8. Valores finales de `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes`, `TokenRequestTimeout`, `UseRootInodeIdentity` y `DeviceRefreshReuseLeeway`, y si los límites de tus del servidor (0132) cambian.

## 17. Ampliaciones del servidor y de la PWA

| Qué | Dónde | Issue |
|---|---|---|
| La app en la cabecera `DeviceCloud-Agent`, el APK en el catálogo y la incidencia `client_source_access_lost` | [backup.md §16](backup.md#16-ampliaciones-de-e7) y [protocolo-backup.md §9](protocolo-backup.md#9-ampliaciones-de-e7) | 0221 |
| Cliente OAuth `devicecloud-android` (ADR-0034) y cuenta dueña en la respuesta de la vinculación (N11) | [identity.md §14.1 y §14.3](identity.md#141-cliente-oauth-devicecloud-android) | 0222 |
| CORS para el origen de la app (también en los tickets de contenido) | [identity.md §14.2](identity.md#142-cors-para-el-origen-de-la-app) | 0223 |
| APK firmado en la release y en la imagen | [backup.md §16.3](backup.md#163-apk-en-la-release-y-en-la-imagen) | 0252 |
| PWA dentro del APK, pantallas del móvil, APK en la página de instalación | [pwa.md §15](pwa.md#15-ampliaciones-de-e7) | 0244–0251, 0253 |

Authorization, Storage, Ingest y Settings no cambian: el Dispositivo Android es un Dispositivo más (`Platform = Android`), con la misma API cerrada a las Sesiones `Device` (U1 de E6).

## 18. Preguntas abiertas y dependencias

| Pregunta | Resolución |
|---|---|
| [Q105](../research/05-preguntas-resueltas.md#q105) | **Resuelta** (2026-11-10, PR #17): dependencias de la app: Capacitor 8, WorkManager, OkHttp, `androidx.webkit`, `kotlinx-coroutines-core` y `org.json:json` en `:engine` (estas dos, decisión del usuario U4) y las de test (JUnit, Robolectric, AndroidX Test, UI Automator, `mockwebserver`); sin Room, kotlinx.serialization, Moshi, cliente tus de terceros, AppAuth, plugins oficiales de Capacitor ni `androidx.browser` (§2.5; 0224, 0226, 0231, 0245) |
| [Q106](../research/05-preguntas-resueltas.md#q106) | **Inicio de sesión resuelto** por el usuario (U1, [ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)). **Resuelta** (2026-11-10, PR #17) también el origen: PWA empaquetada en `https://localhost` con CORS solo para ese origen y solo con `Authorization` o ticket de contenido (§3.1; 0223, 0244) |
| [Q107](../research/05-preguntas-resueltas.md#q107) | **Resuelta** (2026-11-10, PR #17): confiar en las CA del sistema y del usuario; sin texto en claro ni excepciones TLS (§3.4; 0244) |

Dependencias de otras épicas: E4 (protocolo), E1 (vinculación, gracia, revinculación y `force-relink`: 0028, 0034, 0135), E5 (formato de las rutas 0148, PWA 0152–0153, Jobs 0169–0171, `write` sobre el `File` existente 0145) y la **fase A de E6** (límite de subida 0179, versión del agente 0180, catálogo 0181, `unlink` 0182 y la API cerrada a las Sesiones `Device` 0217); la publicación del APK reutiliza la de los paquetes del agente (0209). El spike **S3** (0006) solo bloquea el ajuste de la estrategia y de las cifras del segundo plano (0258) y la lista de comprobación en el móvil real (0257); la mecánica (0242) se implementa antes con las cifras provisionales (revisión del PR #16, B4).

## 19. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0340](../../issues/09-notificaciones/0340-consultar-los-avisos-del-servidor-desde-el-plugin.md), [0341](../../issues/09-notificaciones/0341-activar-los-avisos-en-este-movil-desde-la-pwa-del-apk.md) y [0345](../../issues/09-notificaciones/0345-probar-los-avisos-del-servidor-en-el-emulador.md)). Decisión del usuario: **sin UnifiedPush**; el plugin consulta los avisos del servidor periódicamente con WorkManager (mínimo 15 min) y al abrir la app; quien quiera inmediatez usa el webhook de ntfy. Credencial: la Sesión `Device` del plugin, limitada al canal Android de su Dispositivo ([ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md), [Q120](../research/05-preguntas-resueltas.md#q120)); servidor en [notifications.md §9](notifications.md#9-canal-android).

- **Consulta**: en cada tick de la pauta (§7.1, `TickInterval` 15 min) y al pasar la app a primer plano, si el estado es `active`, `GET /api/notifications/device-feed?after=<cursor>` con el canal HTTP del motor (cabeceras, `Retry-After`, presupuesto y redacción de §13); sin cabecera de protocolo. Un `401` sigue el flujo de refresco y revinculación de §8; un `429` respeta `Retry-After`; sin red, no hace nada. No despierta el móvil: va con el tick que ya existe.
- **Mostrar**: cada entrega en el canal nuevo `server_alerts` «Avisos del servidor» (importancia alta para `Critical` y `approval.pending`, normal el resto) con `VISIBILITY_PRIVATE` y versión pública «Device Cloud: tienes un aviso»; título y resumen como texto plano. Deduplicación por `deliveryId` en una tabla `ShownServerNotice(deliveryId, shownAt)` del estado del *framework* (purga a los 7 días); después, `POST …/device-feed/ack` con los ids mostrados (también si `POST_NOTIFICATIONS` está denegado: el aviso sigue en el centro de avisos y «Este móvil» lo dice).
- **Tocar**: la concha abre la PWA con `navigate` y una ruta de la lista cerrada de §3.5, ampliada con `approval`, `approvals`, `inbox`, `files`, `account`, `health` y `notification-settings` (y las existentes `job-runs`, `pending-deletions`, `relink`); los parámetros se validan como UUID. Una ruta desconocida abre el inicio.
- Los avisos de backup y de revinculación del propio móvil siguen siendo los locales de §10: el servidor no los entrega a este canal.
- Puente: `getDeviceStatus()` gana `serverNotices: {lastPolledAt?, lastError?}` (aditivo); no hay método nuevo, el canal lo crea la PWA con su Sesión `Pwa` (pwa.md §17.5).
