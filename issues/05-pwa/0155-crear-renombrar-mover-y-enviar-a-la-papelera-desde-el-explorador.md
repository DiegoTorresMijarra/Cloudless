---
id: 0155
titulo: Crear carpetas, renombrar, mover (también entre Espacios) y enviar a la papelera desde el explorador
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0007, ADR-0021, ADR-0023]
depende_de: [0143, 0154]
estado: pendiente
---

## Contexto
Operaciones del árbol desde el explorador sobre la API de E2 (0052, 0053, 0061) y el movimiento entre Espacios de E5 ([Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), 0143). Ver [pwa.md §4](../../docs/modules/pwa.md#4-explorador).

## Alcance
- «Nueva carpeta» (`write`), «Renombrar» (`move`) y «Enviar a la papelera» (`delete`) sobre uno o varios elementos, con los mensajes de `name_conflict`, `invalid_name`, `node_in_trash` y `root_node_immutable`.
- **Selector de carpeta** de `shared/ui` (diálogo con los Espacios y las carpetas en las que el usuario tiene `write`, navegable con teclado), que reutilizan 0169 y 0163. Al mover, no ofrece como destino un `DeviceRoot` (ni lo que contiene) de otro Espacio (decisión del usuario D4, 2026-11-07), y si `permissions/mine` del elemento no incluye `delete`, solo ofrece destinos de su mismo Espacio (decisión del usuario en [Q87](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): mover a otro Espacio exige `move` y `delete`; ocultarlos es decisión local, pwa.md §4).
- «Mover» con el selector; si el destino está en otro Espacio, aviso previo y tratamiento de `409 confirmation_required` (`affectedVersions`, `affectedTrashedNodes`, «Mover igualmente»), `507 quota_exceeded`, `409 device_root_cross_space_move`, `409 move_too_large`, `409 purge_in_progress`, `403 move_requires_superadmin` y `403 node_action_denied` («No tienes permiso para sacar este contenido de su Espacio»).
- Arrastrar elementos a una carpeta de la lista o de las migas como atajo de mover (CDK `DragDrop`), con alternativa por teclado (menú «Mover a…»).

## Fuera de alcance
- Papelera como pantalla (0161). Subidas (0158).

## Criterios de aceptación
```gherkin
Escenario: crear y renombrar
  Dado "lucia" en "Lucía/Docs"
  Cuando crea la carpeta "Facturas" y la renombra a "Facturas 2024"
  Entonces aparece con el nombre nuevo sin recargar la página

Escenario: mover a otro Espacio con confirmación
  Dado "lucia" propietaria de "Lucía" y de "Fotos familia" (sin versionado) y "Lucía/Viajes" con Versiones anteriores
  Cuando mueve "Viajes" a "Fotos familia"
  Entonces ve el aviso de cambio de Espacio y después el diálogo con el número de Versiones afectadas; al confirmar, "Viajes" aparece en "Fotos familia"

Escenario: error, no cabe en el destino
  Dado "Fotos familia" sin espacio suficiente
  Cuando "lucia" mueve "Viajes" allí
  Entonces ve "No cabe en el Espacio destino: faltan X" y "Viajes" sigue en su sitio

Escenario: error, nombre en conflicto
  Dado "Docs" con "a.txt" y "b.txt"
  Cuando "lucia" renombra "b.txt" a "A.TXT"
  Entonces ve el mensaje de name_conflict y el nombre no cambia

Escenario: permiso denegado, blanqueo de un admin
  Dado "marta" (admin) con "Viajes Pablo" asignado y propietaria de "Marta"
  Cuando mueve una carpeta de "Viajes Pablo" a "Marta"
  Entonces ve "Solo el superadmin puede mover este contenido a ese Espacio"

Escenario: permiso denegado, mover a otro Espacio sin delete
  Dado "pablo" con read, write y move (sin delete) en "Lucía/Viajes" y propietario de "Pablo"
  Cuando abre "Mover a…" sobre "Viajes"
  Entonces el selector solo ofrece carpetas de "Lucía", y si fuerza el movimiento a "Pablo" con la API recibe 403 node_action_denied y la PWA muestra "No tienes permiso para sacar este contenido de su Espacio"

Escenario: permiso denegado, acciones ocultas sin permiso
  Dado "pablo" con solo read en "Lucía/Docs"
  Cuando abre el menú de un fichero
  Entonces no ve Renombrar, Mover ni Enviar a la papelera, y una llamada directa a la API responde 403

Escenario: mover con el teclado
  Dado "lucia" en "Docs" usando solo el teclado
  Cuando abre el menú de "a.txt", elige "Mover a…", navega en el selector hasta "Archivo" y confirma
  Entonces "a.txt" se mueve y axe no informa de infracciones en el selector
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Tratamiento de cada respuesta del movimiento; selector de carpeta |
| E2E (Playwright) | Los escenarios contra el servidor en contenedores; axe en el selector y en los diálogos |

## Notas de diseño
- Mover varios elementos son varias peticiones; la PWA muestra el resultado de cada una y no deshace las que funcionaron (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
