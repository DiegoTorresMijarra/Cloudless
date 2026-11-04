---
id: 0096
titulo: Verificar la cobertura de auditoría de Authorization y el cierre del riesgo aceptado de E2
epica: E3 Autorización
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0017]
depende_de: [0080, 0081, 0082, 0084, 0085, 0086, 0087, 0088, 0090, 0091]
estado: pendiente
---

## Contexto
Cierre de E3. Cada issue audita lo suyo; este comprueba el conjunto con la política del usuario (mutaciones, todas las denegaciones agregadas, accesos privilegiados; lecturas normales no) y que el riesgo aceptado de E2 ([Q37](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): un `admin` veía los Espacios de cualquier `user` sin auditoría) queda cerrado. Ver [authorization.md §8.2](../../docs/modules/authorization.md#82-catálogo-de-auditoría-de-authorization).

## Alcance
- Test de integración que recorre todos los endpoints mutadores de authorization.md §10 y comprueba su acción de `AuthorizationAuditActions` con principal, `NodeId`/`SpaceId`/`TargetId` y resultado.
- Para cada endpoint **propio de Authorization** de §10.1–§10.4 que exige un permiso (todos salvo `GET /api/nodes/{id}/permissions/mine`, que no deniega, y las rutas de Identity y Storage de §10.5, cuya auditoría cubren 0039, 0071 y los issues 0080–0082), un `403` y su `authorization.access.denied` (agregado si se repite). Reloj `TimeProvider` falso para que las ventanas de agregación sean deterministas.
- Lecturas normales (`GET /api/nodes/{id}` de la propietaria, `GET /api/me/shared`) no escriben auditoría.
- Riesgo de E2: un admin sin asignación recibe `403 node_action_denied` en todos los endpoints de Nodos de un Espacio ajeno; con asignación, accede y queda `authorization.admin.access` agregado.
- Test de arquitectura: toda constante de `AuthorizationAuditActions` se usa en algún caso de uso o manejador.
- Ningún `Details` contiene secretos ni contenido de ficheros.

## Fuera de alcance
- Cobertura de auditoría de Storage (0071) e Identity (0039), salvo los cambios de E3 en ellas.

## Criterios de aceptación
```gherkin
Escenario: cada mutación se audita
  Dado la lista de endpoints mutadores de authorization.md §10
  Cuando se invoca cada uno con éxito
  Entonces existe exactamente una entrada con la acción del catálogo correspondiente

Escenario: permiso denegado en cada endpoint
  Dado un principal sin permiso y un TimeProvider falso detenido dentro de una misma ventana
  Cuando llama tres veces seguidas a cada endpoint propio de Authorization de authorization.md §10.1 a §10.4, salvo permissions/mine
  Entonces cada endpoint responde 403 y deja una entrada authorization.access.denied con RepeatCount 3

Escenario: riesgo de E2 cerrado
  Dado "marta" con rol admin sin asignación al Espacio "Lucía"
  Cuando recorre los endpoints de Nodos de Storage sobre "Lucía"
  Entonces todos responden 403 node_action_denied

Escenario: acceso del admin asignado auditado
  Dado "marta" con el Espacio "Lucía" asignado y un TimeProvider falso
  Cuando lee cinco veces "Fotos" y una vez "Docs" dentro de la misma ventana
  Entonces existen dos entradas authorization.admin.access, una con RepeatCount 5 y NodeId "Fotos" y otra con RepeatCount 1 y NodeId "Docs"

Escenario: las lecturas normales no se auditan
  Dado "lucia", propietaria
  Cuando lee "Fotos" y llama a GET /api/me/shared
  Entonces no se escribe ninguna entrada nueva
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Recorrido de endpoints con PostgreSQL y aserciones sobre `audit.audit_entries` |
| Arquitectura | Sin constantes de auditoría huérfanas |

## Notas de diseño
- Las denegaciones de `AuthorizeAsync` las sigue auditando el llamante (`storage.access.denied`); este issue no exige `authorization.access.denied` para ellas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
