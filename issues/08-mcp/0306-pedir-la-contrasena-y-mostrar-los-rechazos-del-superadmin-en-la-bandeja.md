---
id: 0306
titulo: Pedir la contraseña al aprobar operaciones sensibles y mostrar los rechazos del superadmin en la bandeja
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0037, ADR-0036, ADR-0027]
depende_de: [0292, 0304, 0305]
estado: pendiente
---

## Contexto
Dos resoluciones del usuario (2026-11-11) sobre la misma pantalla, la bandeja de aprobaciones de [0292](0292-crear-la-bandeja-de-aprobaciones-en-la-pwa.md): [Q117](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), aprobar una operación sensible (y, por D1 de la revisión del PR #19, crear o editar un Job) pide la contraseña ([ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)); y [Q113](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), el superadmin puede rechazar solicitudes ajenas y el dueño lo ve en su bandeja. Ver [pwa.md §16.2](../../docs/modules/pwa.md#162-bandeja-de-aprobaciones).

## Alcance
- Diálogo de aprobación con campo de contraseña cuando el detalle trae `requiresReauthentication`: `POST /api/auth/reauthenticate` y después `POST …/approve` con `reauthProof`; contraseña y prueba solo en el componente, borradas al cerrar.
- Mensajes de `invalid_current_password`, `account_locked`, `reauthentication_required` y `reauthentication_invalid` (pwa.md §16.5).
- «Rechazar» del superadmin en el detalle de una solicitud ajena (`canReject`), con su diálogo.
- Aviso del dueño: banda «El superadmin rechazó N solicitudes de tus IA», marca en la lista, texto en el detalle, `acknowledge` al abrirlo y contador de la navegación que suma `rejectedBySuperadmin`.

## Fuera de alcance
- Web Push (E9). La lógica del servidor (0303–0305).

## Criterios de aceptación
```gherkin
Escenario: aprobar issue_token con la contraseña
  Dado "ana" en el detalle de una solicitud issue_token
  Cuando marca «Entiendo lo que se va a hacer», escribe su contraseña y pulsa «Aprobar»
  Entonces la PWA pide la prueba, aprueba con ella, muestra el secreto una vez y el campo de contraseña queda vacío

Escenario: contraseña incorrecta
  Cuando el servidor responde 400 invalid_current_password
  Entonces el campo muestra «Contraseña incorrecta», no se llama a approve y la solicitud sigue pendiente

Escenario: cuenta bloqueada
  Cuando el servidor responde 403 account_locked
  Entonces la PWA muestra el aviso con los minutos de espera y cierra el diálogo

Escenario: aprobación no sensible
  Dado una solicitud de delete_node o de delete_backup_job
  Cuando "ana" la aprueba
  Entonces el diálogo no pide contraseña

Escenario: crear un Job pide la contraseña
  Dado una solicitud de create_backup_job (decisión del usuario D1, 2026-11-11)
  Cuando "ana" abre el diálogo de aprobación
  Entonces el diálogo pide la contraseña y, con la correcta, el Job se crea y la solicitud aparece como hecha

Escenario: prueba rechazada por el servidor
  Cuando approve responde 403 reauthentication_invalid
  Entonces la PWA vacía el campo, muestra «Vuelve a escribir tu contraseña para aprobar» y no da la solicitud por aprobada

Escenario: la aprobación falla después de gastar la prueba
  Dado que la PWA obtuvo una prueba válida
  Cuando approve responde 409 approval_not_pending, 409 approval_stale o 412 approval_version_mismatch
  Entonces la PWA descarta la prueba, recarga el detalle y, si la solicitud sigue pendiente, el siguiente «Aprobar» vuelve a pedir la contraseña

Escenario: el superadmin rechaza una ajena
  Dado el superadmin en el detalle de una solicitud de "luis"
  Cuando pulsa «Rechazar» y confirma
  Entonces la solicitud aparece como rechazada y sigue sin botón «Aprobar»

Escenario: el dueño ve el rechazo del superadmin
  Dado una solicitud de "ana" rechazada por el superadmin
  Cuando "ana" abre la PWA
  Entonces el contador la incluye, /approvals muestra la banda de aviso y, al abrir el detalle, ve «Rechazada por el superadmin» y el aviso desaparece

Escenario: permiso denegado: un user no ve «Rechazar» en lo ajeno
  Dado "ana" con rol user
  Cuando intenta abrir una solicitud de "luis"
  Entonces ve «No encontrada» y ningún botón

Escenario: la contraseña no se guarda
  Cuando "ana" cierra el diálogo tras escribir la contraseña
  Entonces ni la contraseña ni la prueba están en el store, en sessionStorage ni en localStorage
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Diálogo con y sin contraseña, limpieza de la contraseña y la prueba, mensajes, aviso |
| E2E (Playwright + axe) | Aprobación sensible y de Job con contraseña, contraseña incorrecta, prueba rechazada, fallo tras gastar la prueba, rechazo del superadmin y aviso al dueño, en tema claro y oscuro |

## Notas de diseño
- Tailwind y el CDK (ADR-0027); textos en el fichero de traducción. Se agrupan Q113 y Q117 porque cambian el mismo diálogo y la misma bandeja.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
