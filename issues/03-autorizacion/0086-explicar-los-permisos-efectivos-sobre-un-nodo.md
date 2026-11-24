---
id: 0086
titulo: Explicar los permisos efectivos de un principal sobre un Nodo
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007]
depende_de: [0078, 0085]
estado: pendiente
---

## Contexto
Decisión del usuario: un endpoint «explicar» devuelve las acciones efectivas y de qué ACE y Nodo vienen (o por qué se deniegan); lo usa quien tenga `share` o `admin` en el Nodo y la PWA lo mostrará (E5). Con permisos explícitos y override total por Nodo (authorization.md §5.3), es la herramienta para entender la ACL. Ver [authorization.md §7.7](../../docs/modules/authorization.md#77-explicar-permisos-efectivos).

## Alcance
- `ExplainPermissions` y `GET /api/nodes/{id}/permissions?principalType=user|group&principalId=` (sin parámetros: el propio actor; sesión interactiva). Respuesta de §7.7 con `basis`, `inheritanceCutAt`, `decidingNodeId`, `decidedBy`, `decidingEntries` y, por acción, `allowed` y `reason` (`owner`, `superadmin`, `admin_assignment`, `privileged`, `allowed_by_ace`, `denied_by_ace`, `not_granted_by_ace`, `no_ace`). Reutiliza la traza de `AccessEvaluator.EvaluateAll` (0075).
- Permiso: `share` o `admin` sobre el Nodo (`403 node_action_denied`). Errores `400 invalid_principal_type` (Token, Dispositivo u otro), `404 principal_not_found`, `404 node_not_found`.
- `GetMyPermissions` y `GET /api/nodes/{id}/permissions/mine` (cualquier principal, con sus filtros de Token y Dispositivo): `{actions}`.
- Interfaz **nueva** `IAuthorizationQueries` en `Authorization.Contracts` con `GetEffectiveActionsAsync` (y la firma de `AuthorizeManyAsync`, que implementa 0094), implementada por la misma clase que `IAuthorizationService`, que **no cambia** (sin métodos por defecto de interfaz: no se meten lógica en `Contracts` ni se rompen los dobles de NSubstitute/Moq).
- **Visibilidad** (§7.7): superadmin, propietario y admin asignado ven todo; un actor con base `Acl` ve `basis: "privileged"` (razón `privileged`) en lugar de `superadmin`/`admin_assignment` y no ve id ni nombre del Nodo decisor ni del Nodo de corte si no tiene `read` sobre ellos (`decidingNodeId` e `inheritanceCutAt` a null; `inheritanceCut: true` sigue indicando que hubo corte). Las lecturas del superadmin en Espacios ajenos auditan `authorization.superadmin.access`.

## Fuera de alcance
- Pantalla (E5). Explicación de un Token (E8, si se pide).

## Criterios de aceptación
```gherkin
Escenario: explicar el acceso de un miembro de grupo
  Dado una ACE de "Familia" con Allow = read e history en "Fotos" y "pablo" en "Familia"
  Cuando "lucia" llama a GET /api/nodes/{id}/permissions?principalType=user&principalId={pablo} sobre "Fotos/2026"
  Entonces obtiene basis acl, decidingNodeId "Fotos", decidedBy groups, read y history con allowed_by_ace y write con not_granted_by_ace

Escenario: explicar un corte de herencia
  Dado "Privado" marcada «sin herencia» sin ACE de "pablo"
  Cuando "lucia" pide la explicación de "pablo" sobre "Privado/notas.txt"
  Entonces obtiene inheritanceCutAt "Privado" y todas las acciones con no_ace

Escenario: explicar a la propietaria
  Dado una ACE de "lucia" con Deny = read en "Fotos"
  Cuando "lucia" pide su propia explicación sobre "Fotos"
  Entonces obtiene basis owner y todas las acciones con allowed true

Escenario: un actor sin privilegios no distingue al admin asignado
  Dado "pablo" con share en "Fotos" y "marta" admin asignada al Espacio "Lucía"
  Cuando "pablo" pide la explicación de "marta" sobre "Fotos"
  Entonces obtiene basis privileged y todas las acciones con la razón privileged

Escenario: permiso denegado sin share ni admin
  Dado "pablo" con Allow = read en "Fotos"
  Cuando llama a GET /api/nodes/{id}/permissions sobre "Fotos"
  Entonces responde 403 node_action_denied y se audita authorization.access.denied

Escenario: principal que no admite ACE o inexistente
  Dado "lucia"
  Cuando pide la explicación con principalType token, o con un principalId de usuario que no existe
  Entonces responde 400 invalid_principal_type o 404 principal_not_found

Escenario: mis permisos con un Token
  Dado un Token de "lucia" con ScopeNodeIds ["Fotos"] y ScopeActions read
  Cuando llama a GET /api/nodes/{id}/permissions/mine sobre "Fotos" y sobre "Docs"
  Entonces obtiene ["read"] en "Fotos" y una lista vacía en "Docs"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | La explicación coincide acción por acción con `AuthorizeAsync` para el mismo principal (propiedad sobre entradas aleatorias); grupo como principal |
| Integración | Endpoints con PostgreSQL y las situaciones de las tablas B, C y D |

## Notas de diseño
- `permissions/mine` no exige permiso y devuelve lista vacía sin acceso; un Nodo inexistente sigue dando `404 node_not_found` (mismo nivel de revelación que E2).

- **Nota de cambio (E6, decisión del usuario U1, 2026-11-09)**: `GET /api/nodes/{id}/permissions/mine` deja de admitir una Sesión `Device` (`403 session_kind_not_allowed`, issue [0217](../06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md)); sigue valiendo para Sesiones `Pwa`, Tokens y Sesiones `OAuthClient`. Ver [authorization.md §15](../../docs/modules/authorization.md#15-ampliaciones-de-e6).
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: `GET …/permissions/mine` sin ningún permiso responde `404 node_not_found` en lugar de la lista vacía (la nota de diseño de arriba queda superada), y `GET …/permissions` sin `read` también; «permiso denegado sin share ni admin» (con `read`) no cambia. «Mis permisos con un Token» (lista vacía en «Docs») pasa a `404 node_not_found` si el Token no tiene ningún permiso sobre ese Nodo. Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
