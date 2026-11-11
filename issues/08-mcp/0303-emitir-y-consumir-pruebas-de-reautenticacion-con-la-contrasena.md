---
id: 0303
titulo: Emitir y consumir pruebas de reautenticación con la contraseña, con el bloqueo de E1
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0037, ADR-0008, ADR-0025]
depende_de: [0023, 0024, 0027]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q117](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11), registrada en [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md): aprobar `set_acl`, `issue_token`, `manage_user` (y `configure_replication` cuando exista) pide la contraseña otra vez. Este issue es la parte de Identity: verificar la contraseña de una Sesión `Pwa` con las reglas del inicio de sesión y emitir una **prueba de reautenticación** de un solo uso, que Approvals consume en [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md). Ver [identity.md §15.10](../../docs/modules/identity.md#1510-reautenticación-para-aprobar-q117).

## Alcance
- Tabla `ReauthenticationProof` (esquema `identity`, migración) y puerto `IReauthenticationProofRepository` (alta, consumo condicional, purga).
- Caso de uso `Reauthenticate` y endpoint `POST /api/auth/reauthenticate` `{password, purpose: "approval", targetId}` → `200 {reauthProof, expiresAt}` con `Cache-Control: no-store`; solo Sesión `Pwa`.
- Verificación de la contraseña con el mismo verificador Argon2id, los mismos contadores de fallos y el mismo bloqueo que `AuthenticatePassword` (0023, 0027; por cuenta y dirección si 0073 está activo), con rehash si cambian los parámetros.
- Contrato `IReauthenticationVerifier.ConsumeAsync(principal, purpose, targetId, proof)` en `Identity.Contracts`, con una única actualización condicional.
- Ajuste `Identity:Reauthentication:ProofLifetime` (5 min, 1–15 min, validado al arrancar).
- Límite de peticiones: el del inicio de sesión, en una partición propia.
- Purga diaria de las pruebas caducadas hace más de 24 h (trabajo de `DeviceCloud.Jobs`).
- Auditoría `identity.reauthentication.succeeded`, `.failed` y `.proof_rejected` (agregada), e `identity.user.locked` al bloquear.

## Fuera de alcance
- Exigir la prueba al aprobar (0304) y el campo de contraseña de la PWA (0306).
- Segundo factor (evolución futura, ADR-0037).
- *Step-up* de OIDC (`prompt=login`, `max_age`): descartado en ADR-0037.

## Criterios de aceptación
```gherkin
Escenario: obtener una prueba
  Dado "ana" con una Sesión Pwa
  Cuando envía POST /api/auth/reauthenticate con su contraseña, purpose "approval" y el id de una solicitud
  Entonces responde 200 con reauthProof y expiresAt a 5 minutos, con Cache-Control no-store, se guarda solo el SHA-256 de la prueba y se audita identity.reauthentication.succeeded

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
  Entonces responde 403 interactive_session_required y se audita identity.access.denied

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

Escenario: límite de peticiones
  Dado 10 reautenticaciones en un minuto desde la misma dirección
  Cuando llega la undécima
  Entonces responde 429 con Retry-After
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas de la prueba (caducidad, propósito, objetivo, un solo uso) |
| Aplicación | `Reauthenticate` con fakes: acierto, fallo, bloqueo, tipo de Sesión; `ConsumeAsync` con cada `reason` |
| Integración | Endpoint con PostgreSQL; consumo concurrente real; bloqueo compartido con el inicio de sesión; límite de peticiones; logs sin secretos |

## Notas de diseño
- `targetId` no se comprueba al emitir: lo comprueba Approvals al consumir (decisión local, identity.md §15.10).
- `403 account_locked` para un usuario ya autenticado es decisión local: no hay enumeración que evitar.
- La prueba se presenta en el cuerpo de la aprobación, nunca en la URL.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
