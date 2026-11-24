# ADR-0007: Autorización — árbol de nodos con ACL heredable

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
Hacen falta permisos por usuario, dispositivo y token sobre un árbol de carpetas y dispositivos, con herencia y posibilidad de override, más tres roles globales. Con CAS el motor S3 no conoce las rutas, así que no puede aplicar estos permisos.

## Opciones consideradas
1. **Motor propio en el dominio** (ACL en PostgreSQL).
2. OpenFGA / estilo Zanzibar (servicio externo).
3. Políticas IAM del motor S3 (no expresan el árbol lógico).

## Decisión
Opción 1, detrás de `IAuthorizationService`.
- **Acciones**: `read`, `write`, `delete`, `restore`, `move`, `history`, `share`, `admin`, `backup.manage`, `token.issue`.
- **Roles globales**:
  - `superadmin`: todo, siempre auditado.
  - `admin`: todo sobre sus espacios y usuarios asignados.
  - `user`: según ACL.
- **Grupos de usuarios (MVP)**: una ACE puede apuntar a un usuario o a un **grupo** (p. ej. "Familia"). Un usuario puede pertenecer a varios grupos. Gestionan los grupos el superadmin y los admin (sobre sus usuarios asignados).
- **ACE** `(nodo, principal, allow, deny)`, donde el principal es usuario o grupo. Resolución:
  1. Se busca el nodo más cercano (subiendo hacia la raíz) que tenga alguna ACE del usuario o de alguno de sus grupos.
  2. En ese nodo, si hay ACE del propio usuario, decide ella (lo individual sobrescribe a lo de grupo).
  3. Si solo hay ACEs de grupos, se unen sus `allow` y sus `deny`; `deny` gana.
- **Tokens**: permisos efectivos = scopes del token ∩ permisos del usuario propietario. Un token nunca supera a su dueño.
- **Dispositivos**: actúan como su usuario, limitados a su `DeviceRoot` y a los destinos de sus jobs.
- Algoritmo completo en [arquitectura §4](../research/03-arquitectura-propuesta.md#4-autorización).

## Consecuencias
- Positivas: sin servicios extra; testeable con tablas de verdad; el mismo motor sirve a REST y a MCP.
- Negativas: hay que cuidar la caché y el rendimiento en árboles grandes. Por eso se usa la tabla de clausura.
