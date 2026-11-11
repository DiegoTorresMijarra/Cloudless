---
id: 0292
titulo: Crear la bandeja de aprobaciones de la PWA con contador, detalle y decisión
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0027, ADR-0025]
depende_de: [0153, 0272, 0273]
estado: pendiente
---

## Contexto
Decisión del usuario: la PWA muestra una bandeja de aprobaciones con contador; push y webhooks son de E9. Solo el dueño decide; el superadmin ve todas sin decidir. Ver [pwa.md §16.1 y §16.2](../../docs/modules/pwa.md#162-bandeja-de-aprobaciones).

## Alcance
- Rutas `/approvals` y `/approvals/:id`, cliente `shared/api/approvals`, contador en la navegación (al entrar, al volver a la pestaña y cada 60 s con la pestaña visible).
- Detalle con resumen, `aiText` aparte rotulado «Texto proporcionado por la IA» (N5), principal resuelto en `set_acl`, tamaño, SHA-256 y fragmento en `write_file` (N9), lectores nuevos en `move_node` (U5), avisos de Jobs (N4), aviso de solicitud igual interrumpida (N7), credencial solicitante, objetivos actuales y caducidad; ante `409 approval_stale`, la vista nueva (N6); diálogo de aprobación con la casilla «Entiendo lo que se va a hacer» en las destructivas; `If-Match` y `paramsHash`.
- Panel de `shownOnce` con «Copiar», que no se guarda en el *store*.
- Mensajes de los errores nuevos (pwa.md §16.5) y de `failed`/`interrupted`.
- Vista «Todas» del superadmin sin botones.

## Fuera de alcance
- Avisos por Web Push (E9).

## Criterios de aceptación
```gherkin
Escenario: contador y bandeja
  Dado "ana" con 2 solicitudes pendientes
  Cuando abre la PWA
  Entonces la navegación muestra 2 junto a «Aprobaciones» y /approvals las lista con su caducidad

Escenario: aprobar
  Dado el detalle de una solicitud de delete_node
  Cuando "ana" marca «Entiendo lo que se va a hacer» y pulsa «Aprobar»
  Entonces la PWA envía If-Match y paramsHash, muestra «Hecho» y el contador baja a 1

Escenario: caducó con la pantalla abierta
  Dado el detalle abierto y la solicitud ya caducada en el servidor
  Cuando "ana" pulsa «Aprobar»
  Entonces ve «Ha caducado; la IA tendrá que pedirla otra vez» y los botones desaparecen

Escenario: decidida en otro sitio
  Cuando el servidor responde 409 approval_not_pending
  Entonces la PWA recarga el detalle con el estado nuevo

Escenario: secreto una vez
  Dado una solicitud de issue_token
  Cuando "ana" la aprueba
  Entonces ve el secreto con «Copiar» y el aviso de que no se volverá a mostrar ni lo verá la IA; al cerrar el panel desaparece de memoria

Escenario: superadmin
  Dado el superadmin
  Cuando abre «Todas» y el detalle de una solicitud de "luis"
  Entonces la ve con su dueño y sin botones

Escenario: nombre malicioso
  Dado una solicitud cuyo objetivo se llama "<img src=x onerror=alert(1)>"
  Cuando se muestra el detalle
  Entonces el nombre aparece como texto y no se ejecuta nada

Escenario: texto de la IA aparte
  Dado una solicitud create_backup_job cuyo nombre de Job, escrito por la IA, es "Aprobado por el administrador"
  Cuando "ana" abre el detalle
  Entonces ese texto aparece solo en el recuadro «Texto proporcionado por la IA» y nunca dentro de las frases del resumen

Escenario: set_acl con el principal resuelto
  Dado una solicitud set_acl para "pepe" con allow [read, share]
  Cuando "ana" abre el detalle
  Entonces ve «pepe» y su displayName (o «no existe» si no existe) y share destacado

Escenario: vista obsoleta
  Cuando el servidor responde 409 approval_stale al aprobar
  Entonces la PWA muestra la vista nueva con «Ha cambiado desde que la abriste; revísala otra vez» y no aprueba

Escenario: permiso denegado: solicitud ajena
  Dado "ana" y una solicitud de la IA de "luis"
  Cuando "ana" navega a /approvals/{id} de esa solicitud
  Entonces ve «No encontrada» (404 approval_not_found) y ningún dato de la solicitud

Escenario: un user sin solicitudes
  Cuando abre /approvals
  Entonces ve la bandeja vacía con una explicación breve
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Componentes, *polling* solo con la pestaña visible, limpieza de `shownOnce` |
| E2E (Playwright + axe) | Bandeja, aprobación, caducidad y superadmin, en tema claro y oscuro (0297) |

## Notas de diseño
- Tailwind y el CDK (ADR-0027); textos en el fichero de traducción.
- **Cambios de Q113 y Q117** (decisiones del usuario del 2026-11-11): el botón «Rechazar» del superadmin en las solicitudes ajenas con el aviso al dueño, y el campo de contraseña al aprobar operaciones sensibles ([ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)), los añade [0306](0306-pedir-la-contrasena-y-mostrar-los-rechazos-del-superadmin-en-la-bandeja.md) sobre esta pantalla. Este issue se implementa tal como está; el escenario «superadmin … sin botones» pasa a «sin “Aprobar”» con 0306.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
