# Prompt de arranque — Épica E7 App Android

Registro de cómo se especificó la épica E7. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-07` creada desde `origin/master` con la Fase 0, E1–E6 y las resoluciones de preguntas abiertas hasta Q104 (PR #15) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-10) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto, aplicada de forma provisional (Q105–Q107). El spike S3 sigue pendiente, así que todo lo que depende de medidas en un móvil real se especificó con cifras provisionales marcadas «propuesta local, a revisar con S3» y los issues que necesitan la medición dependen de 0006. La sesión pasó [ADR-0010](../adr/0010-agente-android-capacitor.md) a `Aceptado` (solo su línea de estado) y creó [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) (PWA empaquetada, motor y credencial del Dispositivo en el plugin), el documento [app-android.md](../modules/app-android.md), la sección 9 del [protocolo](../modules/protocolo-backup.md#9-ampliaciones-de-e7), las secciones «Ampliaciones de E7» de Identity, Backup y la PWA y los issues 0221–0257. La implementación la hace el usuario en local con [implementacion-local-e7.md](implementacion-local-e7.md).

---

Vamos a especificar **solo la épica E7 «App Android»** de Device Cloud (`C:\Users\diego\Develop\Cloudless`). Es una sesión de especificación: documentación, issues y ADRs nuevos, sin código de negocio. El usuario no está disponible durante tu trabajo. Lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta, con su propuesta por defecto (la conservadora). No pidas confirmación; termina el trabajo.

**Rama y Git**
- `git fetch origin master` y crea la rama `epica-07` desde `origin/master` (último commit 33c6a13; E0–E6 y las preguntas hasta Q104 están integrados).
- Push normal; nunca force push ni reset remoto. **No uses `git add -A` ni `git add .`**: añade solo los ficheros que hayas tocado, porque `.claude/worktrees/` está sin seguimiento.
- Commits en Conventional Commits, en inglés, agrupados por tema, con push tras cada uno y terminados con la línea `Co-Authored-By` de atribución.
- Abre el PR hacia `master` con `gh pr create`. Cuerpo en español con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*, terminado con la línea de atribución de Claude Code.
- Edita solo con la herramienta Edit, no con regex de shell. Después de tocar la tabla del handoff, comprueba con un script que sigue contigua, sin duplicados y con el H1 intacto.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` (fila de E7 y su dependencia de **S3**) y la tabla de preguntas del handoff. Siguientes libres: pregunta **Q105**, issue **0221**, ADR **0033**.
2. Requisitos, arquitectura (§2 y §5.1) y glosario.
3. ADRs 0002, 0003, 0008, **0010** (Propuesto), 0012, 0013, 0017, 0018, 0026, 0027, 0028, 0030, **0031** y **0032**.
4. Como modelo directo:
   - `docs/modules/agente-pc.md` y `cliente-dotnet.md`: la mayoría de las salvaguardas de E6 (identidad de la raíz, borrados solo con escaneo completo, exclusión de su estado, reconciliación cada 7 días, credencial, gracia del refresh, `unlink`, lista de reintentos, límite de subida) se aplican también al motor Kotlin. Reutilízalas y cita E6, no las reinventes.
   - `protocolo-backup.md` (con §8, E6), `backup.md`, `ingest.md`, `identity.md` §6.5, §6.6 y §13, `pwa.md`, y `authorization.md` §15 (Sesión `Device` sin la API REST de Nodos).
5. Los spikes 0005 y 0006 (S3, pendientes; los ejecuta el usuario en su móvil). Los issues de E6 0179–0220 como estilo y por el lado servidor que ya existe: catálogo de paquetes (0181), versión del agente (0180), límite de subida (0179) y `unlink` (0182). Los issues de E5 de Jobs (0148, 0169–0171) y de la PWA base (0152, 0153).
6. Plantilla de issue, `issues/README.md` y, como estilo, `docs/prompts/epica-06.md` e `implementacion-local-e6.md`.

**Decisiones del usuario para E7** (entrevista del 2026-11-10; se aplican tal cual)

| Tema | Decisión |
|---|---|
| S3 | **Especificar ya con cifras provisionales.** Todo lo que dependa de medidas reales va marcado «propuesta local, a revisar con S3»: estrategia de servicio en primer plano `dataSync` frente a UIDT, tamaño de trozo, reanudación, comportamiento en Doze, lotes y duración. Los issues que lo necesiten dependen de **0006**. Explica en `implementacion-local-e7.md` qué fases esperan a S3 |
| Alcance | La PWA Angular empaquetada con **Capacitor 8**, con target API 36, y el plugin Kotlin propio `devicecloud-backup`, que contiene el motor completo: índice SQLite, SHA-256 en streaming, cliente tus con reanudación, WorkManager con las restricciones «solo Wi-Fi» y «solo cargando» de la pauta, y el protocolo de E4. Angular solo configura y muestra el estado a través del puente; el motor funciona con la app cerrada (ADR-0010) |
| Orígenes | Como ADR-0010: selector de carpetas **SAF** con permisos persistentes; **«cámara y galería» vía MediaStore** como origen especial (`READ_MEDIA_IMAGES/VIDEO`); y **acceso a todos los archivos** (`MANAGE_EXTERNAL_STORAGE`) como opción avanzada que el usuario activa en Ajustes. En el Android, este selector cubre el pendiente de Q104. Define cómo se representan estos orígenes en `clientPath` (formato Android de E5, 0148) y la identidad de raíz y de fichero (análogos de B1 de E6: un árbol SAF revocado o un almacenamiento extraíble desmontado **nunca** propaga borrados) |
| Vinculación | **Automática desde la app.** Con la Sesión `Pwa` del usuario, la app pide un código de vinculación y el plugin lo canjea al momento; el usuario solo confirma el nombre del Dispositivo. La credencial del Dispositivo vive en el plugin, separada de la Sesión de la PWA: la PWA nunca ve la credencial del Dispositivo, y la Sesión `Device` no da acceso a la PWA. Revinculación (Q34/Q69) y `unlink` como en E6 |
| Restaurar | **No hay restauración desde la app en E7.** Se descarga desde la PWA con la Sesión del usuario |
| Versión mínima | **Android 10 (API 29)**; target API 36 |
| Secretos | Clave AES en el **Android Keystore** (en hardware si existe), que cifra la credencial en el almacenamiento privado de la app, excluida de la copia de seguridad de Android y de la transferencia entre dispositivos. Sin biometría, porque debe funcionar en segundo plano con el móvil bloqueado. Persistencia atómica del refresh rotado, como en E6 |
| Batería | La app **ofrece de forma opcional** pedir la exención de la optimización de batería, explicando su efecto. Si no se concede, el backup funciona con los límites de Doze y el estado lo muestra |
| Tests | Tests unitarios de Kotlin (Robolectric, adaptadores con dobles) y de integración en un **emulador Android en CI** contra el servidor en contenedor. Las medidas de batería, Doze y límites de servicios en primer plano se hacen en el móvil real del usuario (S3), con una lista de comprobación. Suites de contrato para los puertos de plataforma (ADR-0017) |
| APK y actualización | El APK se firma con la clave de Android del usuario, guardada fuera del repo, y **también con minisign**, como los paquetes del PC. El servidor publica el APK de la versión compatible (catálogo de E6, 0181). La app avisa y, **antes de lanzar el instalador del sistema**, comprueba que el certificado de firma del APK descargado coincide con el suyo. Requiere el permiso de instalar apps desconocidas. Sin autoactualización silenciosa |
| Notificaciones | La notificación obligatoria del servicio en primer plano, con el progreso, y **notificaciones locales** cuando una Ejecución falla, cuando hay borrados masivos pendientes de confirmar o cuando hay que revincular. Canales configurables en Android. El resto de avisos (Web Push, webhooks) son de E9 |

**Entregables**
- `docs/modules/app-android.md`: arquitectura de la app, el plugin y sus puertos de plataforma (SAF, MediaStore, Keystore, WorkManager, servicio en primer plano o UIDT, red y energía, instalador), motor, puente Capacitor, ciclo de vida, recuperación tras fallos, actualización, seguridad y tests.
- Ampliaciones del servidor, si hace falta alguna, en una sección «E7» del documento de su módulo.
- Issues en `issues/07-app-android/` desde el 0221:
  - tamaño S o M;
  - Gherkin con escenarios de error y de permiso denegado;
  - dependencias solo a números menores y existentes, sin ciclos;
  - escenarios ejecutables.
- ADRs nuevos desde el 0033 si cambias o precisas ADR-0010. ADR-0010 está «Propuesto»: si pasa a «Aceptado» o a «Sustituido por», cambia solo su línea de estado y justifícalo.
- Este prompt guardado como `docs/prompts/epica-07.md`, con un párrafo de contexto.
- `docs/prompts/implementacion-local-e7.md`, con fases y cierre transitivo calculado por script.
- Preguntas abiertas desde la Q105.
- `docs/README.md`, `issues/README.md`, `docs/roadmap.md` y el handoff al día.

**Restricciones**
- No edites ADRs existentes salvo la línea de estado de 0010.
- No especifiques E8 ni épicas posteriores.
- Sin código de negocio.
- Usa el vocabulario del glosario y nunca la palabra inglesa del motor S3 para referirte a un Espacio.
- Marca las cifras propias como «propuesta local».
- Atiende a la pérdida de datos y la seguridad:
  - permisos SAF revocados, tarjeta SD extraída o MediaStore que reindexa, que nunca propagan borrados;
  - el proceso que Android mata a mitad de la rotación del refresh o de una subida;
  - Doze y la cancelación de WorkManager;
  - el límite de 6 h/24 h de `dataSync` y `onTimeout`;
  - dos workers a la vez;
  - el WebView y su origen (CSP de la PWA y puente de Capacitor expuesto a contenido de usuario: que un fichero visto en la PWA no pueda invocar el plugin);
  - la credencial del Dispositivo y la Sesión `Pwa` dentro del mismo proceso;
  - un APK falsificado;
  - `allowBackup` y la extracción por `adb`;
  - un móvil con varios perfiles de usuario;
  - DoS al servidor (`Retry-After` y límites de E4).

**Verificación con scripts propios**
- Enlaces y anclas.
- Las 7 secciones y el tamaño de cada issue nuevo.
- Dependencias sin ciclos.
- Tabla de `issues/README.md`.
- Cierres de fases.
- `docs/adr` solo con lo permitido.
- Integridad del handoff.
- Ninguna línea añadida con la palabra prohibida.
- Árbol limpio y subido, con el diff solo en `docs/` e `issues/`.

Al terminar, responde con la URL del PR, el SHA de la cabeza, la lista de issues y ADRs nuevos, las preguntas abiertas nuevas y las decisiones que hayas tomado tú.
