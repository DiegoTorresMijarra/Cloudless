---
id: 0359
titulo: Catalogar las tablas con secretos de cada módulo y excluirlas del volcado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0008, ADR-0038]
depende_de: [0022, 0270, 0313, 0350]
estado: pendiente
---

## Contexto
Decisión del usuario (Q28): el volcado excluye las claves de OpenIddict y el anillo de Data Protection; en el disco no queda ningún secreto. La clasificación de cada tabla está en [ADR-0042](../../docs/adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md).

## Alcance
- `IDumpExclusionContribution` en `Replication.Contracts` y las contribuciones de Identity (anillo, claves de OpenIddict, `oidc_tokens`, `oidc_authorizations`, `DeviceLinkCode`, `ReauthenticationProof`), Notifications (`VapidKey`, `WebPushSubscription`, `WebhookChannel`) y Approvals (`ConfirmationNonce`).
- Catálogo agregado en el Host (`IDumpExclusionCatalog`) con los nombres reales de esquema y tabla de EF Core.
- **Test de catálogo**: recorre los modelos de EF Core de todos los módulos y falla si una columna con nombre de secreto (`*Protected`, `*Secret*`, `*Key*`, `*Hash`, `*Nonce`, `*Token*`) no está en una tabla excluida ni en la lista de incluidas con justificación (`UserCredential.Secret`, `Token.SecretHash`, `Invitation.TokenHash`, `oidc_applications`), o si una exclusión apunta a una tabla que no existe.

## Fuera de alcance
- Ejecutar `pg_dump` (0363).

## Criterios de aceptación
```gherkin
Escenario: catálogo completo
  Dados los modelos de todos los módulos
  Cuando corre el test de catálogo
  Entonces toda columna con nombre de secreto está clasificada

Escenario: secreto nuevo sin clasificar
  Dado un módulo que añade la columna "ApiKeyProtected" en una tabla incluida
  Cuando corre el test de catálogo
  Entonces falla nombrando la tabla y la columna

Escenario: error, exclusión huérfana
  Dada una exclusión de una tabla renombrada
  Cuando corre el test
  Entonces falla

Escenario: permiso denegado, el anillo nunca se incluye
  Cuando se calcula la lista de exclusiones
  Entonces contiene siempre el anillo de Data Protection y las claves de OpenIddict, y no se pueden quitar por configuración
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Test de catálogo con los modelos de EF Core reales |
| Unidad | Agregación de contribuciones y nombres de tablas |

## Notas de diseño
- `UserCredential` incluida es provisional ([Q127](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): si el usuario decide excluirla, basta con moverla a la lista de exclusiones y añadir un paso de reinicio que pida a todos restablecer la contraseña.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
