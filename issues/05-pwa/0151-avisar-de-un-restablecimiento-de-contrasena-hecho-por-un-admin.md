---
id: 0151
titulo: Avisar al usuario de un restablecimiento de contraseña hecho por un admin y exponer su actividad de seguridad (Q62)
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0023]
depende_de: [0027, 0040]
estado: pendiente
---

## Contexto
[Q62](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) aceptó que un admin pueda restablecer la contraseña de un usuario que tiene asignado y entrar como él; la mitigación es avisar al usuario. Decisión del usuario para E5: tras el primer inicio de sesión después de un restablecimiento hecho por un admin, aviso con quién y cuándo hasta que el usuario lo marca como leído; también en «Mi cuenta», en la actividad reciente de seguridad. Ver [identity.md §12.1](../../docs/modules/identity.md#121-aviso-de-restablecimiento-por-un-admin-q62).

## Alcance
- Tabla `identity.PasswordResetNotice` y migración; alta en la misma transacción que `AcceptInvitation` cuando la Invitación es `PasswordReset` y la generó otro usuario o el comando de recuperación (0040).
- `GET /api/me/security-notices`, `POST /api/me/security-notices/{id}/acknowledge` (idempotente) y `GET /api/me/security-activity` (identity.md §12.1), solo Sesión `Pwa`.
- Auditoría `identity.security_notice.acknowledged`.

## Fuera de alcance
- Pantallas (0172). Notificaciones por Web Push (E9).

## Criterios de aceptación
```gherkin
Escenario: aviso tras un restablecimiento de un admin
  Dado "marta" (admin) que genera un enlace de restablecimiento para "pablo" el día D
  Cuando "pablo" acepta el enlace, inicia sesión y llama a GET /api/me/security-notices
  Entonces obtiene un aviso password_reset_by_admin con issuedBy "marta", issuedAt D y acceptedAt

Escenario: marcar como leído
  Dado ese aviso
  Cuando "pablo" llama a POST /api/me/security-notices/{id}/acknowledge dos veces
  Entonces las dos responden 204, el aviso deja de aparecer, se audita identity.security_notice.acknowledged una vez y sigue en GET /api/me/security-activity con acknowledgedAt

Escenario: recuperación fuera de banda
  Dado el comando identity recover sobre el superadmin "diego"
  Cuando "diego" acepta el enlace e inicia sesión
  Entonces su aviso tiene issuedBy null

Escenario: el admin desactivado sigue identificado
  Dado el aviso de "pablo" emitido por "marta" y "marta" desactivada después
  Cuando "pablo" consulta su actividad de seguridad
  Entonces issuedBy sigue siendo "marta"

Escenario: error, aviso de otro usuario
  Dado el aviso de "pablo"
  Cuando "lucia" intenta marcarlo como leído
  Entonces responde 404 notice_not_found

Escenario: permiso denegado a un Token
  Dado un Token de "pablo"
  Cuando llama a GET /api/me/security-notices
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Alta del aviso solo en `PasswordReset` de otro emisor; idempotencia; permisos |
| Integración | Los escenarios con el flujo completo de Invitación y login de E1 |

## Notas de diseño
- Límite conocido aceptado en Q62: si el admin usa él mismo el enlace, puede marcar el aviso; el restablecimiento sigue en la actividad y en la auditoría (identity.md §12.1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
