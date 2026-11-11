# Prompt de arranque — Épica E8 MCP

Registro de cómo se especificó la épica E8. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-08` creada desde `origin/master` con la Fase 0, E1–E7 y las resoluciones de preguntas abiertas hasta Q107 (PR #17) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-11), incluidas las que dejaban pendientes **Q25** (formato del alcance de los clientes OAuth de IA) y **Q26** (con qué principal se ejecuta una acción aprobada), y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto, aplicada de forma provisional (Q108–Q117). El spike S2 sigue pendiente, así que lo que depende de él (registro de clientes, soporte real de MRTR, versión del SDK y extensión Tasks) se especificó como provisional, marcado «a revisar con S2», y los issues afectados dependen de 0003 o 0004. La sesión consultó la documentación del SDK de C# de MCP, de la especificación MCP 2026-07-28 y de OpenIddict con `ctx7`; pasó [ADR-0009](../adr/0009-servidor-mcp.md) a `Aceptado` (solo su línea de estado) y creó [ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md) (concesión de alcance por cliente OAuth y audiencia del recurso MCP) y [ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) (aprobaciones ejecutadas con el principal del dueño en su Sesión `Pwa`), los documentos [mcp.md](../modules/mcp.md) y [approvals.md](../modules/approvals.md), las secciones «Ampliaciones de E8» de Identity, Authorization, Storage, Backup, Settings y la PWA, y los issues 0259–0299. Approvals ya figuraba entre los once módulos de ADR-0022, así que no hizo falta un ADR para añadirlo. En la revisión independiente del PR #18 el usuario decidió U1–U6 (2026-11-11: Token de IA solo en `/mcp`, confirmación si se pierde historial, «exigir aprobación fuera de banda» por defecto en los Tokens de IA, `write_file` prohibido en un `DeviceRoot`, confirmación al mover a un destino más compartido y concesión también con `dc.api`), que resuelven Q112 y Q115; la sesión aplicó además los hallazgos N1–N18, añadió los issues 0300–0302 y abrió Q118. La implementación la hace el usuario en local con [implementacion-local-e8.md](implementacion-local-e8.md).

---

Vamos a especificar **solo la épica E8 «MCP»** de Device Cloud (`C:\Users\diego\Develop\Cloudless`). Es una sesión de especificación: documentación, issues y ADRs nuevos, sin código de negocio. El usuario no está disponible: todo lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta con su propuesta por defecto (la conservadora). No pidas confirmación; termina el trabajo.

**Rama y Git**
- `git fetch origin master` y crea la rama `epica-08` desde `origin/master` (último commit a30cea5; E0–E7 y las preguntas hasta Q107 están integrados).
- Push normal; nunca force push ni reset remoto. **Nada de `git add -A` ni `git add .`**: añade solo los ficheros que toques (`.claude/worktrees/` está sin seguimiento).
- Commits en Conventional Commits, en inglés, agrupados por tema, con push tras cada uno y terminados con la línea `Co-Authored-By` de atribución.
- PR hacia `master` con `gh pr create`. Cuerpo en español con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*, terminado con la línea de atribución de Claude Code.
- Edita solo con la herramienta Edit. Después, comprueba con un script la integridad de la tabla del handoff (contigua, sin duplicados, H1 intacto).
- Para la documentación de bibliotecas (SDK C# de MCP, especificación MCP, OpenIddict) usa `npx ctx7@latest library …` y `npx ctx7@latest docs …`, máximo 3 comandos por pregunta y sin datos sensibles. Úsalo para verificar MRTR, Tasks, la autorización OAuth de MCP (metadatos de recurso protegido, *resource indicators*) y lo que soporta el SDK.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` (fila de E8 y su dependencia de **S2**) y la tabla de preguntas del handoff, sobre todo **Q25 y Q26** (pendientes para E8). Siguientes libres: pregunta **Q108**, issue **0259**, ADR **0035**.
2. Requisitos (sección MCP/IA), arquitectura (§4 y el flujo de `delete_node` con MRTR y `ApprovalRequest`), glosario.
3. ADRs 0002, 0007, 0008, **0009** (Propuesto), 0017, 0018, 0022, 0023, **0024**, 0025 y 0029.
4. `identity.md` (Tokens `dc_ai_…` y `dc_ak_…` con `ScopeNodeIds`/`ScopeActions`, clientes OAuth sin DCR solo por el superadmin, `RequireConsent`, `dc.api`, Sesiones `OAuthClient`, §6.8), `authorization.md` (§5.1, límites de Tokens y de Sesiones `OAuthClient`, acciones sensibles), `storage.md` (casos de uso, búsqueda, contenido, conflictos de E5 §12.6, D5), `backup.md` (Jobs y Ejecuciones; «ejecutar ahora»), `settings.md`, `pwa.md`.
5. Spikes 0003 y 0004 (S2, pendientes). Issues de E1 0022, 0030–0032, 0038 y 0088; de E3, los de auditoría 0089 y 0090; de E5, los de pantallas base (0152 y 0153).
6. Plantilla de issue, `issues/README.md` y, como estilo, `docs/prompts/epica-07.md` e `implementacion-local-e7.md`.

**Decisiones del usuario para E8** (entrevista del 2026-11-11; se aplican tal cual)

| Tema | Decisión |
|---|---|
| S2 | **Especificar ya con lo dependiente de S2 provisional**: el registro de clientes, el soporte real de MRTR en los clientes, la versión del SDK y la extensión Tasks. Se marca «a revisar con S2» y esos issues dependen de 0003 y 0004. S2 se puede ejecutar en la nube |
| Alcance | Servidor MCP Streamable HTTP sin estado (ADR-0009) como adaptador de entrada: cada tool llama a un caso de uso y pasa por `IAuthorizationService`. Módulo **Approvals** (solicitudes de aprobación). Bandeja de aprobaciones en la PWA. Pantalla de consentimiento con la selección de alcance. Auditoría de toda llamada MCP |
| Q25: alcance de OAuth para MCP | **El usuario elige en la pantalla de consentimiento** las carpetas (Nodos) y las acciones que concede, como al emitir un Token de IA. El acceso efectivo es la intersección con sus permisos, sin acciones sensibles (ADR-0024). Define cómo se representa esa concesión (por ejemplo, un registro de consentimiento por usuario y cliente con `ScopeNodeIds` y `ScopeActions`, ligado a la Sesión `OAuthClient`), cómo se revoca o se cambia y cómo encaja con los scopes OAuth estándar y los metadatos de recurso protegido de MCP |
| Q26: principal de la acción aprobada | **Se ejecuta con la identidad del humano que aprueba**, en su Sesión `Pwa` y con sus permisos. La auditoría enlaza la solicitud de la IA. Si quien aprueba no tiene permiso, la acción falla. Nadie gana permisos que no tenía |
| Quién aprueba | **Solo el dueño** del Token o de la conexión OAuth, en una Sesión `Pwa`. El superadmin ve las solicitudes de todos, pero no aprueba en nombre de otro |
| Caducidad de las aprobaciones | **1 hora**. La PWA muestra una bandeja de aprobaciones con contador; push y webhooks son de E9 |
| Confirmación de destructivas | La de ADR-0009 en dos capas: MRTR (`input_required`) para clientes que lo soporten y, si no, solicitud de aprobación. Las tools sensibles de ADR-0024 (`manage_user`, `set_acl`, `issue_token`, `configure_replication`) solo por aprobación fuera de banda. El token de confirmación es firmado, de un solo uso y ligado al hash de los parámetros. Los textos de confirmación escapan y truncan los nombres |
| Jobs | La IA **consulta** Jobs, Ejecuciones e informes y puede pedir **«ejecutar ahora»**. Crear, editar o borrar Jobs pasa por **aprobación** del dueño, como las sensibles (coherente con E4, Q74). Cancelar Ejecuciones y confirmar borrados masivos: no por IA, salvo con aprobación; decide tú la opción conservadora y regístrala |
| Contenido | `read_text` solo para tipos de texto y hasta **1 MiB** (propuesta local). `get_metadata` con EXIF **sin la ubicación GPS** salvo petición explícita. El contenido se devuelve marcado como dato no confiable (mitigación de la inyección de prompt) |
| Escritura | **`write_file`**: crea un fichero o una Versión nueva con el contenido en la petición, hasta **10 MiB** (propuesta local), con `write`, cuota, D5 (write sobre el `File` existente) y las reglas de conflicto de E2/E5 |
| Exposición | `/mcp` activo **en todos los perfiles** (LAN, VPN e Internet), con un ajuste del superadmin para desactivarlo (ajuste de negocio, ADR-0029) y límite de peticiones por Token o conexión |
| `configure_replication` | Su tool depende de E10/E11: E8 deja el hueco y la aprobación preparados, pero la tool la añaden esas épicas |

**Entregables**
- `docs/modules/mcp.md`: adaptador MCP, catálogo de tools con anotaciones, permisos y casos de uso, MRTR, autorización OAuth para MCP, límites, auditoría y tests de contrato MCP.
- `docs/modules/approvals.md`: modelo, estados, caducidad, flujo, ejecución con el principal del aprobador, concurrencia (doble aprobación, aprobar algo caducado, cambios entre la solicitud y la aprobación) y auditoría. Revisa ADR-0022 para ver si Approvals ya figura entre los módulos; si no, añádelo con un ADR nuevo que lo complemente.
- Ampliaciones de los demás módulos en una sección «E8».
- Issues en `issues/08-mcp/` desde el 0259:
  - tamaño S o M;
  - Gherkin con escenarios de error y de permiso denegado;
  - dependencias solo a números menores y existentes, sin ciclos;
  - escenarios ejecutables.
- ADRs nuevos desde el 0035. ADR-0009 está «Propuesto»: decide si pasa a «Aceptado» o a «Sustituido por», cambiando solo su línea de estado, y justifícalo.
- Este prompt guardado como `docs/prompts/epica-08.md`, con un párrafo de contexto.
- `docs/prompts/implementacion-local-e8.md`, con las fases y el cierre transitivo calculado por script.
- Preguntas abiertas desde la Q108. Marca Q25 y Q26 con lo aplicado, sin borrar el texto previo.
- `docs/README.md`, `issues/README.md`, `docs/roadmap.md` y el handoff al día.

**Restricciones**
- No edites ADRs existentes, salvo la línea de estado de 0009.
- No especifiques E9 ni épicas posteriores.
- No escribas código de negocio.
- Usa el vocabulario del glosario y nunca la palabra inglesa del motor S3 para referirte a un Espacio.
- Marca las cifras propias como propuesta local.
- Atiende a la seguridad:
  - inyección de prompt mediante nombres o contenido de ficheros que lleve a la IA a pedir acciones;
  - *confused deputy*: un cliente MCP que usa el token de otro recurso o hace *passthrough* de tokens; audiencia y *resource indicators*;
  - escalada por aprobación: el aprobador con más permisos que el solicitante, o una solicitud manipulada entre la petición y la aprobación (hash de parámetros, TOCTOU);
  - reutilización del token de confirmación;
  - DoS por tools caras (búsqueda, lectura, escritura);
  - fuga de datos de otros usuarios en los resultados;
  - Q90 (`404` frente a `403`);
  - superadmin y admin fuera de `Pwa` (ADR-0025);
  - consentimiento engañoso: nombre del cliente y alcance mostrados de forma clara.

**Verificación con scripts propios**: enlaces y anclas, las 7 secciones y el tamaño, dependencias, tabla de `issues/README.md`, cierres de las fases, `docs/adr` solo con lo permitido, integridad del handoff, la palabra prohibida, y el árbol limpio y subido con el diff solo en `docs/` e `issues/`.

Al terminar, responde con la URL del PR, el SHA de la cabeza, la lista de issues y ADRs nuevos, las preguntas abiertas nuevas y las decisiones que hayas tomado tú.
