# Prompt de arranque — Épica E1 Identidad

Registro de cómo se especificó la épica E1. Se lanzó en una sesión cloud sobre la rama de trabajo, con la Fase 0 ya integrada en `master`. Las decisiones del usuario se dieron por adelantado en el propio prompt, así que la sesión no se detuvo a preguntar: las dudas restantes se registraron como preguntas abiertas (Q14–Q31).

---

Usa el agente `especificador`.

Vamos a especificar **solo la épica E1 Identidad** de `docs/research/04-handoff-especificador.md`. Es una sesión de especificación: documentación e issues, sin código de negocio.

**Orden de lectura**
1. `CLAUDE.md` y `docs/README.md`.
2. `docs/research/00` a `04`.
3. ADRs, en especial 0002, 0003, 0006, 0007, 0008, 0009, 0010, 0011, 0017 y 0018.
4. `docs/templates/issue.md`, `issues/README.md` y los issues existentes (la numeración continúa desde 0016; los de spikes y E0 no se tocan).

**Objetivo**
1. `docs/roadmap.md`: épicas E0–E11 en el orden del handoff, dependencias entre épicas, qué spike bloquea qué y estado. Se llaman "épicas" (salvo la "Fase 0", que ya existe). Una épica por PR.
2. `docs/modules/identity.md`: responsabilidades, modelo de datos, puertos (`IIdentityProvider`, `IUserRepository`, `ITokenStore`…), casos de uso, flujos (primer arranque, invitación, login con Authorization Code + PKCE, vinculación de Dispositivos, refresh rotatorio con detección de reutilización, Tokens, desactivación), API REST, seguridad y eventos de auditoría.
3. Issues `issues/01-identidad/NNNN-titulo-en-kebab.md` con la plantilla: Gherkin con errores y permisos denegados, ADRs, dependencias sin ciclos, tamaño S o M, tests por capa (unit, integración con Testcontainers, contrato de `IIdentityProvider`, arquitectura, E2E de la PWA).
4. Este prompt como registro.
5. Preguntas abiertas nuevas en `04-handoff-especificador.md` (desde Q14) e índice de `docs/README.md` actualizado.

**Decisiones del usuario para E1** (no se vuelven a preguntar)
- Primer admin: asistente de primer arranque en la PWA mientras no haya usuarios; el primer usuario es el `superadmin`. Sin credenciales por defecto ni contraseñas en variables de entorno.
- Tres roles globales (`superadmin`, `admin`, `user`). `AdminAssignment` y ACL son de E3.
- Alta solo por admin/superadmin con enlace de invitación de un solo uso. Sin registro público.
- Sin segundo factor en E1; el modelo de credenciales queda preparado.
- Contraseñas: mínimo 8 caracteres con mayúsculas, minúsculas, números y símbolos; bloqueo fijo tras 5 fallos con duración configurable; Argon2id. Registrar como pregunta abierta la distancia con NIST.
- Vinculación: código corto de un solo uso generado en la PWA, caducidad de pocos minutos, canje por credencial con refresh rotatorio; el Dispositivo hereda al usuario.
- Sesiones: access token ~15 min; PWA con refresh deslizante ~30 días; Dispositivos con refresh rotatorio de larga duración, revocable y con detección de reutilización que invalida la familia. Configurable.
- Tokens: opacos, solo hash, secreto mostrado una vez, propietario, scopes (Nodos + acciones), caducidad obligatoria, revocación. Nunca `share`, `admin` ni `token.issue`. Evaluación sobre Nodos en E3.
- Clientes OAuth: registro manual desde la PWA del admin en E1, sin DCR; riesgo y revisión con S2.
- Baja: desactivar sin borrar, revocando sesiones, Dispositivos y Tokens; borrado y reasignación con E2.
- Auditoría: eventos de seguridad de identidad mediante `IAuditLog` con implementación mínima hasta E3.

**No hagas**: código de negocio (ni esqueletos de casos de uso), issues de otras épicas, cambios en los ADRs. Si discrepas de un ADR, pregunta abierta.

**Al terminar**: commits Conventional Commits agrupados por tema, PR hacia `master` con Resumen, Verificación, Ficheros creados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso (E2). Sin merge.
