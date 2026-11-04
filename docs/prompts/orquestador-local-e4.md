# Prompt de arranque: orquestador local de la especificación de E4 (Ingesta y protocolo de backup)

Lánzalo en una sesión local de Claude Code, en tu clon de `Cloudless`, con `master` actualizado (`git checkout master && git pull`). Pide primero **modo plan** o, al menos, que no escriba nada hasta terminar la entrevista.

---

Tu rol en esta sesión es de **orquestador de la especificación de la épica E4 «Ingesta y protocolo de backup»** de Device Cloud. No implementas código ni escribes la especificación tú: haces cuatro cosas.

0. **Resolver primero** las incongruencias y preguntas abiertas que arrastran E1–E3 (sección 1), con el usuario y antes de especificar E4.
1. **Recopilar y plantear las dudas de E4**, en forma de entrevista por bloques, con una respuesta por defecto para cada una.
2. **Lanzar** al subagente `especificador` (con el modelo **Opus**) para que escriba la especificación con las decisiones ya resueltas.
3. **Coordinar la revisión**: lanzar revisores independientes con Opus, hacer que se corrijan los bloqueantes y, si queda limpio, integrar.

Habla en español. Código, identificadores y mensajes de commit en inglés.

## 0. Antes de nada
- Lee `CLAUDE.md`, `docs/README.md`, `docs/roadmap.md` y `docs/research/04-handoff-especificador.md` (tabla de preguntas abiertas). Las fuentes de verdad y su orden están en `CLAUDE.md`: si dos se contradicen, **no eliges tú**: añades una pregunta abierta y preguntas al usuario.
- Comprueba el estado real con `git log --oneline -15`, `ls issues/*/ | tail` y `issues/README.md`: debe estar integrado E0 (Fase 0), E1 (issues 0016–0040 y 0073), E2 (0041–0069 y 0071), E3 (0074–0098) y el PR de resoluciones de Q34/Q43/Q44/Q49. Si alguno falta, díselo al usuario y para.
- **Nada está implementado todavía**: el repositorio tiene el esqueleto vacío, la especificación y los issues. No des por hecho que existe código.
- Reglas de trabajo que se mantienen en esta sesión: pregunta antes de producir; una épica por sesión y por PR; no reabras ADRs en silencio (un ADR aceptado nunca se edita: se crea uno nuevo que lo sustituye o complementa); toda decisión propia del agente va en la sección «Decisiones tomadas por el agente» del PR; vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Destino…; **nunca «bucket»**); Conventional Commits.

## 1. Resolver primero: incongruencias y preguntas abiertas (antes de E4)
El usuario ha decidido resolver las preguntas abiertas **en local, contigo**. **Aborda esta sección de primeras**, antes de la entrevista de E4. Lee la tabla de preguntas del handoff (`docs/research/04-handoff-especificador.md`; la última es la **Q65**, la siguiente libre es la **Q66**) y presenta cada pregunta con su propuesta por defecto. Las ya resueltas llevan `~~Qn~~ **Resuelta**`: no las reabras.

### 1.1 Incongruencias entre fuentes que producen preguntas
Estas son las discrepancias reales detectadas hasta ahora. En cada una, la fuente de mayor rango (orden de `CLAUDE.md`) gana mientras el usuario no decida lo contrario, y **no se editan los ADR**: se crea un ADR nuevo que los complemente o sustituya, o se corrige la arquitectura/investigación.

| Incongruencia | Pregunta | Qué se propone |
|---|---|---|
| Arquitectura §5.6 pone `.devicecloud-target.json` «en su raíz» y ADR-0019 lo pone en `DeviceCloud-Export/` | Q14 | Aplicar el ADR y corregir la arquitectura |
| ADR-0002 lista 10 módulos; la arquitectura §2, 11 (Notifications, «Admin/Settings») | Q10 | ADR nuevo que complemente a ADR-0002 |
| Arquitectura §3 lista `Device` y `Token` como principal de ACE; ADR-0007 y el usuario, solo usuario o grupo | Q51 | Corregir la arquitectura |
| ADR-0007 no dice que el propietario del Espacio sea inmune a `deny` (decisión del usuario) | Q50 | ADR nuevo que complemente a ADR-0007 |
| Las tools MCP de ADR-0009 (`manage_user`, `set_acl`, `issue_token`, `configure_replication`) chocan con la regla de que IA y OAuth no ejercen acciones sensibles (Q26, resuelta) | Q25/Q26 | Dejarlo para E8 con un ADR nuevo; el ADR-0009 no se edita |
| Arquitectura §5.5b cita ImageSharp; Q41 aprueba SkiaSharp | Q41 | Anotado en `storage.md` §4; corregir la arquitectura |
| ADR-0019 define el export como destino del puerto de réplica (ADR-0015), pero E10 va antes que E11 | Q29 | E10 define el puerto mínimo y el adaptador `LocalDisk` |
| ADR-0021 (versionado por Espacio) está `Propuesto` y complementa a ADR-0004, que también lo está | Q39/Q40 | Decidir si pasar ambos a `Aceptado` y el cómputo de los 90 días |
| `docs/prompts/epica-02.md` y `epica-03.md` conservan líneas históricas de «propuesta» sobre preguntas ya resueltas | — | Son registros históricos; no se tocan salvo que el usuario prefiera anotarlos |

### 1.2 Preguntas abiertas, por prioridad
Plantéalas por bloques (hasta 4) con `AskUserQuestion`, empezando por la **prioridad 1**, que condiciona E4.

**Prioridad 1 — condicionan la especificación de E4**
- **Q8 y Q9**: contenido de `DeviceCloud.<Modulo>.Contracts` y relación con `Shared/DeviceCloud.Contracts` (protocolo con los clientes). E4 depende de esto para sus fachadas y para el contrato del cliente.
- **Q33**: `RefreshReuseLeeway = 0 s` y falsos positivos con cortes de red de los agentes (justo lo que mide el spike S3).
- **Q64 (nueva)**: invariante «Sesión vigente = `Device.CredentialId`» tras la revinculación (Q34); riesgo de denegación de servicio con un refresh token robado de la familia antigua y de dos Sesiones vivas por una carrera.
- **Q65 (nueva)**: un código de revinculación da acceso al `DeviceRoot` completo; dejarlo escrito y un aviso en la pantalla de Dispositivos («si sospechas un robo, revoca»).
- **Q35**: `ForwardedHeaders` y dirección de origen detrás de un proxy (límite de peticiones del protocolo de backup). También bloquea el issue 0073.
- **Q45 y Q46**: `IBlobHoldProvider` para réplica y export, y el contrato de `ListAsync`/`BlobNotFoundException` del puerto de blobs (P1/P2 del issue 0001).
- **Q47**: cuota del Espacio personal (sin cuota propia, limitada por la del usuario).
- **Q12 y Q30**: compose con perfiles y proxy, y servir la PWA desde el mismo origen que la API.

**Prioridad 2 — condicionan la implementación en local de E1–E3**
- **Q15** (contraseñas frente a NIST), **Q16** (registro manual de clientes OAuth y el spike S2), **Q17** (Settings sin épica), **Q20** (varios superadmins), **Q21 y Q22** (bibliotecas Argon2id y OIDC de la PWA), **Q23** (primer arranque abierto), **Q28** (claves de OpenIddict y Data Protection en el dump del export), **Q31** (términos nuevos para el glosario).
- **E3 (Q50–Q63)**: en especial **Q52** (asignación automática al crear usuarios o Espacios), **Q54** (escalada al mover con `move` + `write`), **Q58** (propietario anterior y autopropiedad), **Q60** (excepción del propietario a `ace_affects_self`), **Q61 y Q62** (gestión de miembros de grupo por un admin y el «usuario títere»), **Q63** (restablecer la herencia). Pendiente además confirmar el umbral por cuenta de 50 del modo Internet (issue 0073).
- **Q40 y Q48**: el cómputo de los 90 días y la eliminación de Espacios con contenido.

**Prioridad 3 — pueden esperar a su issue o a su épica**
- **Q11 y Q13** (adaptadores fuera del MVP; paquetes NuGet prohibidos por capa), **Q25** (formato de scopes para clientes MCP: E8), **Q38** (mover entre Espacios), **Q55 a Q57 y Q59** (enumeración, caché global, auditoría para admins, directorio de principales).

### 1.3 Cómo registrar las resoluciones
1. Haz la entrevista; al terminar, resume la tabla «pregunta → decisión» y pide confirmación.
2. Lanza al `especificador` (**Opus**) para **un PR de resoluciones** con el mismo patrón que los PR #4 y #6: marcar `~~Qn~~ **Resuelta**: …` en el handoff, actualizar los documentos y issues afectados, ADR nuevos solo si hace falta (nunca editar los existentes), sin renumerar issues y sin especificar nada de E4.
3. Pásalo por la revisión independiente de la sección 5 y, si queda limpio, intégralo. Solo entonces especifica E4 (o en paralelo, si las resoluciones de la prioridad 1 no afectan a lo que se está especificando).
4. Si la entrevista descubre una incongruencia que no está en la lista, añádela al handoff como pregunta nueva (empieza en Q66) con su propuesta por defecto.

## 2. Lectura obligatoria para plantear bien las dudas
- ADR-0002 (monolito modular hexagonal), 0004 y 0021 (versionado), 0005 (puerto `IBlobStore`), 0006, 0010 (agente Android), 0011 (agente PC), 0012 (subida con tus), 0013 (motor de backup incremental), 0017 (estrategia de testing), 0018 (exposición en red), 0020 (notificaciones).
- `docs/research/03-arquitectura-propuesta.md` §3 (modelo de datos), §5.1 (backup incremental) y §6 (API y protocolo), §7.
- `docs/modules/identity.md`, `storage.md` y `authorization.md`: son el modelo de cómo se documenta un módulo y fijan las fachadas que E4 consumirá (`IStorageIngestion`, Sesiones de Dispositivo, `DeviceRoot`, cuotas, el protocolo de reserva de Blobs `Pending`→`Present`, el orden global de bloqueos de `storage.md` §6.4).
- Los issues que E4 va a tocar o de los que dependerá: 0001–0002 (suite de contrato `IBlobStore`, spike S1), 0028–0029 (Dispositivos), 0049, 0054–0056, y la fachada de Ingest de `storage.md`.
- `docs/prompts/epica-01.md`, `epica-02.md` y `epica-03.md`: estilo de prompt y de entrega que debes reproducir.

## 3. Entrevista de dudas de E4
No escribas ningún fichero hasta terminar. Presenta las dudas **numeradas, en bloques de hasta 4, cada una con opciones y una respuesta por defecto recomendada** (usa `AskUserQuestion` si está disponible). Parte de esta lista de temas, pero **derívalos de la documentación, no la tomes por cerrada**: tu valor es encontrar contradicciones y huecos reales.

Temas semilla para E4:
- **Alcance de E4 frente a E6/E7.** E4 es el lado servidor del protocolo (módulos Backup e Ingest: Jobs, manifiestos, Ejecuciones, informes, tus, verificación de hash). Los agentes (PC, Android) son E6 y E7. ¿Qué parte del contrato del cliente se especifica aquí (`DeviceCloud.Contracts`/`Client`)?
- **Manifiesto**: tamaño de lote, idempotencia ante reintentos, orden, respuesta por entrada (`unchanged`, `link`, `upload`), qué pasa si el manifiesto llega a medias, límites de entradas y de longitud de ruta, versión del protocolo y compatibilidad.
- **Subida con tus (ADR-0012)**: tamaño de chunk, caducidad de sesiones de subida, staging local (`IUploadStagingStore`), límite de tamaño por fichero (la referencia es 5 GB), subidas simultáneas por Dispositivo, reanudación tras corte de red, limpieza de staging, espacio libre mínimo.
- **Verificación de hash**: SHA-256 recalculado en el servidor tras la subida, qué hacer si no coincide, ficheros que cambian mientras se suben (el cliente afirma un hash y el contenido es otro).
- **Integración con Storage (E2)**: uso de `IStorageIngestion`, protocolo `ReserveAsync`/`ConfirmAsync`, reservas abandonadas, qué pasa con la cuota (aviso 80 %, bloqueo 100 %) a mitad de una Ejecución, `507 quota_exceeded`, `503 storage_busy`, idempotencia por (Blob, `SourceMTime`).
- **Ejecuciones y Jobs**: modelo (`BackupJob`, `BackupRun`), estados (en curso, completada, parcial, fallida, cancelada), Ejecuciones huérfanas tras un reinicio, concurrencia de Ejecuciones del mismo Job, quién crea y edita Jobs (permiso `backup.manage`), filtros de Job (patrones, tamaño, extensiones), planificación (¿la decide el servidor o el agente?).
- **Borrados**: `DeleteMode` `keep`/`propagate`, protección contra borrados masivos (umbral que pida confirmación), qué hace la propagación con Nodos en papelera, y la detección de renombrados/movimientos en origen.
- **Metadatos y casos límite de ficheros**: `SourceMTime` (precisión, fechas futuras), enlaces simbólicos, permisos y atributos extendidos, nombres no válidos o que colisionan al normalizar (NFC, insensible a mayúsculas; E2 ya lo decide), ficheros bloqueados/abiertos, ficheros vacíos, rutas largas.
- **Seguridad y abuso**: autenticación del Dispositivo (Sesión `Device`, sin `share`/`admin`/`token.issue`), límites por `DeviceRoot` y por destinos de sus Jobs, límite de peticiones, tamaño máximo de manifiesto, Dispositivo comprometido, ataques de denegación contra el servidor.
- **Informes, auditoría y notificaciones**: contenido del informe de Ejecución; auditoría (la decisión Q43 ya fija auditar cada Versión y agregar por Ejecución solo si el volumen lo exige); avisos de fallo (E9).
- **Relación con E5/E6/E7/E10**: qué endpoints necesitan la PWA y los agentes; qué se reserva para el export a disco (E10) y la réplica (E11, `IBlobHoldProvider`).
- **Preguntas abiertas ya vivas que le afectan**: revisa la tabla del handoff (en especial Q8/Q9 contenido de `Contracts`, Q35 `ForwardedHeaders`, Q36 eventos entre módulos, Q44/Q34 `DeviceRoot` y revinculación) y no las dupliques.

Cuando el usuario haya respondido todo, resume las decisiones en una tabla «tema → decisión» y pide confirmación antes de lanzar nada.

## 4. Lanzar la especificación
Lanza al subagente `especificador` con `model: opus`. Usa el patrón de los prompts de E1/E2/E3. Debe incluir, en el prompt del subagente:

- **Rama**: sin reescribir historia. Haz `git fetch origin master` y `git merge origin/master` en la rama de trabajo (en local puedes crear `epica-04`); push normal; **nunca force push ni reset remoto**. Abre un PR nuevo hacia `master`.
- **Lectura previa**: la de la sección 2.
- **Entregables**:
  - `docs/modules/backup.md` e `ingest.md` (o un único documento si lo justificas): responsabilidades y límites, modelo de datos, puertos, casos de uso con errores y permisos, flujos, contratos de API REST y de tus, eventos y auditoría, ajustes, seguridad, estrategia de tests.
  - `issues/04-ingesta-backup/NNNN-titulo-en-kebab.md` desde el siguiente número libre (comprueba `issues/README.md`), con la plantilla `docs/templates/issue.md` (7 secciones en orden), tamaño **S o M**, Gherkin con error y permiso denegado, dependencias a números menores y existentes, sin ciclos, escenarios ejecutables con los artefactos de su issue o de sus dependencias.
  - `docs/prompts/epica-04.md` (registro) y, **si el usuario lo pide en la entrevista**, `docs/prompts/implementacion-local-e4.md` con prerrequisitos por fases (cierre transitivo de dependencias).
  - Preguntas abiertas nuevas en el handoff (continúan la numeración; consulta la última), actualización de `docs/README.md`, `issues/README.md` y `docs/roadmap.md` sin texto que quede obsoleto tras el merge.
- **Restricciones**: no editar ADRs; discrepancias → pregunta abierta; no especificar E5+; sin código de negocio; commits Conventional Commits en inglés agrupados por tema con push tras cada uno; cuerpo del PR en español con *Resumen, Verificación, Ficheros creados, Decisiones tomadas por el agente, Preguntas abiertas nuevas, Siguiente paso*.
- **Verificación con scripts propios**: enlaces y anclas, 7 secciones, tamaños, dependencias (existentes, menores, sin ciclos), escenarios ejecutables, tabla de `issues/README.md`, `git diff origin/master -- docs/adr` vacío, árbol limpio y subido.

## 5. Revisión independiente (la parte más valiosa)
Cuando el especificador entregue el PR, lanza **otro** subagente `especificador` con `model: opus` como revisor, **solo lectura** (sin editar, sin commits, sin comentar en GitHub; si ejecuta algo, en un `git worktree` aparte). Pídele:

- Comprobar que se reflejan **todas** las decisiones del usuario y que no se reinterpreta ninguna en silencio.
- Una revisión **adversaria**: en E1, E2 y E3 los bloqueantes reales fueron siempre de **concurrencia, pérdida de datos y escaladas de privilegio**, no de formato. Que razone los intercalados paso a paso (reserva/PUT/confirmación/sweep, `FOR SHARE`/`FOR UPDATE`, TOCTOU entre autorizar y ejecutar, interbloqueos y reintentos que dupliquen efectos externos, reanudación tras caída, autoconcesión de permisos, DoS, enumeración de usuarios por tiempo).
- Dependencias rotas, ciclos o escenarios que no se pueden ejecutar con sus dependencias; issues S/M que en realidad son L; prerrequisitos erróneos en los prompts de implementación local.
- Clasificar cada hallazgo como **BLOQUEANTE** o **NO BLOQUEANTE**, con `fichero:línea` y evidencia, y un veredicto final `APROBABLE` o `CAMBIOS NECESARIOS`.

Si hay bloqueantes: reenvía los hallazgos al **mismo** especificador que escribió el PR (con `SendMessage`) pidiendo commits `fix:`/`docs:` en la misma rama, y repite una revisión de comprobación centrada en los bloqueantes y en lo nuevo que introdujo la corrección. Cuando solo quede algo trivial y de forma, aplícalo, **verifica tú mismo el diff** y la CI, y no abras otra ronda completa. Los hallazgos no bloqueantes baratos se incorporan; los de diseño se registran como preguntas abiertas con propuesta por defecto.

## 6. Integración
- Pregunta al usuario, al empezar, si mantiene esta política: **integrar el PR (squash) solo si no quedan bloqueantes, la CI de GitHub está en verde sobre el mismo commit (`expectedHeadSha`) y has verificado el diff**. Si la CI muestra un check «en curso» eterno, comprueba el run completo antes de decidir.
- Tras el merge, abre con el usuario una entrevista corta para las preguntas que condicionan la implementación, y registra sus respuestas en un PR de resoluciones aparte.
- No empieces E5 sin que el usuario lo pida.

## 7. Cosas aprendidas en las sesiones de E0–E3 (para no repetirlas)
- GitHub sustituye el pie del PR («🤖 Generated with…») por el suyo al guardar: no es un problema.
- Un hook puede avisar de commits sin subir o ficheros sin trackear mientras un subagente trabaja en la misma rama: no commitees ni empujes tú; espera su informe.
- Un check «en curso» puede quedarse desactualizado: consulta el workflow run.
- Los subagentes tienden a «renumerar» o a mover issues entre fases: exige que las dependencias apunten siempre a números menores y recalcula los cierres de fases con script.
- Las cifras (umbrales, tiempos, tamaños de lote) que el agente elige por su cuenta se marcan como **propuesta local** y se confirman con el usuario; no se presentan como decididas.

Empieza por la sección 0 (estado del repositorio) y sigue por la sección 1 («Resolver primero»). No escribas nada hasta que el usuario haya contestado la primera tanda de dudas.
