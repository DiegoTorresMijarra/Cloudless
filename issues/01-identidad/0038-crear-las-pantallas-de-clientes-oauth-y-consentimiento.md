---
id: 0038
titulo: Crear las pantallas de clientes OAuth y de consentimiento en la PWA
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0003, ADR-0008, ADR-0009]
depende_de: [0032, 0035]
estado: pendiente
---

## Contexto
El registro manual de clientes OAuth se hace desde la PWA del superadmin y los clientes de terceros requieren consentimiento del usuario. Mismo riesgo que 0032: el spike S2 puede cambiar el mecanismo ([Q16](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [identity.md §6.8](../../docs/modules/identity.md#68-registro-manual-de-clientes-oauth).

## Alcance
- `/admin/oauth-clients`: listado, alta (nombre, redirect URIs, scopes), edición y deshabilitado con confirmación; tras el alta se muestra el `client_id` con botón de copiar e instrucciones breves para configurarlo en un cliente MCP.
- `/consent`: muestra el nombre del cliente (escapado y truncado) y los scopes pedidos en lenguaje claro, indicando que el cliente **no** podrá compartir, administrar Nodos, emitir Tokens ni gestionar usuarios ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); botones aprobar y denegar.

## Fuera de alcance
- Configuración de tools y aprobaciones MCP, incluida la aprobación humana de acciones sensibles (E8).

## Criterios de aceptación
```gherkin
Escenario: registrar un cliente
  Dado el superadmin en /admin/oauth-clients
  Cuando registra "Claude Desktop" con http://127.0.0.1/callback
  Entonces ve su client_id y el cliente aparece en el listado

Escenario: consentimiento
  Dado un usuario autenticado y una solicitud de un cliente de terceros
  Cuando llega a /consent
  Entonces ve el nombre del cliente, los scopes y el aviso de que no podrá compartir, administrar, emitir Tokens ni gestionar usuarios; al aprobar vuelve al cliente con un código

Escenario: nombre de cliente malicioso
  Dado un cliente registrado con un nombre que contiene HTML o instrucciones
  Cuando se muestra el consentimiento
  Entonces el nombre aparece escapado y truncado, sin interpretar HTML

Escenario: un admin no ve la sección
  Dado un usuario con rol admin
  Cuando navega a /admin/oauth-clients
  Entonces se le redirige con aviso de permiso denegado

Escenario: redirect URI rechazada
  Dado el formulario de alta
  Cuando el servidor responde invalid_redirect_uri
  Entonces se marca el campo con el motivo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Escapado y truncado del nombre; formulario |
| E2E (Playwright) | Alta de cliente y flujo de consentimiento con un cliente OAuth de prueba |

## Notas de diseño
- **Tecnología de UI** (decisión del usuario para E5, [ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS y el Angular CDK, sin librería de componentes; si [0152](../05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md) ya existe, se usan sus componentes de `shared/ui`. El alcance de este issue no cambia.
- Escapado de nombres alineado con la defensa ante inyección de ADR-0009.
- **Cambio de E8** (2026-11-11, Q25, [ADR-0035](../../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)): `/consent` gana la selección de carpetas y acciones y muestra además el `client_id`, el dominio de la `redirect_uri` y quién registró el cliente; lo implementa [0293](../08-mcp/0293-pedir-el-alcance-en-la-pantalla-de-consentimiento.md) sobre esta pantalla ([pwa.md §16.3](../../docs/modules/pwa.md#163-consentimiento)).
- **Cambio de Q118** (decisión del usuario del 2026-11-11, [Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta): el alta de `/admin/oauth-clients` gana el tipo de cliente (público o confidencial); para un confidencial, el **secreto se muestra una sola vez** junto al `client_id`, con «Copiar» y el aviso de que no se volverá a mostrar, y el listado ofrece «Rotar secreto» (botón y rotación en [0310](../08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md)). El alta lo implementa [0309](../08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md) sobre esta pantalla ([pwa.md §16.6](../../docs/modules/pwa.md#166-clientes-oauth-confidenciales-q118)); los escenarios de este issue no cambian.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
