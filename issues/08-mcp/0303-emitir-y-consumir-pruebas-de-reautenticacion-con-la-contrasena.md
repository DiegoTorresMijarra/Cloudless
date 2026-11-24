---
id: 0303
titulo: Emitir y consumir pruebas de reautenticación con la contraseña, con el bloqueo de E1
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0037, ADR-0008, ADR-0025]
depende_de: [0011, 0023, 0024, 0027]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q117](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11), registrada en [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md): aprobar `set_acl`, `issue_token`, `manage_user`, `configure_replication` (cuando exista) y, por decisión del usuario del 2026-11-11 (D1), crear y editar Jobs pide la contraseña otra vez; el usuario confirmó el mecanismo (D2). Este issue es la parte de Identity: verificar la contraseña de una Sesión `Pwa` con las reglas del inicio de sesión y emitir una **prueba de reautenticación** de un solo uso, que Approvals consume en [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md). Ver [identity.md §15.10](../../docs/modules/identity.md#1510-reautenticación-para-aprobar-q117).

## Alcance
- Tabla `ReauthenticationProof` (esquema `identity`, migración, índice único por `ProofHash`) y puerto `IReauthenticationProofRepository` (alta, consumo condicional, lectura del motivo).
- Caso de uso `Reauthenticate` y endpoint `POST /api/auth/reauthenticate` `{password, purpose: "approval", targetId}` → `200 {reauthProof, expiresAt}` con `Cache-Control: no-store`; solo Sesión `Pwa` autenticada con `Authorization: Bearer` (la cookie `__Host-dc.auth` no lo autentica, N9).
- Prueba con el prefijo `dc_rp_` (N6), que el componente de redacción por prefijo de 0011 trata como los demás secretos (lo define 0011 desde la auditoría de coherencia del 2026-11-24, I2).
- Verificación de la contraseña con el mismo verificador Argon2id, los mismos contadores de fallos y el mismo bloqueo que `AuthenticatePassword` (0023, 0027), con rehash si cambian los parámetros. Sin 0073, el bloqueo es **solo por cuenta**; con 0073 y `AccountAndSourceAddress`, por cuenta y por par cuenta-dirección (N10).
- Contrato `IReauthenticationVerifier.ConsumeAsync(principal, purpose, targetId, proof)` en `Identity.Contracts`: **una** actualización condicional con `ProofHash`, `UserId`, `SessionId`, `Purpose`, `TargetId`, `ConsumedAt IS NULL` y `ExpiresAt > ahora` en el `WHERE`; el motivo del rechazo se calcula con una lectura posterior **solo si no se actualizó ninguna fila** (B1, identity.md §15.10).
- Ajuste `Identity:Reauthentication:ProofLifetime` (5 min, 1–15 min, validado al arrancar).
- Auditoría `identity.reauthentication.succeeded`, `.failed` y `.proof_rejected` (agregada), e `identity.user.locked` al bloquear.

## Fuera de alcance
- Exigir la prueba al aprobar (0304) y el campo de contraseña de la PWA (0306).
- Purga diaria de las pruebas y partición propia del límite de peticiones ([0311](0311-purgar-las-pruebas-de-reautenticacion-y-limitar-su-emision.md), sale de este issue en la revisión del PR #19, N11).
- Segundo factor (evolución futura, ADR-0037).
- *Step-up* de OIDC (`prompt=login`, `max_age`): descartado en ADR-0037.

## Criterios de aceptación
```gherkin
Escenario: obtener una prueba
  Dado "ana" con una Sesión Pwa
  Cuando envía POST /api/auth/reauthenticate con su contraseña, purpose "approval" y el id de una solicitud
  Entonces responde 200 con reauthProof que empieza por dc_rp_ y expiresAt a 5 minutos, con Cache-Control no-store, se guarda solo el SHA-256 de la prueba y se audita identity.reauthentication.succeeded

Escenario: la cookie de autorización no autentica el endpoint
  Dado un navegador con la cookie __Host-dc.auth de "ana" y sin cabecera Authorization
  Cuando envía POST /api/auth/reauthenticate con la contraseña correcta
  Entonces responde 401, no se verifica la contraseña ni se emite prueba

Escenario: una prueba presentada para otra solicitud no se gasta
  Dado una prueba de "ana" emitida en su Sesión S para la solicitud A
  Cuando Approvals llama a ConsumeAsync con "approval" y la solicitud B
  Entonces devuelve Invalid(other_target), la fila no cambia, y después ConsumeAsync con la solicitud A devuelve Valid

Escenario: sin 0073 el bloqueo es solo por cuenta
  Dado LockoutScope Account
  Cuando "ana" falla 5 veces la reautenticación desde dos direcciones distintas
  Entonces la cuenta queda bloqueada para cualquier dirección

Escenario: contraseña incorrecta cuenta para el bloqueo
  Dado "ana" con 4 fallos de contraseña recientes
  Cuando reautentica con una contraseña incorrecta
  Entonces responde 400 invalid_current_password, la cuenta queda bloqueada, se auditan identity.reauthentication.failed e identity.user.locked, y un inicio de sesión posterior con la contraseña buena falla mientras dure el bloqueo

Escenario: cuenta bloqueada
  Dado la cuenta de "ana" bloqueada
  Cuando reautentica con la contraseña correcta
  Entonces responde 403 account_locked con retryAfterSeconds, no se verifica la contraseña ni se emite prueba

Escenario: permiso denegado: credencial que no es una Sesión Pwa
  Dado un Token de IA, una Sesión OAuthClient o una Sesión Device de "ana"
  Cuando llama a POST /api/auth/reauthenticate
  Entonces el Token y la Sesión OAuthClient reciben 403 interactive_session_required, la Sesión Device 403 session_kind_not_allowed, y se audita identity.access.denied

Escenario: consumir una prueba válida
  Dado una prueba de "ana" emitida en su Sesión S para la solicitud A
  Cuando Approvals llama a ConsumeAsync con el principal de "ana" en S, "approval" y A
  Entonces devuelve Valid y la prueba queda consumida

Escenario: la prueba vale una sola vez
  Dado la misma prueba ya consumida
  Cuando se vuelve a presentar, también desde dos peticiones a la vez
  Entonces solo una devuelve Valid y las demás Invalid(consumed), auditado identity.reauthentication.proof_rejected

Escenario: prueba caducada, de otra Sesión o de otra solicitud
  Cuando se presenta pasados 5 minutos, desde otra Sesión Pwa de "ana", con la solicitud B o con un valor inventado
  Entonces devuelve Invalid(expired), Invalid(other_session), Invalid(other_target) o Invalid(unknown) y no se consume

Escenario: la prueba no viaja a los logs
  Cuando se emite y se consume una prueba
  Entonces ni la contraseña ni la prueba aparecen en los logs ni en la auditoría
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas de la prueba (caducidad, propósito, objetivo, un solo uso) |
| Aplicación | `Reauthenticate` con fakes: acierto, fallo, bloqueo, tipo de Sesión; `ConsumeAsync` con cada `reason` |
| Integración | Endpoint con PostgreSQL; consumo concurrente real; prueba para otra solicitud que sigue valiendo; bloqueo compartido con el inicio de sesión; cookie sin `Authorization` → `401`; logs sin secretos |

## Notas de diseño
- Depende de 0011 (revisión del PR #19, N6; **decisión del agente**): el criterio «la prueba no aparece en los logs» se apoya en la convención y el filtro de secretos de los logs estructurados de 0011, que no tiene dependencias; 0039 (pruebas de seguridad de E1) no hace falta, porque este issue trae su propio test de logs.
- `targetId` no se comprueba al emitir: lo comprueba Approvals al consumir (decisión local, identity.md §15.10).
- `403 account_locked` para un usuario ya autenticado es decisión local: no hay enumeración que evitar.
- La prueba se presenta en el cuerpo de la aprobación, nunca en la URL.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
