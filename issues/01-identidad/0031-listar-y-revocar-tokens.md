---
id: 0031
titulo: Listar y revocar Tokens propios y de los usuarios gestionados
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0007]
depende_de: [0026, 0030]
estado: pendiente
---

## Contexto
Complementa 0030 con la consulta y la revocación de Tokens. La revocación tiene efecto inmediato. Ver [identity.md §6.7 y §10.6](../../docs/modules/identity.md#106-tokens).

## Alcance
- `ListTokens` (`GET /api/tokens?ownerId=&includeRevoked=`): sin secreto ni hash; incluye prefijo, scopes, fechas y `lastUsedAt`.
- `RevokeToken` (`POST /api/tokens/{id}/revoke`): propietario; `superadmin` sobre cualquiera; `admin` sobre Tokens de usuarios `user`.
- `ITokenStore.RevokeAllByOwnerAsync` (lo usará 0033).
- Evento `TokenRevoked`; auditoría `identity.token.revoked`.

## Fuera de alcance
- Edición de scopes (un Token no se modifica: se revoca y se emite otro, decisión local). Pantalla (0037).

## Criterios de aceptación
```gherkin
Escenario: listar los propios Tokens
  Dado "diego" con un Token vigente y uno revocado
  Cuando llama a GET /api/tokens
  Entonces obtiene el vigente sin el secreto ni el hash; con includeRevoked=true obtiene ambos

Escenario: revocar un Token propio
  Dado un Token vigente de "diego"
  Cuando "diego" lo revoca
  Entonces responde 204, la siguiente petición con ese Token recibe 401 y se audita identity.token.revoked

Escenario: un admin consulta los Tokens de un user
  Dado un admin y "lucia" (rol user) con Tokens
  Cuando llama a GET /api/tokens?ownerId={lucia}
  Entonces obtiene los Tokens de "lucia"

Escenario: un user consulta Tokens ajenos
  Dado "lucia" (rol user)
  Cuando llama a GET /api/tokens?ownerId={diego}
  Entonces responde 403 user_not_manageable y se audita identity.access.denied

Escenario: revocar un Token ajeno sin permiso
  Dado "lucia" (rol user) y un Token de "diego"
  Cuando llama a POST /api/tokens/{id}/revoke
  Entonces responde 404 token_not_found y el Token sigue vigente

Escenario: revocar dos veces
  Dado un Token revocado
  Cuando se revoca de nuevo
  Entonces responde 409 token_already_revoked
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos por rol con fakes, evento y auditoría |
| Integración | Revocación inmediata por HTTP con PostgreSQL; la respuesta de listado no contiene secretos |

## Notas de diseño
- Mismo criterio que en Dispositivos: 404 para un `user` sin permiso, 403 `user_not_manageable` para un admin sobre usuarios no gestionables.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
