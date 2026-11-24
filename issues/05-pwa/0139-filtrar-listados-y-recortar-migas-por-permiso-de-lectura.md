---
id: 0139
titulo: Filtrar los listados y recortar las migas por permiso de lectura, con 404 en lecturas sin acceso (Q55)
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0023, ADR-0025]
depende_de: [0052, 0057, 0061, 0066, 0094]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q55](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): **filtrar y recortar**. El servidor oculta en los listados los hijos sin `read` y las migas muestran «…» hasta el primer antepasado legible; a lo compartido se llega por «Compartido conmigo» (0087). Hasta E3, `ListChildren` mostraba todos los hijos y las migas, todos los nombres (authorization.md §5.3). Además, una lectura sin acceso respondía `403`, lo que revela que el Nodo existe. Ver [storage.md §12.2](../../docs/modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55).

## Alcance
- `ListChildren` filtrado con `IAuthorizationQueries.AuthorizeManyAsync`, con el atajo por base (`Owner`, `Superadmin`, `AdminAssignment`) y la paginación con `ListFilterMaxScan` (páginas incompletas con `nextCursor`).
- `GetNode`: `path` con `{hidden: true}` por tramo de antepasados sin `read`; `parentId` null si el padre no es legible.
- `ListTrash`: `originalPath` recortado con la misma regla.
- **Regla del `404`** ([Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: confirmada) en los endpoints de Nodos, contenido, miniaturas, Versiones y papelera: si se deniega la acción y el principal no tiene `read` sobre el Nodo, `404 node_not_found` (o `404 version_not_found`); con `read`, `403 node_action_denied`. `GET /api/spaces/{id}` sin `read` en la raíz → `404 space_not_found`. Implementada en un solo punto (el traductor de denegaciones de `DeviceCloud.Api` para Storage), con una segunda autorización de `read` solo cuando hay denegación. La auditoría `storage.access.denied` no cambia.
- Ajuste de configuración `Storage:ListFilterMaxScan` (5000).
- **Cursores opacos** (revisión del PR #12, B1): el cursor de `ListChildren` y de la papelera se cifra y autentica con `IDataProtector` (propósito por ruta, usuario, Nodo o Espacio de la consulta y caducidad `Storage:Cursor:Lifetime`, 1 h); `400 invalid_cursor` si está manipulado, es de otro usuario o de otra consulta, o caducó. El traductor común lo usa también la búsqueda (0140).
- **Regla del `404` en todas las rutas con `nodeId`** (revisión del PR #12, N4; [storage.md §12.2](../../docs/modules/storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55) y [authorization.md §14.2 bis](../../docs/modules/authorization.md#142-bis-regla-del-404-en-las-rutas-de-authorization-revisión-del-pr-12-n4)): `GET …/permissions/mine` sin ningún permiso, el `parentId` destino de `PATCH /api/nodes/{id}`, `GET …/acl` y sus mutaciones y `GET …/permissions` responden `404 node_not_found` cuando no hay `read`.
- Actualizar los escenarios de 0052, 0057, 0061, 0066, 0084, 0085 y 0086 que esperan `403` en lecturas de Nodos sin `read` (pasan a `404`; con `read` siguen en `403`). Cada uno lleva una «Nota de cambio (E5, Q90)» que indica cuáles. Actualiza esos tests en el mismo PR y dilo en la descripción.

## Fuera de alcance
- Búsqueda (0140), ZIP (0142), consulta de rutas para subir (0145). Pantallas (0154). Medición (0176).

## Criterios de aceptación
```gherkin
Escenario: los hijos sin read no aparecen
  Dado la carpeta "Familia" con "Fotos", "Privado" y "Recetas", y "pablo" con una ACE Allow = read en "Familia" y Deny = read en "Privado"
  Cuando "pablo" llama a GET /api/nodes/{Familia}/children
  Entonces obtiene "Fotos" y "Recetas" y no "Privado"

Escenario: el propietario ve todo sin evaluación por hijo
  Dado "lucia", propietaria del Espacio, y una ACE Deny = read de "lucia" en "Privado"
  Cuando "lucia" lista "Familia"
  Entonces ve los tres hijos (inmune a deny) y el contador de evaluaciones por hijo del test es 0

Escenario: migas recortadas
  Dado "pablo" con read en "Lucía/Viajes/2024" (ACE en "2024") y sin read en "Lucía" ni en "Viajes"
  Cuando llama a GET /api/nodes/{2024}
  Entonces path es [{hidden: true}, {id: 2024, name: "2024"}] y parentId es null

Escenario: página incompleta por el filtrado
  Dado una carpeta con 300 hijos de los que "pablo" solo puede leer los 5 últimos por nombre y limit = 100
  Cuando pide la primera página
  Entonces recibe menos de 100 elementos con nextCursor y, siguiendo el cursor, acaba recibiendo exactamente los 5

Escenario: papelera con la ruta original recortada
  Dado "pablo" con read en "Viajes/2024" y no en "Viajes", y un fichero de "2024" enviado a la papelera
  Cuando llama a GET /api/spaces/{id}/trash
  Entonces la entrada aparece con originalPath que no contiene el nombre "Viajes"

Escenario: permiso denegado sin read responde 404
  Dado "pablo" sin ningún permiso sobre "Privado"
  Cuando llama a GET /api/nodes/{Privado}, a GET /api/nodes/{Privado}/children y a DELETE /api/nodes/{Privado}
  Entonces las tres responden 404 node_not_found, igual que con un id inexistente, y se audita storage.access.denied

Escenario: permiso denegado con read responde 403
  Dado "pablo" con Allow = read y sin delete sobre "Recetas"
  Cuando llama a DELETE /api/nodes/{Recetas}
  Entonces responde 403 node_action_denied

Escenario: el cursor no contiene el nombre de un hijo oculto
  Dado una carpeta en la que el último hijo examinado de la primera página es "Privado-2024", oculto para "pablo"
  Cuando "pablo" recibe la primera página y se decodifica el cursor (base64 y cualquier otra codificación evidente)
  Entonces el cursor no contiene "Privado-2024" ni "PRIVADO-2024", y sigue funcionando para pedir la página siguiente

Escenario: error, cursor manipulado o de otro usuario
  Dado un cursor válido de "pablo"
  Cuando se cambia un carácter, o lo usa "lucia" en la misma carpeta
  Entonces responde 400 invalid_cursor

Escenario: permiso denegado sin read en permissions/mine y en el destino de un movimiento
  Dado "pablo" sin ningún permiso sobre "Lucía/Privado"
  Cuando llama a GET /api/nodes/{Privado}/permissions/mine y a PATCH /api/nodes/{su-carpeta} con parentId = Privado
  Entonces las dos responden 404 node_not_found, igual que con un id inexistente

Escenario: miniaturas y rutas de Authorization sin read responden 404 y con read 403
  Dado "pablo" sin ningún permiso sobre "Privado" y con Allow = read (sin share) sobre "Recetas"
  Cuando llama a GET /api/nodes/{id}/thumbnail, GET y PUT /api/nodes/{id}/acl…, PUT /api/nodes/{id}/acl/inheritance y GET /api/nodes/{id}/permissions sobre "Privado" y sobre "Recetas"
  Entonces sobre "Privado" todas responden 404 node_not_found y sobre "Recetas" responden 403 node_action_denied

Escenario: error, un Token fuera de su subárbol
  Dado un Token de "lucia" con scope "Lucía/Viajes" y read
  Cuando lista la raíz del Espacio "Lucía"
  Entonces responde 404 node_not_found (fuera de su alcance y sin read)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Filtrado con fakes de `IAuthorizationQueries`; atajo por base; recorte de migas (tabla: antepasados legibles e ilegibles alternados); regla del `404` |
| Integración | Los escenarios con PostgreSQL y la autorización real de E3: ACE `deny`, marca «sin herencia», grupos, Token, Dispositivo, superadmin (auditado) y admin asignado; paginación con cursor hasta el final |

## Notas de diseño
- El formato `{hidden: true}` y el atajo por base son decisiones locales (storage.md §12.2).
- La respuesta nunca dice cuántos hijos se ocultaron.

- **Nota de cambio (E6, decisión del usuario U1, 2026-11-09)**: con el issue [0217](../06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md), una Sesión `Device` ya no lista Nodos por la API REST (`403 session_kind_not_allowed`); las pruebas de integración de este issue con un Dispositivo pasan a comprobar el filtrado con el principal de forma Dispositivo en el caso de uso (el que usan las fachadas) y el rechazo en la ruta. Ver [storage.md §13.1](../../docs/modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
