---
id: 0310
titulo: Rotar sin solape el secreto de los clientes OAuth confidenciales, con su botón en la PWA
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0027]
depende_de: [0308, 0309]
estado: pendiente
---

## Contexto
Sale de dividir [0308](0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md) en la revisión del PR #19 (N11). Decisión del usuario del 2026-11-11 (D3): la rotación del secreto de un cliente confidencial es **sin solape**: el secreto anterior deja de valer al instante. Incluye el botón «Rotar secreto» de la pantalla de clientes de [0309](0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md), para no dejar una dependencia hacia un número mayor. Ver [identity.md §15.9](../../docs/modules/identity.md#159-clientes-oauth-confidenciales-q118) y [pwa.md §16.6](../../docs/modules/pwa.md#166-clientes-oauth-confidenciales-q118).

## Alcance
- Caso de uso `RotateOAuthClientSecret` y `POST /api/admin/oauth-clients/{clientId}/secret` (solo `superadmin` en Sesión `Pwa`): genera un secreto `dc_cs_…` nuevo, lo pasa a `OpenIddictApplicationManager.UpdateAsync(application, secret)` (sustituye el hash), revoca todas las Sesiones del cliente y conserva las concesiones; `200 {clientSecret, rotatedAt}` con `no-store`; actualiza `secretRotatedAt`.
- Errores `404 client_not_found`, `409 client_is_first_party`, `409 client_not_confidential`, `409 client_disabled`.
- Auditoría `identity.oauth_client.secret_rotated`.
- PWA: «Rotar secreto» en el listado de `/admin/oauth-clients` con la confirmación de pwa.md §16.6 y el panel del secreto nuevo, que no se guarda en el *store*.

## Fuera de alcance
- Rotación con periodo de solape (descartada por el usuario, D3).

## Criterios de aceptación
```gherkin
Escenario: rotar el secreto
  Dado un cliente confidencial con Sesiones activas y concesiones
  Cuando el superadmin rota el secreto
  Entonces responde 200 con un secreto nuevo, el anterior da invalid_client al instante, las Sesiones del cliente quedan revocadas, las concesiones siguen y se audita identity.oauth_client.secret_rotated

Escenario: el usuario vuelve sin repetir el consentimiento
  Dado "ana" con una concesión vigente con ese cliente
  Cuando el cliente, ya con el secreto nuevo, vuelve a autorizarse
  Entonces obtiene una Sesión nueva sin pasar por /consent

Escenario: rotar un cliente que no es confidencial
  Cuando el superadmin rota el secreto de un cliente público, de devicecloud-pwa o de un cliente deshabilitado
  Entonces responde 409 client_not_confidential, 409 client_is_first_party o 409 client_disabled

Escenario: permiso denegado: admin o credencial sin Sesión Pwa
  Dado un admin en su Sesión Pwa, o una API key del superadmin
  Cuando llama a POST /api/admin/oauth-clients/{clientId}/secret
  Entonces responde 403 (interactive_session_required para la API key) y se audita identity.access.denied

Escenario: botón en la PWA
  Dado el superadmin en /admin/oauth-clients
  Cuando pulsa «Rotar secreto» en un confidencial y confirma
  Entonces ve el secreto nuevo una vez con «Copiar», la fecha de rotación se actualiza y al cerrar el panel el secreto desaparece de memoria
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Rotación y errores con fakes |
| Integración | Rotación con Sesiones vivas con OpenIddict y PostgreSQL; secreto fuera de logs y auditoría |
| E2E (Playwright + axe) | Botón y panel, en tema claro y oscuro |

## Notas de diseño
- Sin solape: decisión del usuario D3 (identity.md §15.9 explica por qué OpenIddict lo favorece).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
