# ADR-0025: Control total del superadmin solo en Sesiones `Pwa`

- Estado: Aceptado
- Fecha: 2026-11-06
- Precisa la regla 1.2 de [ADR-0023](0023-precisiones-de-e3-al-modelo-de-autorizacion.md) (y el rol `superadmin` de [ADR-0007](0007-modelo-autorizacion-arbol-acl.md)), que pasa a valer solo en Sesiones `Pwa`; el resto sigue vigente

## Contexto y problema
[ADR-0007](0007-modelo-autorizacion-arbol-acl.md) da al `superadmin` todos los permisos. [ADR-0023](0023-precisiones-de-e3-al-modelo-de-autorizacion.md) fija el orden de evaluación: primero los filtros por tipo de principal; después el `superadmin` («permitido, auditado en Espacios ajenos»); después el propietario, el admin asignado y la ACL. Para el admin asignado, ADR-0023 limita su base a las Sesiones interactivas `Pwa`: un Token, una Sesión `OAuthClient` o un Dispositivo del admin se evalúan con la propiedad, la ACL y sus scopes.

El `superadmin` no tenía esa limitación. Superados los filtros, sus Tokens, Sesiones `OAuthClient` y Dispositivos conservaban la base `Superadmin`: un Token de IA del superadmin con un scope amplio veía los Espacios de todos los usuarios, aunque sin acciones sensibles. Es la pregunta [Q70](../research/04-handoff-especificador.md#preguntas-abiertas), que el usuario ha resuelto (2026-11-06).

## Opciones consideradas
- **A.** Mantener la asimetría: el superadmin decide el scope de sus Tokens.
- **B. Limitar el control total del superadmin a sus Sesiones `Pwa`**, igual que la base del admin asignado.

## Decisión
**Opción B.** En el orden de evaluación de ADR-0023 (regla 1), el paso del `superadmin` solo se aplica cuando el principal es el **usuario superadmin en una Sesión `Pwa`**. Un Token, una Sesión `OAuthClient` o un Dispositivo del superadmin pasan los filtros por tipo de principal y después se evalúan con la **propiedad** del Espacio, la **ACL** y sus **scopes**, como los de cualquier usuario. No auditan `storage.superadmin.access`, porque no ejercen acceso privilegiado.

Las operaciones de gestión que ya exigían una sesión interactiva (usuarios, roles, clientes OAuth, asignaciones, auditoría) no cambian.

## Consecuencias
- Positivas:
  - Una credencial de larga duración o delegada a una IA no da acceso a los Espacios de todos los usuarios: el riesgo de un Token o un Dispositivo robados del superadmin es el de cualquier usuario con esas ACEs.
  - Mismo modelo para el admin y el superadmin: el acceso privilegiado solo existe en una sesión interactiva de la PWA y siempre se audita.
- Negativas:
  - Si el superadmin quiere que un Token, un cliente de IA o un Dispositivo suyo lea o escriba en un Espacio ajeno, necesita una ACE en ese Espacio (o ser su propietario), y una ACE que lo afecte no se la puede poner él mismo (ADR-0023, regla 5): se la tiene que dar el propietario o el admin asignado.
  - Los Jobs de un Dispositivo del superadmin solo pueden escribir donde su usuario tenga los permisos por propiedad o ACL.
- Implementación: [authorization.md §5.1 y §5.2](../modules/authorization.md#51-pasos) e issues [0075](../../issues/03-autorizacion/0075-resolver-permisos-efectivos-en-el-dominio-con-tabla-de-verdad.md), [0077](../../issues/03-autorizacion/0077-sustituir-la-politica-provisional-por-la-resolucion-con-acl-heredable.md), [0078](../../issues/03-autorizacion/0078-aplicar-los-limites-de-tokens-dispositivos-y-clientes-oauth.md) y [0092](../../issues/03-autorizacion/0092-probar-el-contrato-de-iauthorizationservice-y-sus-propiedades.md).
