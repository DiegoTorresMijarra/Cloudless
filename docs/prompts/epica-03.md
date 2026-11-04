# Prompt de arranque — Épica E3 Autorización

Registro de cómo se especificó la épica E3. Se lanzó en una sesión cloud sobre la rama de trabajo, con la Fase 0 (PR #1), E1 (PR #2), E2 (PR #3) y las resoluciones de preguntas abiertas (PR #4) ya integradas en `master`. Las decisiones del usuario se dieron por adelantado en el propio prompt, así que la sesión no se detuvo a preguntar: las dudas restantes se registraron como preguntas abiertas (Q50–Q63; Q60–Q63 y las ampliaciones de Q58, Q61 y Q62 salieron de las revisiones del PR #5). La implementación de E3 la hace el usuario en local con [implementacion-local-e3.md](implementacion-local-e3.md).

---

Usa el agente `especificador`.

Vamos a especificar **solo la épica E3 Autorización** de `docs/research/04-handoff-especificador.md`. Es una sesión de especificación: documentación e issues, sin código de negocio. La implementación se hará en local.

**Preparación de la rama**: fusionar `origin/master` en la rama de trabajo sin reescribir historia (sin `force push` ni `reset`) y abrir un PR nuevo hacia `master` cuyo diff solo contenga E3.

**Orden de lectura**
1. `CLAUDE.md`, `docs/README.md` y `docs/roadmap.md`.
2. `docs/research/00` a `04` (en especial 03 §3, §4 y §7) y el glosario.
3. ADRs, en especial 0002, 0006, 0007, 0008, 0009, 0017, 0018 y 0021.
4. `docs/templates/issue.md`, `issues/README.md`, `docs/modules/identity.md` y `docs/modules/storage.md` (modelos de documento de módulo), `docs/prompts/epica-02.md` y los issues existentes (spikes 0001–0010, E0 0011–0015, E1 0016–0040 y 0073, E2 0041–0069 y 0071; 0070 y 0072 no se usan; E3 empieza en 0074). Preguntas abiertas Q8–Q49, en especial Q19, Q24, Q25, Q26, Q37 y Q49.

**Objetivo**
1. `docs/modules/authorization.md`: responsabilidades y límites, modelo de datos (grupos, miembros, ACE con `allow`/`deny`, marca «sin herencia», `AdminAssignment`, ajustes), puertos (`IAuthorizationService` —el puerto definitivo que ya usan E1 y E2—, repositorios y fachadas de `Contracts`), algoritmo completo con tablas de verdad, casos de uso con errores y permisos, flujos (conceder y revocar ACE, cortar herencia, grupos, asignaciones, cambio de propietario, explicar permisos), API REST, eventos, auditoría (catálogo y agregación de denegaciones), ajustes y estrategia de tests (tablas de verdad, propiedades, rendimiento, contrato del puerto).
2. Issues `issues/03-autorizacion/NNNN-titulo-en-kebab.md` desde 0074 con la plantilla: Gherkin con errores y permisos denegados, ADRs, dependencias en E1 y E2, tamaño S o M, tests por capa. Backlog ordenado: dominio y persistencia; resolución con tabla de verdad; marca sin herencia; sustitución de la política provisional de 0049 sin tocar a los llamantes; Tokens, Dispositivos y Sesiones (Q26, Q49); `share` limitado; API de ACL y de grupos; `AdminAssignment` (cierra Q19); cambio de propietario; explicar; auditoría (mutaciones, denegaciones agregadas, accesos del superadmin); cierre del riesgo aceptado de E2; contrato, propiedades y rendimiento; pantallas solo si son de E3.
3. Este prompt como registro y el prompt de la sesión local de implementación.
4. Preguntas abiertas nuevas en `04-handoff-especificador.md` (desde Q50), marcando las que E3 cierra; `docs/README.md`, `issues/README.md` y `docs/roadmap.md` actualizados.
5. Commit aparte `docs:` con los no bloqueantes de la revisión del PR #4 sobre 0073 (contadores al vencer el bloqueo, tiempos en el camino bloqueado, barrido y orden de comprobaciones, incrementos atómicos y límite por /64, arranque sin proxies de confianza, negrita de Q26 y cota del umbral por cuenta), sin cambiar decisiones.

**Decisiones del usuario para E3** (no se vuelven a preguntar)
- Roles `superadmin`, `admin` y `user` (ADR-0007). El superadmin crea admins y asigna Espacios y usuarios; el admin gestiona lo asignado; `user` se rige por la ACL.
- El propietario del Espacio es **inmune a `deny`** en su Espacio (aclaración a ADR-0007, sin editarlo).
- Una ACE solo admite como principal un usuario o un grupo; Dispositivos y Tokens no tienen ACEs (sus límites salen del `DeviceRoot`, los Jobs y los scopes). Discrepancia con la arquitectura §3 como pregunta abierta.
- Permisos **explícitos**, sin implicaciones entre acciones. La PWA ofrece plantillas (Lector, Editor, Gestor).
- `share` limitado: nadie concede más de lo que tiene en ese Nodo ni modifica ACEs que le afecten.
- `AdminAssignment(AdminUserId, SpaceId | UserId)`, solo la gestiona el superadmin; un admin no se asigna a sí mismo ni crea admins; gestiona grupos dentro de sus usuarios asignados.
- Tokens y clientes de IA por OAuth: nunca `share`, `admin` ni `token.issue` (Q26); las acciones sensibles pasan por Approvals (E8). Se conservan `CurrentPrincipal.SessionKind` (0022) y la regla 3 de 0049. Q49 (Sesión `Device` sin acciones sensibles) se aplica como propuesta.
- Auditoría: mutaciones, todas las denegaciones (agregadas en una ventana corta con contador) y acciones del superadmin sobre datos ajenos; lecturas normales no. Consulta solo para admin y superadmin; retención configurable.
- Un Espacio nace sin ACEs (privado por defecto); los Nodos nuevos heredan; compartir es explícito.
- Cortar herencia en una carpeta: exige `share` y se audita.
- Caché de permisos solo por petición; una caché global solo si las mediciones la justifican.
- Grupos planos; los gestionan superadmin y admin; un usuario puede estar en varios; lo individual sobrescribe a lo de grupo y entre grupos `deny` gana.
- Endpoint «explicar» para quien tenga `share` o `admin` en el Nodo.
- El propietario del Espacio lo cambia el superadmin o el admin asignado, con auditoría (coordinado con 0068 y 0069).
- E3 cierra el riesgo aceptado de E2 (Q37): el admin solo accede a lo asignado y se audita.

**No hagas**: código de negocio (el esqueleto se queda como está), issues de otras épicas, cambios en los ADRs (`git diff origin/master -- docs/adr` vacío). Vocabulario del glosario. Si discrepas de un ADR, pregunta abierta.

**Al terminar**: verificación con scripts propios (enlaces y anclas; secciones, tamaños y ADRs de los issues; dependencias existentes, menores y sin ciclos; escenarios con artefactos de su issue o de sus dependencias; tabla del backlog; `docs/adr` sin cambios; árbol limpio). Revisar los intercalados de concurrencia (conceder o revocar durante una evaluación, mover Nodos con la marca, cambios de grupo) y el orden de bloqueos de storage.md §6.4. Commits Conventional Commits agrupados por tema, PR hacia `master` con Resumen, Verificación, Ficheros creados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso (E4, sin especificar). Sin merge.
