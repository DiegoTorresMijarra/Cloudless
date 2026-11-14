# Prompt de arranque — Épica E9 Notificaciones

Registro de cómo se especificó la épica E9. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-09` creada desde `origin/master` con la Fase 0, E1–E8 y las resoluciones de preguntas abiertas hasta Q118 (PR #19) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-11) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto, aplicada de forma provisional (Q119–Q126). La sesión se interrumpió una vez por el límite de uso y se retomó sobre la misma rama sin repetir trabajo. Consultó con `ctx7` la documentación del protocolo Web Push (`web-push-libs/web-push`: `TTL`, `Urgency`, `Topic` de 32 caracteres, VAPID) y del *service worker* de Angular (`SwPush`, formato `notification` con `data.onActionClick`, `pushSubscriptionChanges`); no encontró en `ctx7` ninguna biblioteca .NET de Web Push, de ahí Q119. Pasó [ADR-0020](../adr/0020-notificaciones.md) a `Aceptado` (solo su línea de estado), creó [ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md) (precisa ADR-0020: sin Telegram ni UnifiedPush, destinos salientes protegidos con lista permitida) y [ADR-0039](../adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) (`Propuesto`: credencial del *feed* de Android), el documento [notifications.md](../modules/notifications.md), las secciones «Ampliaciones de E9» de Identity, Storage, Ingest, Backup, Approvals, Settings, la PWA y la app Android, y los issues 0312–0345. La implementación la hace el usuario en local con [implementacion-local-e9.md](implementacion-local-e9.md).

En la revisión independiente del PR #20 el usuario decidió (2026-11-14):
- **U1**: reconciliación periódica de los avisos; issue 0346.
- **U2**: «Ocultar nombres» por defecto en los webhooks públicos; resuelve Q126.
- **U3**: *feed* de Android con la Sesión `Device`, que amplía las rutas de U1 de E6. ADR-0039 pasa a `Aceptado` y se resuelve Q120.
- **U4**: la lista permitida excluye los servicios del despliegue.

La sesión aplicó además:
- **B1**: sin reutilizar conexiones.
- **B2**: «solo `https`» y la lista de servicios push, provisionales en ADR-0038.
- **N2–N14**, con la división de 0316 y 0342 en 0347 y 0348.

---

Vamos a especificar **solo la épica E9 «Notificaciones»** de Device Cloud (`C:\Users\diego\Develop\Cloudless`). Es una sesión de especificación: documentación, issues y ADRs nuevos, sin código de negocio. El usuario no está disponible: lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta con su propuesta por defecto (la conservadora). No pidas confirmación; termina el trabajo.

**Rama y Git**
- `git fetch origin master` y crea la rama `epica-09` desde `origin/master` (último commit 32de3c2; E0–E8 y las preguntas hasta Q118 están integrados).
- Push normal; nunca force push ni reset remoto. **No uses `git add -A` ni `git add .`**: añade solo los ficheros que toques (`.claude/worktrees/` está sin seguimiento).
- Commits en Conventional Commits, en inglés, agrupados por tema, con push después de cada uno y terminados con la línea `Co-Authored-By` de atribución.
- Abre el PR hacia `master` con `gh pr create`. El cuerpo va en español con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*, y termina con la línea de atribución de Claude Code.
- Edita solo con la herramienta Edit. Al terminar, comprueba con un script la integridad de la tabla del handoff.
- Para la documentación de bibliotecas (Web Push/VAPID en .NET, Angular service worker y push) usa `npx ctx7@latest`, con un máximo de 3 comandos por duda.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` (fila de E9 y sus dependencias) y la tabla de preguntas del handoff. Siguientes libres: pregunta **Q119**, issue **0312**, ADR **0038**.
2. Requisitos (notificaciones: Web Push, notificación local Android y webhooks, sin correo), arquitectura (módulo Notifications, `INotificationChannel`, modelo `NotificationChannel`) y glosario.
3. ADRs 0002, 0017, 0018, **0020** (Propuesto), 0022, 0025, 0027 (service worker solo para el armazón), 0029 (ajustes de negocio), 0033, 0036 y 0037.
4. Los eventos que ya publican los módulos, con sus documentos:
   - `backup.md`: `BackupRunCompleted`, `BackupRunFailed`, `BackupJobOverdue`, `MassDeletionPendingConfirmation`…
   - `approvals.md` y `mcp.md`: solicitudes, `ApprovalExpired`…
   - `identity.md`: `RelinkRequired`, restablecimiento de contraseña por un admin (Q62)…
   - `storage.md`: cuotas, mantenimiento, disco del almacén…
   - `ingest.md`: staging.
   - `settings.md` y `pwa.md`.
   - `app-android.md` §notificaciones: E7 ya tiene notificaciones locales del propio motor. E9 añade los avisos del servidor.
5. Los issues con «Envío del aviso (E9)» o «E9» en *Fuera de alcance* (búscalos con grep) y los de E7 de notificaciones (0236, 0250). El panel de salud de E5 (0150, 0168).
6. Plantilla de issue, `issues/README.md` y, como estilo, `docs/prompts/epica-08.md` e `implementacion-local-e8.md`.

**Decisiones del usuario para E9** (entrevista del 2026-11-11; se aplican tal cual)

| Tema | Decisión |
|---|---|
| Alcance | Módulo **Notifications** con el puerto `INotificationChannel`. Canales configurables **por usuario y por tipo de evento**: Web Push (VAPID) para la PWA en navegador y escritorio, notificación local en Android (consulta del plugin) y webhooks. Sin correo |
| Eventos | **Catálogo completo**: aprobaciones pendientes y su resultado; Ejecución fallida o con errores; Job atrasado; borrados masivos pendientes; revinculación necesaria; cuota al 80 % y al 100 %; disco del almacén o staging casi lleno (solo superadmin); restablecimiento de contraseña por un admin; fallos de mantenimiento. «Ejecución completada» existe, pero **desactivada por defecto**. Define qué eventos recibe cada rol y cada destinatario: el dueño del Dispositivo, el del Espacio, el aprobador, el superadmin |
| Webhooks | **ntfy** con plantilla predefinida y **JSON genérico firmado con HMAC** (Gotify, Home Assistant…). **Sin Telegram** en el MVP. Configurables por usuario |
| SSRF | Por defecto, solo destinos **`https` públicos**. Las direcciones privadas, locales o de *loopback* (por ejemplo, un ntfy o un Home Assistant de casa) solo se permiten si el **superadmin** las añade a una **lista permitida**, que es un ajuste de negocio. La resolución DNS se valida en cada envío (contra el *DNS rebinding*) y no se siguen redirecciones |
| Android | **Sin UnifiedPush.** El plugin consulta periódicamente con WorkManager (mínimo 15 min) y al abrir la app; quien quiera inmediatez configura el webhook de ntfy. Encaja con lo que ya tiene E7 (canales y credencial del Dispositivo). Decide con qué credencial consulta el plugin los avisos del usuario: la Sesión `Device` no tiene la API REST (E6, U1), así que hace falta un endpoint del protocolo o una decisión, conservadora |
| Contenido | **Mínimo y con enlace**: el tipo de evento y un resumen sin nombres de ficheros ni rutas (por ejemplo, «Backup del portátil fallido: 3 errores»), con un enlace profundo a la PWA. Los avisos de aprobación nunca permiten aprobar desde el propio mensaje (ADR-0020) |
| Fiabilidad | **Cola en BD** que sobrevive a reinicios. **Reintentos con espera creciente** durante unas horas y, tras muchos fallos seguidos, el canal **se desactiva** y se avisa al usuario en la PWA. Cifras como propuesta local |
| Bandeja | **Centro de avisos en la PWA** con contador de no leídas, marcar como leído e historial de 30 días (propuesta local). Es la fuente que consulta la app Android para sus notificaciones locales |
| Superadmin | **Canal del sistema**: el superadmin configura canales para los avisos de sistema (disco lleno, mantenimiento fallido, backups atrasados de cualquier Dispositivo), **sin datos de ficheros ajenos**. Cada usuario solo recibe lo suyo |

**Entregables**
- `docs/modules/notifications.md`: modelo (canales, suscripciones por evento, avisos, entregas, bandeja), suscripción a los eventos de los módulos, plantillas, Web Push (VAPID: claves, rotación y caducidad de suscripciones), webhooks (HMAC, SSRF, reintentos), Android, privacidad, límites, auditoría y tests.
- Ampliaciones de los demás módulos en una sección «E9» si hace falta algún evento nuevo, por ejemplo cuota al 80 % o disco casi lleno.
- Issues en `issues/09-notificaciones/` desde el 0312: tamaño S o M; Gherkin con escenarios de error y de permiso denegado; dependencias solo a números menores y existentes, sin ciclos; escenarios ejecutables.
- ADRs nuevos desde el 0038 si precisas ADR-0020: Telegram fuera, SSRF, lista permitida. ADR-0020 está «Propuesto»: decide si pasa a «Aceptado» o a «Sustituido por», cambiando solo su línea de estado, y justifícalo.
- Este prompt como `docs/prompts/epica-09.md`, con un párrafo de contexto.
- `docs/prompts/implementacion-local-e9.md`, con fases y cierre transitivo calculado por script.
- Preguntas desde la Q119.
- `docs/README.md`, `issues/README.md`, `docs/roadmap.md` y el handoff al día.

**Restricciones**
- No edites ADRs existentes, salvo la línea de estado de 0020.
- No especifiques E10 ni épicas posteriores.
- Nada de código de negocio.
- Usa el vocabulario del glosario y nunca la palabra inglesa del motor S3 para referirte a un Espacio.
- Marca las cifras propias como propuesta local.
- Atiende a la seguridad:
  - **SSRF**: IPv6, IPv4 mapeada en IPv6, `0.0.0.0`, nombres que resuelven a privadas, redirecciones, puertos, *DNS rebinding* entre validar y conectar (conectar a la IP validada);
  - secreto HMAC: generado por el servidor, mostrado una vez, rotación y protección contra la repetición (*timestamp*);
  - fuga de datos en las notificaciones: nombres, rutas, datos de otros usuarios;
  - el superadmin y el admin fuera de `Pwa` (ADR-0025) al configurar canales;
  - suscripciones Web Push de otro usuario y endpoints push falsos (SSRF también hacia el servicio push);
  - DoS: tormenta de eventos, agregación y deduplicación;
  - inyección en las plantillas: nombres que controla el usuario o la IA;
  - enlaces profundos que no deben llevar tokens.

**Verificación con scripts propios**
- Enlaces y anclas.
- Las 7 secciones y el tamaño de cada issue.
- Dependencias.
- Tabla de `issues/README.md`.
- Cierres de fases.
- `docs/adr`.
- Integridad del handoff.
- La palabra prohibida.
- Árbol limpio y subido, con el diff solo en `docs/` e `issues/`.

Al terminar, responde con la URL del PR, el SHA de la cabeza, la lista de issues y ADRs nuevos, las preguntas abiertas nuevas y las decisiones que hayas tomado tú.
