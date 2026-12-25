# Device Cloud — Documentación de definición

Nube autoalojada para dispositivos (Android, Linux, Windows) que corre en un servidor doméstico (portátil NAS) con backup incremental, versionado, árbol de carpetas/dispositivos con permisos, gestión por IA vía MCP y réplica opcional a nubes externas.

> Estado (2026-11-24): **especificación completa de E0 a E11** (documentos técnicos de los módulos, 49 ADR y 448 issues); E12 (ampliación del catálogo MCP, [Q134](research/04-handoff-especificador.md#q134)) se especificará después. La implementación está pendiente (la Fase 0 compila) y los spikes S1 a S5 siguen sin ejecutar (el spike S6, HEIC y miniaturas, sí se ejecutó: [research/06-spike-heic-miniaturas.md](research/06-spike-heic-miniaturas.md)); el estado de cada épica está en la [hoja de ruta](roadmap.md). El material de investigación de `research/` es la entrada original; las fuentes de verdad y su orden están en `CLAUDE.md`.

## Índice

| Documento | Contenido |
|---|---|
| [research/00-contexto-y-requisitos.md](research/00-contexto-y-requisitos.md) | Requisitos originales y respuestas de la entrevista (fuente de verdad funcional) |
| [research/01-glosario.md](research/01-glosario.md) | Conceptos y vocabulario del dominio |
| [research/02-investigacion-tecnologias.md](research/02-investigacion-tecnologias.md) | Comparativas y hallazgos por área, con fuentes |
| [research/03-arquitectura-propuesta.md](research/03-arquitectura-propuesta.md) | Módulos, puertos/adaptadores, modelo de datos, flujos clave |
| [research/04-handoff-especificador.md](research/04-handoff-especificador.md) | Instrucciones para el agente especificador: spikes, preguntas abiertas, épicas sugeridas |
| [research/05-preguntas-resueltas.md](research/05-preguntas-resueltas.md) | Preguntas resueltas del handoff, una por ancla (`#qNN`), con índice de una línea por pregunta |
| [research/06-spike-heic-miniaturas.md](research/06-spike-heic-miniaturas.md) | Spike S6 (issue 0065): decodificación HEIC y biblioteca de imágenes para miniaturas (SkiaSharp y Magick.NET), mediciones y recomendación |
| [adr/](adr/) | Architecture Decision Records en formato MADR |
| [templates/issue.md](templates/issue.md) | Plantilla obligatoria de issue |
| [../tests/Manual/README.md](../tests/Manual/README.md) | Pruebas manuales pendientes, paso a paso, con su servidor de pruebas |
| [setup/cloud-setup.sh](setup/cloud-setup.sh) | Setup script del entorno cloud de Claude Code |
| [prompts/sesion-setup.md](prompts/sesion-setup.md) | Pasos manuales y prompt de la sesión de verificación del entorno |
| [prompts/fase-0.md](prompts/fase-0.md) | Prompt de arranque de la Fase 0 (especificador) |
| [prompts/implementacion-local-e0.md](prompts/implementacion-local-e0.md) | Prompt de la sesión local de implementación de lo pendiente de E0 (0011–0015 y 0099: orden por fases, qué espera a S1 y S4, comandos y definición de hecho) |
| [prompts/epica-01.md](prompts/epica-01.md) | Prompt de arranque de la épica E1 Identidad (registro) |
| [prompts/implementacion-local-e1.md](prompts/implementacion-local-e1.md) | Prompt de la sesión local de implementación de E1 (prerrequisitos por fases calculados por script, qué espera a S1 y S2, comandos y definición de hecho) |
| [prompts/epica-02.md](prompts/epica-02.md) | Prompt de arranque de la épica E2 Almacenamiento (registro) |
| [prompts/implementacion-local-e2.md](prompts/implementacion-local-e2.md) | Prompt de la sesión local de implementación de E2 (prerrequisitos por fases calculados por script, qué espera a S1, comandos y definición de hecho) |
| [prompts/epica-03.md](prompts/epica-03.md) | Prompt de arranque de la épica E3 Autorización (registro) |
| [prompts/implementacion-local-e3.md](prompts/implementacion-local-e3.md) | Prompt de la sesión local de implementación de E3 (prerrequisitos, orden por fases, comandos y definición de hecho) |
| [prompts/epica-04.md](prompts/epica-04.md) | Prompt de arranque de la épica E4 Ingesta y protocolo de backup (registro) |
| [prompts/implementacion-local-e4.md](prompts/implementacion-local-e4.md) | Prompt de la sesión local de implementación de E4 (prerrequisitos por fases calculados por script, comandos y definición de hecho) |
| [prompts/orquestador-local-e4.md](prompts/orquestador-local-e4.md) | Prompt de la sesión local que orquesta la especificación de E4: resuelve primero las preguntas abiertas, entrevista, lanza al especificador, revisión y merge |
| [roadmap.md](roadmap.md) | Hoja de ruta: épicas E0–E11, dependencias, spikes que las bloquean y estado |
| [modules/identity.md](modules/identity.md) | Documento técnico del módulo Identity (E1) |
| [modules/storage.md](modules/storage.md) | Documento técnico del módulo Storage (E2) |
| [modules/authorization.md](modules/authorization.md) | Documento técnico del módulo Authorization (E3), con la ampliación del módulo Audit |
| [modules/backup.md](modules/backup.md) | Documento técnico del módulo Backup (E4): Jobs, Ejecuciones, plan con reserva de cuota y borrados |
| [modules/ingest.md](modules/ingest.md) | Documento técnico del módulo Ingest (E4): subidas tus, staging, verificación del hash y alta de Versiones |
| [modules/protocolo-backup.md](modules/protocolo-backup.md) | Protocolo de backup entre agente y servidor, versión 1 (E4; lo consumen E6 y E7) |
| [prompts/epica-05.md](prompts/epica-05.md) | Prompt de arranque de la épica E5 PWA (registro) |
| [prompts/implementacion-local-e5.md](prompts/implementacion-local-e5.md) | Prompt de la sesión local de implementación de E5 (prerrequisitos por fases calculados por script, comandos y definición de hecho) |
| [modules/pwa.md](modules/pwa.md) | Documento técnico de la PWA (E5): arquitectura del frontal, rutas por rol, estado, errores, subida, vista previa segura, accesibilidad y pruebas |
| [modules/settings.md](modules/settings.md) | Documento técnico del módulo Settings (E5): ajustes de negocio en la base de datos, siembra desde el entorno y edición por el superadmin |
| [prompts/epica-06.md](prompts/epica-06.md) | Prompt de arranque de la épica E6 Agente PC (registro) |
| [prompts/implementacion-local-e6.md](prompts/implementacion-local-e6.md) | Prompt de la sesión local de implementación de E6 (prerrequisitos por fases calculados por script, comandos y definición de hecho) |
| [modules/agente-pc.md](modules/agente-pc.md) | Documento técnico del agente PC (E6): proceso del usuario, puertos de plataforma, motor de backup, índice local, salvaguardas de borrados, CLI, restauración, actualización, recuperación tras fallos y seguridad |
| [modules/cliente-dotnet.md](modules/cliente-dotnet.md) | Documento técnico de `DeviceCloud.Client` (E6): cliente .NET reutilizable del protocolo de backup, de la credencial del Dispositivo, de la restauración y de tus |
| [prompts/epica-07.md](prompts/epica-07.md) | Prompt de arranque de la épica E7 App Android (registro) |
| [prompts/implementacion-local-e7.md](prompts/implementacion-local-e7.md) | Prompt de la sesión local de implementación de E7 (prerrequisitos por fases calculados por script, qué espera a S3, comandos y definición de hecho) |
| [prompts/epica-08.md](prompts/epica-08.md) | Prompt de arranque de la épica E8 MCP (registro) |
| [prompts/implementacion-local-e8.md](prompts/implementacion-local-e8.md) | Prompt de la sesión local de implementación de E8 (prerrequisitos por fases calculados por script, qué espera a S2, comandos y definición de hecho; actualizado con las resoluciones de Q108–Q118) |
| [modules/mcp.md](modules/mcp.md) | Documento técnico del adaptador MCP (E8): Streamable HTTP sin estado, credenciales y audiencia, concesión de alcance, catálogo de tools con anotaciones, confirmación MRTR o aprobación, contenido, datos no confiables, límites, auditoría, seguridad y tests de contrato MCP |
| [modules/approvals.md](modules/approvals.md) | Documento técnico del módulo Approvals (E8): solicitudes de aprobación, estados, caducidad, ejecución con el principal del dueño, concurrencia, tokens de confirmación y bandeja |
| [modules/app-android.md](modules/app-android.md) | Documento técnico de la app Android (E7): PWA empaquetada con Capacitor, plugin `devicecloud-backup` y motor, orígenes SAF, MediaStore y acceso a todos los archivos con salvaguardas, segundo plano con WorkManager, `dataSync` y UIDT, credencial en el Keystore, puente, notificaciones, actualización del APK, recuperación, seguridad y tests |
| [prompts/epica-09.md](prompts/epica-09.md) | Prompt de arranque de la épica E9 Notificaciones (registro) |
| [prompts/implementacion-local-e9.md](prompts/implementacion-local-e9.md) | Prompt de la sesión local de implementación de E9 (prerrequisitos por fases calculados por script, comandos y definición de hecho) |
| [prompts/epica-10.md](prompts/epica-10.md) | Prompt de arranque de la épica E10 Export a disco externo (registro) |
| [prompts/implementacion-local-e10.md](prompts/implementacion-local-e10.md) | Prompt de la sesión local de implementación de E10 (prerrequisitos por fases calculados por script, qué espera a S4, comandos y definición de hecho) |
| [modules/replication.md](modules/replication.md) | Documento técnico del módulo Replication (E10): Destinos de export en el servidor y en los PCs, perfiles, puerto de Destinos, formato del disco v1 con marcador y manifiesto, nombres codificados, inventario en una instantánea, copia incremental, papelera del disco, volcado sin secretos, verificación, reconstrucción del servidor, protocolo del agente, MCP y aprobaciones, avisos, panel de salud, riesgos y tests. La réplica a S3 de E11 está en [modules/replication-s3.md](modules/replication-s3.md) (§18 solo enlaza allí). |
| [modules/replication-s3.md](modules/replication-s3.md) | Documento técnico de la ampliación de E11 del módulo Replication (antes §18 de `replication.md`): réplica cifrada a S3 con clave maestra y kit, vínculos con pauta, formato remoto v1, estado de réplica en el servidor, papelera remota y Object Lock, retención en el GC, reconciliación y relevo, restauración y reconstrucción desde la réplica, destinos salientes, perfiles de proveedores, riesgos y tests |
| [prompts/epica-11.md](prompts/epica-11.md) | Prompt de arranque de la épica E11 Réplica (registro) |
| [prompts/implementacion-local-e11.md](prompts/implementacion-local-e11.md) | Prompt de la sesión local de implementación de E11 (prerrequisitos por fases calculados por script, qué espera a S1, comandos y definición de hecho) |
| [coherencia/2026-11-24-proyecto.md](coherencia/2026-11-24-proyecto.md) | Auditoría de coherencia del proyecto completo (`/coherence`): estado del arte, hallazgos verificados, decisiones del usuario D1–D10 y plan de acción en 4 PRs (ejecutado) |
| [modules/notifications.md](modules/notifications.md) | Documento técnico del módulo Notifications (E9): catálogo de tipos y destinatarios, avisos con plantillas mínimas y enlace, centro de avisos, canales y preferencias, cola de entregas con reintentos y desactivación, Web Push con VAPID, webhooks ntfy y JSON firmado con HMAC, destinos salientes contra el SSRF con lista permitida, canal Android con la Sesión del Dispositivo, privacidad, auditoría y tests |

## Estructura del repositorio (tras la Fase 0)

| Ruta | Contenido |
|---|---|
| `DeviceCloud.slnx` | Solución .NET 10 (CPM en `Directory.Packages.props`, `TreatWarningsAsErrors`) |
| `src/Server/` | `DeviceCloud.Host`, `Modules/<Modulo>/` (Domain, Application, Infrastructure, Contracts) para los 11 módulos, `Adapters/` (6 adaptadores vacíos) e `Inbound/` (Api, Upload, Mcp, Jobs) |
| `src/Shared/` | `DeviceCloud.Contracts` y `DeviceCloud.Client` |
| `src/Agents/DeviceCloud.Agent.Pc` | Worker Service sin lógica (Windows y Linux) |
| `src/Web/devicecloud-pwa` | PWA Angular vacía con service worker (sin Capacitor) |
| `tests/` | `Architecture.Tests` (ArchUnitNET), `Unit`, `Integration` (Testcontainers); `Contracts` (suites de contrato; IBlobStore desde S1) y `E2E` (Playwright) |
| `deploy/` | `docker-compose.yml` (PostgreSQL + perfiles `seaweedfs` y `rustfs`), `.env.example` y [README](../deploy/README.md) de uso |
| `spikes/` | Material de preparación de S3 (Android) y S4 (disco USB en Docker) |
| `issues/` | Backlog: [spikes S1-S5, E0, E1, E2, E3, E4, E5, E6, E7, E8, E9, E10 y E11](../issues/README.md) |
| `.github/workflows/ci.yml` | CI: build, unitarios y arquitectura, integración (socket o DinD), frontend |

## Orden de trabajo
1. Pasos manuales y **sesión de setup** → PR `chore/environment-check`.
2. **Fase 0** con el agente `especificador` → PR `phase-0/skeleton` (esqueleto, CI, issues de spikes y E0).
3. Spikes S1–S5 (S3 y S4 se ejecutan en local).
4. Una sesión por épica, en el orden del handoff, cada una con su PR. Estado y dependencias en la [hoja de ruta](roadmap.md).

## ADRs

| # | Título | Estado |
|---|---|---|
| [0001](adr/0001-registrar-decisiones-madr.md) | Registrar decisiones con MADR | Aceptado |
| [0002](adr/0002-monolito-modular-hexagonal.md) | Monolito modular con arquitectura hexagonal | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0003](adr/0003-stack-tecnologico.md) | Stack: .NET 10 + Angular PWA + Capacitor + Worker Service | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0004](adr/0004-versionado-en-dominio-cas.md) | Versionado en el dominio sobre almacenamiento direccionado por contenido | Aceptado |
| [0005](adr/0005-motor-s3-puerto-blobstore.md) | Motor S3 detrás de un puerto; SeaweedFS vs RustFS por spike | Propuesto (pendiente spike) |
| [0006](adr/0006-persistencia-metadatos-postgresql.md) | Metadatos en PostgreSQL con EF Core | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0007](adr/0007-modelo-autorizacion-arbol-acl.md) | Autorización: árbol de nodos con ACL heredable | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0008](adr/0008-identidad-puerto-openiddict.md) | Identidad detrás de puerto; OpenIddict embebido; tokens con scopes | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia; complementado por [ADR-0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md): anillo de Data Protection cifrado en reposo) |
| [0009](adr/0009-servidor-mcp.md) | Servidor MCP Streamable HTTP con confirmación humana | Aceptado (complementado por [ADR-0024](adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md), [ADR-0035](adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md) y [ADR-0036](adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md); lo dependiente de S2, provisional, y cualquier desmentido de S2 irá en un ADR nuevo, sin editar este) |
| [0010](adr/0010-agente-android-capacitor.md) | Agente Android: Capacitor + plugin Kotlin (WorkManager, SAF) | Aceptado (precisado por [ADR-0033](adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md)) |
| [0011](adr/0011-agente-pc-worker-service.md) | Agente PC: .NET Worker Service | Sustituido por [ADR-0031](adr/0031-agente-pc-como-proceso-del-usuario.md) |
| [0012](adr/0012-protocolo-subida-tus.md) | Subidas resumibles con tus | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia; complementado por [ADR-0047](adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md)) |
| [0013](adr/0013-motor-backup-incremental.md) | Motor de backup incremental a nivel de archivo | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0014](adr/0014-cifrado.md) | Cifrado en reposo + réplica cifrada; E2E futuro | Sustituido parcialmente por [ADR-0043](adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (E11: el cifrado de la réplica pasa a ser obligatorio; el resto sigue vigente); concretado por [ADR-0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) en el cifrado en reposo del anillo de Data Protection (LUKS sigue recomendado) |
| [0015](adr/0015-replica-nube-externa.md) | Réplica a nube externa tras puerto (S3 desarrollado, fuera de MVP) | Sustituido parcialmente por [ADR-0043](adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado obligatorio) y [ADR-0044](adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (retención acotada en el GC); el resto sigue vigente, complementado por [ADR-0040](adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md), que concreta la firma del puerto, y por [ADR-0045](adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) |
| [0016](adr/0016-import-export-nubes.md) | Import/export: Takeout, Apple, Drive, OneDrive | Propuesto |
| [0017](adr/0017-estrategia-testing.md) | Estrategia de testing por capas y adaptadores | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0018](adr/0018-exposicion-red.md) | Exposición de red configurable (LAN / VPN / proxy) | Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia) |
| [0019](adr/0019-export-disco-externo.md) | Export a disco externo (PC o servidor) para recuperación ante desastre | Aceptado (E10, 2026-11-23; complementado por [ADR-0040](adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md), [ADR-0041](adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md) y [ADR-0042](adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md)) |
| [0020](adr/0020-notificaciones.md) | Notificaciones: Web Push, notificación local Android y webhooks | Aceptado (precisado por [ADR-0038](adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), que lo sustituye solo en Telegram y UnifiedPush, y por [ADR-0039](adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)) |
| [0021](adr/0021-politica-de-versionado-por-espacio-con-override.md) | Política de versionado por Espacio con override por carpeta (complementa a ADR-0004) | Aceptado |
| [0022](adr/0022-once-modulos-con-notifications-y-settings.md) | Once módulos, con Notifications y Settings (complementa a ADR-0002) | Aceptado |
| [0023](adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) | Precisiones de E3 al modelo de autorización (complementa a ADR-0007) | Aceptado |
| [0024](adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) | Tools MCP sensibles solo con aprobación humana (complementa a ADR-0009) | Aceptado |
| [0025](adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md) | Control total del superadmin solo en Sesiones `Pwa` (precisa ADR-0007 y ADR-0023) | Aceptado |
| [0026](adr/0026-link-solo-con-prueba-de-posesion.md) | `link` solo con prueba de posesión (complementa a ADR-0004 y ADR-0013) | Aceptado |
| [0027](adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md) | Frontal de la PWA con Tailwind CSS y Angular CDK, i18n preparado y *service worker* solo para el armazón (complementa a ADR-0003) | Aceptado |
| [0028](adr/0028-subida-interactiva-desde-la-pwa-por-tus.md) | Subida interactiva desde la PWA por tus a través de Ingest (complementa a ADR-0012) | Aceptado |
| [0029](adr/0029-ajustes-de-negocio-en-base-de-datos.md) | Ajustes de negocio en base de datos, editables desde la PWA (complementa a ADR-0022) | Aceptado |
| [0030](adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md) | Cliente tus de la PWA con `tus-js-client` detrás de `TusUploader` (complementa a ADR-0027 y ADR-0028) | Aceptado |
| [0031](adr/0031-agente-pc-como-proceso-del-usuario.md) | Agente PC como proceso del usuario, con CLI e instaladores por usuario (sustituye a ADR-0011) | Aceptado |
| [0032](adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) | Restauración desde el agente limitada a los `DeviceRoot` del propio Dispositivo (complementa a ADR-0013 y ADR-0031) | Aceptado (su afirmación de que la Sesión `Device` solo usa el protocolo y la restauración la amplían [ADR-0039](adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md), con el *feed* de avisos en Android, y [ADR-0041](adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md), con el export en el PC; nota de la auditoría de coherencia del 2026-11-24, sin editar el ADR) |
| [0033](adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) | App Android con la PWA empaquetada, el motor y la credencial del Dispositivo en el plugin (complementa a ADR-0010 y ADR-0008) | Aceptado; el inicio de sesión lo sustituye [ADR-0034](adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md) (los puntos pendientes Q106 y Q107 se resolvieron en el PR #17 sin cambios) |
| [0034](adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md) | Inicio de sesión de la app Android en una Activity propia con un WebView aislado y sin puente (sustituye a ADR-0033 solo en ese punto) | Aceptado |
| [0035](adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md) | Concesión de alcance por usuario y cliente OAuth, con audiencia del recurso MCP (complementa a ADR-0008 y ADR-0009; Q25) | Aceptado |
| [0036](adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) | Aprobaciones fuera de banda ejecutadas con el principal del dueño en su Sesión `Pwa` (complementa a ADR-0009 y ADR-0024; Q26). Lo que marcaba como provisional (Q109, Q113) lo resolvió el usuario en el PR #19, sin editarlo | Aceptado (complementado por [ADR-0037](adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)) |
| [0037](adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) | Reautenticación con contraseña para aprobar operaciones sensibles (complementa a ADR-0036 y ADR-0008; Q117) | Aceptado |
| [0038](adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md) | Canales de avisos, webhooks sin Telegram y destinos salientes protegidos con lista permitida (precisa ADR-0020 y lo sustituye solo en Telegram y UnifiedPush; complementa a ADR-0027 y ADR-0029) | Aceptado (Q121 y Q122, que dejaban provisionales «solo `https`» y la lista cerrada de servicios push, se resolvieron en el PR #21 sin cambios) |
| [0039](adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) | Avisos del servidor en Android con la Sesión del Dispositivo, limitados a su canal (complementa a ADR-0020, ADR-0033 y ADR-0038; amplía las rutas de U1 de E6) | Aceptado (U3, 2026-11-14; resuelve Q120) |
| [0040](adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md) | Puerto mínimo de Destinos de export y réplica, con sesión por Ejecución (complementa a ADR-0015; Q29) | Aceptado |
| [0041](adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md) | Export en el PC ejecutado por el agente con la Sesión del Dispositivo (complementa a ADR-0019, ADR-0031 y ADR-0032; amplía las rutas de U1 de E6) | Aceptado (decisión del usuario del 2026-11-23; mecanismo propuesto por el agente) |
| [0042](adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) | Volcado de la base de datos sin secretos y reconstrucción del servidor desde un export (complementa a ADR-0019, ADR-0008 y ADR-0037; Q28) | Aceptado (también excluye los hashes de contraseña: decisión del usuario U1 en la revisión del PR #22, resuelve Q127; complementado por [ADR-0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md): el certificado del anillo nunca se exporta y su pérdida reutiliza el catálogo y los pasos de reinicio; complementado por [ADR-0048](adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md): columnas permitidas por módulo, y por [ADR-0049](adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md): readopción de discos tras `--new-instance-id`) |
| [0043](adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) | Cifrado de la réplica y custodia de la clave maestra del Destino: AES-256-GCM por trozos, nombres HMAC, kit entregado una vez y reautenticación `replica_key` (sustituye parcialmente a ADR-0014 y ADR-0015 en el cifrado opcional; complementa a ADR-0037 y ADR-0042) | Aceptado (decisiones del usuario del 2026-11-23, entrevista de E11 y revisión del PR #23; formato y custodia propuestos por el agente). El riesgo del robo de la base de datos de su punto 5 (Q133) lo corrige [ADR-0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) |
| [0044](adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) | Réplica S3 con estado en el servidor, papelera remota y retención acotada en el GC (sustituye parcialmente a ADR-0015 en la retención sin límite; complementa a ADR-0040, ADR-0038 y ADR-0004; aplica Q45) | Aceptado (decisiones del usuario del 2026-11-23, con U1, U2 y Q130 de la revisión del PR #23; mecanismo propuesto por el agente; complementado por [ADR-0049](adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md): tope de 90 días sobre la retención total con `COMPLIANCE`) |
| [0045](adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) | Restauración desde la réplica: reconstrucción completa, Nodos sueltos, solo lectura y relevo entre servidores (complementa a ADR-0042, ADR-0043 y ADR-0044) | Aceptado (decisiones del usuario del 2026-11-23, con U3 y U5 de la revisión del PR #23; mecanismo propuesto por el agente) |
| [0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) | Anillo de Data Protection cifrado en reposo con un certificado de la instalación, montado como secreto fuera del volumen de PostgreSQL (complementa a ADR-0008 y ADR-0042, concreta ADR-0014 y corrige el riesgo residual que ADR-0043 dejaba provisional; Q133) | Aceptado (decisión del usuario del 2026-11-23, Q133; paso de instalación, comprobaciones de arranque, caducidad, rotación y comando de regeneración propuestos por el agente) |
| [0047](adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md) | Flujo de subida de E4 con pasos idempotentes, `replan` y el metadato `uploadId` (complementa a ADR-0012) | Aceptado (decisión del usuario D1 del 2026-11-24, auditoría de coherencia; registra lo especificado en E4) |
| [0048](adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md) | Columnas permitidas por módulo en el catálogo de secretos del volcado (complementa a ADR-0042 y corrige su afirmación de que varios módulos no tienen columnas con nombre de secreto) | Aceptado (decisión del usuario D3 del 2026-11-24, auditoría de coherencia; criterios y clasificación propuestos por el agente) |
| [0049](adr/0049-tope-de-retencion-total-con-compliance-y-readopcion-de-discos-tras-una-instancia-nueva.md) | Tope de retención total con `COMPLIANCE` y readopción de discos tras una instancia nueva (complementa a ADR-0044 y ADR-0042) | Aceptado (decisiones del usuario D4 y D5 del 2026-11-24, auditoría de coherencia; fórmula y condiciones de detalle propuestas por el agente) |

### Notas sobre ADR aceptados (auditoría de coherencia, 2026-11-24)

Los ADR aceptados no se editan. Estas notas recogen lo que quedó desfasado en su texto; el estado vigente está en las preguntas resueltas del [handoff](research/04-handoff-especificador.md).

| ADR | Qué dice su texto | Estado vigente |
|---|---|---|
| [0008](adr/0008-identidad-puerto-openiddict.md) | Su texto no recoge el cifrado del anillo de Data Protection | Complementado por [ADR-0046](adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md) (anillo cifrado con un certificado de la instalación, Q133); el ADR no se edita |
| [0011](adr/0011-agente-pc-worker-service.md) | Agente PC como Worker Service | Sustituido por [ADR-0031](adr/0031-agente-pc-como-proceso-del-usuario.md). Los issues que lo citan llevan también ADR-0031 |
| [0017](adr/0017-estrategia-testing.md) | «FsCheck/CsCheck» en los tests de propiedades | El usuario aprobó **CsCheck** el 2026-11-23; los issues, módulos y prompts usan solo CsCheck |
| [0030](adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md) | El cliente propio fue la propuesta provisional | Resuelta con `tus-js-client` (Q85) |
| [0033](adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) | Q105–Q107 como puntos pendientes y provisionales | Resueltas el 2026-11-10 (PR #17) sin cambios |
| [0034](adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md) | Cita la propuesta provisional de Q106 como opción descartada | Q106 resuelta (2026-11-10); el inicio de sesión lo fija este ADR |
| [0036](adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) | Q109 y Q113 como provisionales | Resueltas el 2026-11-11 (PR #19) |
| [0038](adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md) | «Solo `https`» y la lista cerrada de servicios push provisionales | Q121 y Q122 resueltas el 2026-11-15 (PR #21) sin cambios |
| [0039](adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) | Propuesta del agente | Aceptado (U3, 2026-11-14) |

Las cifras de 14 y 30 días de la réplica, el 1 % con mínimo 100 del export y los objetivos p95 de Q56 son **decisión del usuario** (D9); las demás cifras de los módulos se etiquetan «propuesta local» salvo que una pregunta resuelta diga otra cosa.
