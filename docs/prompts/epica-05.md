# Prompt de arranque — Épica E5 PWA

Registro de cómo se especificó la épica E5. La lanzó el orquestador local como subagente `especificador`, en una rama `epica-05` creada desde `origin/master` con la Fase 0, E1–E4 y las resoluciones de preguntas abiertas hasta Q84 (PR #11) ya integradas. El usuario dio sus decisiones por adelantado en el propio prompt (entrevista del 2026-11-07) y pidió que la sesión no se detuviera a preguntar: lo que no estaba decidido y no era un detalle técnico menor se registró como pregunta abierta con la opción conservadora por defecto, aplicada de forma provisional (Q85–Q93). La sesión creó [ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md) (frontal con Tailwind CSS y Angular CDK), [ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md) (subida interactiva por tus vía Ingest) y [ADR-0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md) (ajustes de negocio en la base de datos), los documentos [pwa.md](../modules/pwa.md) y [settings.md](../modules/settings.md), las secciones «Ampliaciones de E5» de los módulos de servidor y los issues 0136–0177. La implementación la hace el usuario en local con [implementacion-local-e5.md](implementacion-local-e5.md).

---

Vamos a especificar **solo la épica E5 «PWA»** de Device Cloud (`C:\Users\diego\Develop\Cloudless`). Es una sesión de especificación: documentación, issues y ADRs nuevos, sin código de negocio. El usuario no está disponible durante tu trabajo. Lo que no esté decidido abajo y no sea un detalle técnico menor va como pregunta abierta con su propuesta por defecto, la conservadora. No pidas confirmación; termina el trabajo.

**Rama y Git**
- `git fetch origin master` y crea la rama `epica-05` desde `origin/master` (último commit 0e9a28b; E0–E4 y las resoluciones hasta Q84 están integrados).
- Push normal. Nunca `force push` ni `reset` remoto.
- Commits en Conventional Commits, en inglés, agrupados por tema, con push tras cada uno. Termina cada mensaje con la línea `Co-Authored-By` de atribución.
- Abre el PR hacia `master` con `gh pr create`. El cuerpo va en español con estas secciones: *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*. Termínalo con la línea de atribución de Claude Code.
- Edita los ficheros con la herramienta Edit, no con regex de shell. En PRs anteriores un `sed` con `\|` corrompió el H1 y la tabla del handoff. Después de editar la tabla de preguntas del handoff, comprueba con un script que sigue siendo contigua, que no hay filas duplicadas y que el H1 está intacto.

**Lectura previa**
1. `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` (la fila de E5 lista su alcance) y la tabla de preguntas del handoff. La siguiente pregunta libre es la **Q85**, el siguiente issue libre el **0136** y el siguiente ADR el **0027**.
2. Requisitos (`docs/research/00-contexto-y-requisitos.md`), arquitectura (sobre todo §2, §4, §6 y la línea de observabilidad), glosario y los ADRs: 0002, 0003, 0007, 0008, 0011, 0012, 0017, 0019, 0022, 0023, 0024, 0025 y 0026.
3. `docs/modules/identity.md`, `storage.md`, `authorization.md`, `backup.md`, `ingest.md` y `protocolo-backup.md`. Contienen la API REST ya especificada que la PWA consume.
4. Issues de PWA ya especificados, que E5 reutiliza y no duplica:
   - 0035 (armazón de autenticación)
   - 0036, 0037 y 0038 (pantallas de E1)
   - 0095 (grupos y asignaciones)
   - 0135 (forzar la revinculación)
5. Issues con «Pantallas (E5)» o «Pantalla (E5)» en *Fuera de alcance*: 0050, 0066, 0084, 0086, 0087, 0090, 0109, 0121 y 0127, entre otros. Búscalos con grep.
6. Plantilla de issue y `issues/README.md`. Como estilo, `docs/prompts/epica-04.md` e `implementacion-local-e4.md`.

**Decisiones del usuario para E5** (entrevista del 2026-11-07; se aplican tal cual)

| Tema | Decisión |
|---|---|
| Alcance (roadmap) | Explorador, Versiones, papelera, administración por rol (Espacios, cuotas, auditoría, compartir/ACL, explicación de permisos), Jobs, Ejecuciones e informes, y confirmación de borrados masivos. Cubre todas las «Pantallas (E5)» pendientes de E2–E4 más lo de abajo. Reutiliza el armazón de 0035 |
| Subida desde la PWA | **tus vía Ingest**: Ingest acepta una segunda clase de entrada, una subida interactiva autorizada por Storage (`write` sobre la carpeta destino), además de la entrada de manifiesto de Backup. Comparte staging, recálculo de hash, límites y caducidad. La cuota se comprueba contando lo reservado por los backups (arquitectura, línea de cuotas). Permite arrastrar ficheros y carpetas. Sin bases `AdminAssignment` ni `Superadmin` fuera de `Pwa` (ADR-0025). Si cambia el contrato de Ingest o de ADR-0012, crea un ADR nuevo que lo complemente |
| Conflicto de nombre al subir | La PWA lo detecta antes de subir y ofrece «nueva Versión» (por defecto), «mantener ambos» (`nombre (1).ext`) u «omitir», con la opción de aplicar lo mismo a todos. El servidor resuelve las carreras de forma segura con las reglas de conflicto de E2 |
| Componentes | **Tailwind CSS sin librería de componentes**, con el Angular CDK (tablas virtuales, overlays, drag & drop, a11y). Se aplica también a las pantallas aún no implementadas de 0035–0038 y 0095: actualiza esos issues (solo el texto de la tecnología de UI, no su alcance) |
| Offline | El service worker cachea solo el armazón de la aplicación (instalable, arranque rápido); sin conexión muestra «sin conexión». No cachea datos de la API ni contenidos de ficheros |
| Idioma | Solo español en el MVP, con i18n de Angular preparado (textos en ficheros de traducción) |
| Accesibilidad | Responsive, pensada primero para el móvil (la PWA también va dentro del APK). WCAG 2.1 AA básico: teclado, foco visible y contraste, comprobado con axe en los E2E de Playwright. Tema claro y oscuro según el sistema |
| Q55 | **Filtrar y recortar**: el servidor oculta en los listados los hijos sin `read`, y las migas muestran «…» hasta el primer antepasado legible. A lo compartido se llega por «Compartido conmigo» (0087). Cambia `ListChildren` y la ruta de `GET /api/nodes/{id}`; vigila el rendimiento (medición de 0094) |
| Descarga de carpetas | ZIP sin compresión en streaming con los ficheros legibles. Límite configurable (propuesta local: 20 GiB o 10 000 ficheros). Para más, el export de ADR-0019 |
| Vista previa | Imagen (miniaturas de E2 y galería), vídeo y audio con los reproductores del navegador y `Range`, y PDF con el visor del navegador. Lo demás se descarga. El contenido de usuario se sirve de forma segura (CSP restrictiva, `nosniff`, `Content-Disposition` adecuado) para que un HTML o SVG subido no ejecute nada en el origen de la PWA |
| Búsqueda | Por nombre («contiene») dentro de un Espacio o carpeta, con índice trigram de PostgreSQL y resultados filtrados por `read`. Sin búsqueda de contenido |
| Q38 | Se acepta la propuesta del handoff: movimiento atómico de metadatos; `move` en el origen y `write` en el destino; cuota del Espacio destino con el tamaño lógico del subárbol; traspaso entre los dos `UsageCounter(Space)` en la misma transacción (la cuota de usuario no cambia); las ACE propias viajan; confirmación si el versionado del destino es más estricto; regla anti-blanqueo de ADR-0023 (regla 4). Además, no se mueven entre Espacios `DeviceRoot` ni Nodos dentro de un `DeviceRoot`. Sustituye a `409 cross_space_move_not_supported`. Respeta el orden global de bloqueos (storage.md §6.4) y la reserva de cuota de E4 |
| Q17 ajustes | Los **ajustes de negocio** se guardan en BD y se editan desde la PWA, solo el superadmin en Sesión `Pwa`. Por ejemplo: cuotas por defecto, papelera, retención, umbrales de borrado masivo, política de bloqueo, límites de tus y ZIP. La variable de entorno **solo siembra el valor inicial**: una vez editado manda la BD, la PWA muestra el origen del valor y al arrancar se avisa en el log si una variable difiere de la BD. La infraestructura (BD, motor de Blobs, proxy, rutas, claves) sigue siendo solo de entorno. Validación por ajuste y auditoría con el valor anterior y el nuevo. Encaja en el módulo Settings (ADR-0022). Como cambia la forma de leer los ajustes de Q17, va en un **ADR nuevo** que complementa a 0022 |
| Enlaces públicos | No en el MVP. Solo ACL a usuarios y grupos |
| Panel de salud | Sí, sin réplica. Solo superadmin: disco del Blob store y del staging, trabajos de mantenimiento, últimos backups y Jobs atrasados por Dispositivo. Los errores de réplica los añade E10 |
| Orígenes de un Job | Rutas del Dispositivo escritas a mano con validación de formato. El agente informa en la siguiente Ejecución si no existen. E6/E7 podrán añadir un selector |
| Q62 | Tras el primer inicio de sesión después de un restablecimiento hecho por un admin, aviso con quién y cuándo hasta que el usuario lo marca como leído. También en «Mi cuenta», en la actividad reciente de seguridad |
| Q84 | Consulta de las Ejecuciones activas con reserva de cuota por Espacio y por usuario, solo superadmin en Sesión `Pwa`, en la pantalla de cuotas, con acceso a cancelar (Q82) |
| Impl. local | Sí: `docs/prompts/implementacion-local-e5.md` con fases, prerrequisitos y cierre transitivo calculado con un script, como en E4 |

**Entregables**
- Documento técnico `docs/modules/pwa.md`. Cubre la arquitectura del frontal, las rutas y pantallas por rol, la gestión de estado y de errores (Problem Details `code`), la subida, la vista previa segura, las pruebas y la accesibilidad.
- Los cambios de servidor en los documentos de su módulo: storage.md (Q38, Q55, búsqueda, ZIP y servir contenido de forma segura), ingest.md (subida interactiva), backup.md (Q84 y panel), identity.md (Q62) y un documento para Settings si hace falta.
- Issues en `issues/05-pwa/` desde el 0136:
  - Tamaño S o M.
  - Gherkin con al menos un escenario de error y otro de permiso denegado.
  - Dependencias solo a números menores y existentes, sin ciclos.
  - Escenarios ejecutables (E2E de Playwright para pantallas y tests de integración para el servidor).
- ADRs nuevos (MADR) que necesites, desde el 0027, en la tabla de `docs/README.md`.
- Este prompt guardado como registro en `docs/prompts/epica-05.md`, con un párrafo de contexto como en `epica-04.md`.
- `implementacion-local-e5.md`.
- Preguntas abiertas desde la Q85.
- `docs/README.md`, `issues/README.md`, `docs/roadmap.md` y el handoff al día. Marca Q17, Q38, Q55 y Q62 con lo aplicado en E5, sin borrar el texto previo, como se hizo con otras resueltas.

**Restricciones**
- No edites ADRs existentes: `git diff origin/master -- docs/adr` solo puede mostrar ADRs nuevos.
- No especifiques E6 ni las épicas posteriores.
- Sin código de negocio.
- Usa el vocabulario del glosario y nunca la palabra inglesa del motor S3 para referirte a un Espacio.
- Marca las cifras propias como «propuesta local» y las decisiones no dadas como «Decisiones tomadas por el agente».
- Atiende a la seguridad y la concurrencia:
  - fuga de nombres o rutas por listados, migas, búsqueda, ZIP, miniaturas o Problem Details
  - XSS por contenido subido o nombres de fichero
  - CSRF y tokens: access token en memoria, sin datos en la caché del service worker
  - escalada al mover entre Espacios (blanqueo, cuotas, ACE que viajan)
  - subida interactiva frente a reservas de backup, GC y papelera
  - carrera de conflictos de nombre
  - el superadmin y el admin fuera de `Pwa`
  - edición concurrente de ajustes
  - ZIP enorme como denegación de servicio
  - Problem Details que revelan existencia (`404` frente a `403`)

**Verificación con scripts propios**
- Enlaces y anclas.
- Las 7 secciones de la plantilla en cada issue nuevo y sus tamaños.
- Dependencias sin ciclos y a números existentes.
- Tabla de `issues/README.md`.
- Cierres de fases de `implementacion-local-e5.md`.
- `docs/adr` solo con ficheros nuevos.
- Integridad de la tabla del handoff.
- Ninguna línea añadida con la palabra prohibida.
- Árbol limpio y subido.

Al terminar, responde con la URL del PR, el SHA de la cabeza, la lista de issues y ADRs nuevos, las preguntas abiertas nuevas y las decisiones tomadas por el agente.
