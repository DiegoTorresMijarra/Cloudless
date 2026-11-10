# ADR-0033: App Android con la PWA empaquetada, el motor y la credencial del Dispositivo en el plugin

- Estado: Aceptado; el punto del inicio de sesión lo sustituye [ADR-0034](0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)
- Fecha: 2026-11-10
- Complementa a [ADR-0010](0010-agente-android-capacitor.md) y a [ADR-0008](0008-identidad-puerto-openiddict.md). No los sustituye; solo cambia de ADR-0010 dónde se ofrece el acceso a todos los archivos (ver «Orígenes»)

## Contexto y problema
[ADR-0010](0010-agente-android-capacitor.md) decide la app Android: la PWA Angular empaquetada con Capacitor 8 (target API 36) y un plugin Kotlin propio, `devicecloud-backup`, con el motor de backup completo (SAF con permisos persistentes, MediaStore para la cámara, acceso a todos los archivos como opción, índice SQLite, SHA-256 en streaming, cliente tus, WorkManager, servicio en primer plano `dataSync` y UIDT por evaluar) y la actualización del APK desde el servidor. No dice cómo se vincula el Dispositivo desde la app, dónde vive su credencial respecto a la Sesión `Pwa` del usuario que usa la misma app, qué versión mínima de Android se admite, si la app restaura, cómo se comprueba un APK descargado ni qué avisa la app.

En la entrevista de E7 (2026-11-10) el usuario lo decidió. Al especificar E7 aparecen además dos puntos que ningún documento resolvía y que cambian la superficie de seguridad: desde qué origen se ejecuta la PWA dentro del APK (y por tanto cómo inicia sesión y qué páginas pueden llamar al plugin) y en qué certificados confía la app en el perfil LAN de [ADR-0018](0018-exposicion-red.md). Este ADR registra las decisiones del usuario y deja esos dos puntos como pendientes, con la propuesta conservadora aplicada.

## Opciones consideradas
- **A.** El WebView carga la PWA que sirve el servidor (`server.url` de Capacitor), con la credencial del Dispositivo accesible desde JavaScript.
- **B. PWA empaquetada en el APK, motor y credencial del Dispositivo solo en el plugin**, con un puente que solo acepta llamadas del marco principal de la propia app y confirmaciones nativas para lo sensible.

## Decisión
**Opción B.** Decisiones del usuario (2026-11-10):
- **Versión mínima Android 10 (API 29)**; target API 36.
- **Vinculación automática desde la app**: con la Sesión `Pwa` del usuario, la PWA pide un código de vinculación (`POST /api/devices/link-codes`) y el plugin lo canjea al momento por la credencial del Dispositivo; el usuario solo confirma el nombre. La revinculación ([Q34](../research/04-handoff-especificador.md#preguntas-abiertas), [Q69](../research/04-handoff-especificador.md#preguntas-abiertas)) y `unlink` ([Q101](../research/04-handoff-especificador.md#preguntas-abiertas)) funcionan como en el agente PC.
- **Credencial separada**: la credencial del Dispositivo (refresh token rotatorio de la Sesión `Device`) vive solo en el plugin. La PWA nunca la ve y la Sesión `Device` no da acceso a la PWA; las dos Sesiones conviven en el mismo proceso sin compartir tokens.
- **Secretos**: clave AES en el **Android Keystore** (respaldada por hardware si existe) que cifra la credencial en el almacenamiento privado de la app, **excluida de la copia de seguridad de Android y de la transferencia entre dispositivos**. Sin biometría ni exigir el desbloqueo, porque el backup corre en segundo plano con el móvil bloqueado. Persistencia atómica del refresh rotado, como en E6.
- **Orígenes**: selector de carpetas **SAF** con permisos persistentes; «**cámara y galería**» por **MediaStore** (`READ_MEDIA_IMAGES`/`READ_MEDIA_VIDEO`) como origen especial; **acceso a todos los archivos** (`MANAGE_EXTERNAL_STORAGE`) como **opción avanzada** que el usuario activa en Ajustes. Un árbol SAF revocado o un almacenamiento extraíble desmontado **nunca** propaga borrados.
  - **Esto sí cambia ADR-0010** en un punto: ADR-0010 ofrecía el acceso a todos los archivos «en la configuración inicial»; por decisión del usuario se ofrece **solo como opción avanzada en el formulario de Jobs** de este móvil, nunca en la configuración inicial. El resto de ADR-0010 no cambia.
  - **Ficheros sueltos** (decisión del usuario U3, 2026-11-10, revisión del PR #16; ADR-0010 ya pedía «selección de ficheros sueltos»): un tipo de origen **«Documento SAF»** (`ACTION_OPEN_DOCUMENT` con permiso persistente sobre la URI del documento, cuya raíz es el propio documento) y un fichero suelto como **ruta directa** con el acceso a todos los archivos. Un documento revocado o que no existe nunca produce un borrado sin las comprobaciones de la sonda, el permiso y la carpeta padre ([app-android.md §4.5](../modules/app-android.md#45-identidad-de-la-raíz-y-salvaguardas)).
  - **«Cámara y galería»** (decisión del usuario U2, 2026-11-10): al añadir este origen, la PWA propone `keep` y explica la diferencia con `propagate` («Liberar espacio» de Google Fotos o la papelera de la galería borran del móvil lo que sigue en el servidor); el usuario puede elegir `propagate`.
- **Sin restauración desde la app** en E7: se descarga desde la PWA con la Sesión del usuario.
- **Batería**: la app ofrece, de forma opcional y explicando su efecto, pedir la exención de la optimización de batería; sin ella, el backup funciona con los límites de Doze y el estado lo muestra.
- **Notificaciones locales**: la obligatoria del servicio en primer plano con el progreso, y avisos cuando una Ejecución falla, cuando hay borrados masivos pendientes de confirmar o cuando hay que revincular; canales configurables en Android. Web Push y webhooks siguen siendo de E9.
- **APK**: firmado con la clave de Android del usuario (fuera del repositorio) y **también con minisign**, como los paquetes del PC ([ADR-0031](0031-agente-pc-como-proceso-del-usuario.md)). El servidor publica el APK de la versión compatible en el catálogo de E6. La app avisa y, **antes de lanzar el instalador del sistema**, comprueba que el certificado de firma del APK descargado es el suyo. Requiere el permiso de instalar apps desconocidas. Sin autoactualización silenciosa.
- **Tests**: unitarios de Kotlin (Robolectric y adaptadores con dobles), integración en un **emulador Android en la CI** contra el servidor en contenedor, suites de contrato por puerto de plataforma ([ADR-0017](0017-estrategia-testing.md)) y medidas de batería, Doze y servicios en primer plano en el móvil real del usuario (spike S3) con una lista de comprobación.

Las precisiones de seguridad del agente (motor sin Android, puente limitado al marco principal con confirmaciones nativas, navegación de la concha, la app no verifica minisign) **no forman parte de esta decisión**: son decisiones locales y revisables, y viven en [app-android.md §2, §3 y §11](../modules/app-android.md#3-la-pwa-dentro-del-apk).

**Puntos pendientes** (propuesta conservadora aplicada de forma provisional; si el usuario elige otra opción, se registrará en un ADR nuevo que sustituya a este en lo que cambie):
- **Origen de la PWA en el APK** ([Q106](../research/04-handoff-especificador.md#preguntas-abiertas)): la PWA se empaqueta y se sirve desde el origen local de Capacitor (`https://localhost`) y el servidor admite CORS **solo** para ese origen y solo en las rutas que se autentican con `Authorization` o con un ticket de contenido. El **inicio de sesión** que proponía este punto (navegador del sistema y esquema privado) lo **sustituye [ADR-0034](0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md)** (decisión del usuario U1, 2026-11-10): una Activity propia con un WebView aislado y sin puente.
- **Certificados en el perfil LAN** ([Q107](../research/04-handoff-especificador.md#preguntas-abiertas)): la app confía en las CA del sistema y en las que **instala el usuario** en Android (configuración de seguridad de red), sin texto en claro y sin forma de desactivar la validación.

## Consecuencias
- Positivas:
  - Una credencial de Dispositivo que nunca toca JavaScript: un XSS en la PWA no la puede leer, y lo que sí podría pedir al plugin (vincular, desvincular, cambiar de servidor) exige una confirmación que la web no puede falsificar.
  - El contenido de usuario que se ve en la PWA nunca se carga como marco principal de la app, así que no alcanza el plugin.
  - Una copia del almacenamiento de la app no sirve en otro equipo: la clave del Keystore no sale del móvil.
  - Una actualización falsificada no llega al instalador; si llegara, Android la rechazaría por firma distinta.
- Negativas:
  - La PWA del APK queda ligada a la versión de la app (se actualiza con el APK, no con el servidor) y necesita CORS y un cliente OAuth más en el servidor.
  - Confiar en las CA del usuario amplía la confianza a cualquier CA que el usuario instale en el móvil.
  - Sin biometría, quien desbloquea el móvil y ejecuta código como la app (root) puede usar la credencial: riesgo aceptado, acotado por la API REST cerrada a las Sesiones `Device` ([ADR-0032](0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)).
- Implementación: [app-android.md](../modules/app-android.md), las secciones «Ampliaciones de E7» de [identity.md](../modules/identity.md#14-ampliaciones-de-e7), [backup.md](../modules/backup.md#16-ampliaciones-de-e7), [protocolo-backup.md](../modules/protocolo-backup.md#9-ampliaciones-de-e7) y [pwa.md](../modules/pwa.md#15-ampliaciones-de-e7), e issues 0221–0258 ([07-app-android](../../issues/README.md#e7-app-android-07-app-android)).
