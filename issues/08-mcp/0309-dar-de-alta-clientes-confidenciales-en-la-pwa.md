---
id: 0309
titulo: Dar de alta clientes OAuth confidenciales en la PWA con el secreto mostrado una vez
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0027]
depende_de: [0038, 0308]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): la pantalla de clientes OAuth del superadmin ([0038](../01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md)) permite elegir el tipo de cliente, y muestra el secreto de un confidencial una sola vez. Servidor en [0308](0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md). El botón «Rotar secreto» pasa a [0310](0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md) junto con la rotación del servidor (revisión del PR #19, N11). Ver [pwa.md §16.6](../../docs/modules/pwa.md#166-clientes-oauth-confidenciales-q118).

## Alcance
- Selector «Tipo de cliente» en el alta de `/admin/oauth-clients` (público por defecto) con la explicación de cada tipo; aviso local de *loopback* no admitido en los confidenciales.
- Panel de `client_id` y secreto con «Copiar» y el aviso de que no se volverá a mostrar; el secreto no se guarda en el *store*.
- Tipo y fecha del secreto (`secretRotatedAt`) en el listado; la regla de *loopback* también al editar las `redirectUris` de un confidencial.
- Mensajes de `client_type_immutable` e `invalid_redirect_uri` con su `reason`.

## Fuera de alcance
- El servidor (0308). La rotación y su botón (0310). Consentimiento (0293).

## Criterios de aceptación
```gherkin
Escenario: alta de un confidencial
  Dado el superadmin en /admin/oauth-clients
  Cuando registra "claude.ai" como confidencial con https://claude.ai/api/mcp/auth_callback
  Entonces ve el client_id y el secreto con «Copiar» y el aviso de que no se volverá a mostrar; al cerrar el panel el secreto desaparece de memoria

Escenario: editar un confidencial con loopback
  Dado un cliente confidencial en el listado
  Cuando edita sus redirect URIs y añade http://localhost:8080/cb
  Entonces el campo muestra que un cliente confidencial necesita https y, si el servidor responde invalid_redirect_uri, se marca con su reason

Escenario: loopback en un confidencial
  Cuando elige «Confidencial» y escribe http://127.0.0.1/callback
  Entonces el campo muestra que un cliente confidencial necesita https y no se envía

Escenario: permiso denegado: un admin
  Dado un usuario con rol admin
  Cuando navega a /admin/oauth-clients
  Entonces se le redirige con aviso de permiso denegado, como en 0038

Escenario: alta pública sin cambios
  Cuando registra un cliente sin cambiar el tipo
  Entonces se crea público y solo ve el client_id, como en 0038
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formulario con los dos tipos, validación de *loopback*, limpieza del secreto |
| E2E (Playwright + axe) | Alta confidencial, secreto una vez y edición con *loopback*, en tema claro y oscuro |

## Notas de diseño
- Tailwind y el CDK (ADR-0027); reutiliza el panel de secreto de los Tokens (0037) si ya existe.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
