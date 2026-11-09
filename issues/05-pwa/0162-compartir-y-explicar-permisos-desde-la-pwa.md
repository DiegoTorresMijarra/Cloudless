---
id: 0162
titulo: Compartir un Nodo y explicar sus permisos desde la PWA
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0023, ADR-0027]
depende_de: [0084, 0085, 0086, 0087, 0154]
estado: pendiente
---

## Contexto
E3 dejó la API de la ACL con plantillas, `share` limitado, marca «sin herencia», explicación de permisos y directorio de principales (0084–0087); el diálogo de compartir y la explicación son de E5. Sin enlaces públicos en el MVP: solo ACL a usuarios y grupos (decisión del usuario). Ver [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta) y [authorization.md §10.1](../../docs/modules/authorization.md#101-acl-de-un-nodo).

## Alcance
- Diálogo «Compartir» (`share` o `admin`): ACEs propias y heredadas (`GET /api/nodes/{id}/acl`, con el Nodo de origen solo si es legible), plantillas Lector, Editor y Gestor traducidas, edición de `allow` y `deny` por acción, alta con el selector de usuarios y grupos (`GET /api/directory/principals`), quitar ACE, interruptor «sin herencia» (`PUT …/acl/inheritance`), todo con `If-Match` y recarga ante `412`.
- Pestaña «¿Por qué?» con `GET /api/nodes/{id}/permissions?principalType=&principalId=`: acciones con su motivo, Nodo decisor y corte de herencia (con lo que la respuesta oculte cuando el actor no puede leer).
- Mensajes de `share_exceeds_own_permissions`, `ace_affects_self`, `principal_not_active`, `acl_too_large` y `acl_version_mismatch`.
- Avisos al conceder `move` (consecuencia de Q54 y de mover entre Espacios; con la **decisión del usuario en [Q87](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)**, resuelta, 2026-11-07, sacar algo de su Espacio exige `move` **y `delete`**; textos: decisión local):
  - ACE que concede `move` y `delete` (como las plantillas Editor y Gestor): «Quien pueda mover y borrar también podrá llevárselo a otro Espacio en el que pueda escribir».
  - ACE que concede `move` sin `delete`: «Podrá reorganizarlo dentro de este Espacio, pero no sacarlo a otro».

## Fuera de alcance
- Enlaces públicos (fuera del MVP). Grupos y asignaciones (0095).

## Criterios de aceptación
```gherkin
Escenario: compartir con un grupo con una plantilla
  Dado "lucia" propietaria de "Viajes" y el grupo "Familia"
  Cuando abre Compartir, busca "Fam", elige "Familia" con la plantilla Lector y guarda
  Entonces la ACE aparece en la lista y "pablo", miembro de "Familia", ve "Viajes" en /shared

Escenario: explicar por qué alguien no puede escribir
  Dado una ACE de "Familia" con Allow = read en "Viajes"
  Cuando "lucia" abre "¿Por qué?" para "pablo"
  Entonces ve write como no permitida con el motivo "no lo concede la ACE" y el Nodo decisor "Viajes"

Escenario: error, edición concurrente
  Dado el diálogo abierto en dos pestañas
  Cuando la primera guarda un cambio y después la segunda guarda otro
  Entonces la segunda ve "Otra persona lo cambió; revisa los datos", la ACL se recarga y su cambio sigue en el formulario

Escenario: permiso denegado, conceder más de lo que se tiene
  Dado "pablo" con share y read (sin write) sobre "Fotos"
  Cuando intenta conceder write a "ana"
  Entonces ve el mensaje de share_exceeds_own_permissions y la ACE no cambia

Escenario: permiso denegado, una ACE sobre uno mismo
  Dado "pablo" con share sobre "Fotos"
  Cuando intenta editar su propia ACE
  Entonces la PWA no lo ofrece y, si se fuerza por la API, ve el mensaje de ace_affects_self

Escenario: aviso al conceder move con y sin delete
  Dado "lucia" propietaria de "Viajes" en el diálogo de compartir con "pablo"
  Cuando elige la plantilla Editor, y después quita delete y deja move
  Entonces primero ve "Quien pueda mover y borrar también podrá llevárselo a otro Espacio en el que pueda escribir" y después "Podrá reorganizarlo dentro de este Espacio, pero no sacarlo a otro"

Escenario: permiso denegado, move sin delete en la explicación
  Dado "lucia" que guarda para "pablo" una ACE con read, write y move (sin delete) sobre "Viajes"
  Cuando abre "¿Por qué?" para "pablo"
  Entonces ve move como permitida y delete como no permitida con el motivo "no lo concede la ACE", y el aviso del diálogo dice que podrá reorganizarlo pero no sacarlo a otro Espacio (el 403 del movimiento lo prueban 0143 y 0155)

Escenario: accesibilidad del diálogo
  Dado el diálogo de compartir
  Cuando se recorre con el teclado, incluidas las casillas de allow y deny
  Entonces todas tienen etiqueta accesible y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Plantillas y casillas, selector de principales con espera, presentación de la explicación |
| E2E (Playwright) | Los escenarios contra el servidor en contenedores |

## Notas de diseño
- Los nombres de usuarios y grupos se muestran siempre por interpolación (escapada).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
