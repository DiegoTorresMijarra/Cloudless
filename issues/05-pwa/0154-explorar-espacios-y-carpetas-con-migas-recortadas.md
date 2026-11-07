---
id: 0154
titulo: Explorar Espacios y carpetas con migas recortadas, miniaturas y «Compartido conmigo»
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0007, ADR-0017]
depende_de: [0066, 0087, 0139, 0153]
estado: pendiente
---

## Contexto
El explorador es la pantalla central de E5. Con [Q55](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta (0139), el servidor ya filtra los hijos y recorta las migas; a lo compartido en Espacios ajenos se llega por «Compartido conmigo» (0087). Ver [pwa.md §4](../../docs/modules/pwa.md#4-explorador).

## Alcance
- `/files`: tarjetas de los Espacios visibles con uso y cuota (el personal primero) y entrada «Compartido conmigo».
- `/files/:nodeId`: lista virtual con icono o miniatura S (pedida con `Authorization`, mostrada como objeto local y revocada al salir), nombre, tamaño y fecha; carga incremental por cursor que sigue pidiendo mientras haya `nextCursor` y la pantalla no esté llena; selección múltiple con teclado y toque largo.
- Migas de `GET /api/nodes/{id}`: tramos `{hidden: true}` como «…» sin enlace; «subir un nivel» lleva a «Compartido conmigo» si `parentId` es null.
- Acciones visibles según `GET /api/nodes/{id}/permissions/mine` de la carpeta y, al abrir el menú, del elemento (las acciones en sí llegan en 0155–0162).
- `/shared`: lista de `GET /api/me/shared` con `via` y acciones.

## Fuera de alcance
- Crear, renombrar, mover y papelera (0155). Búsqueda (0156). Vista previa y descargas (0157). Subidas (0158, 0159).

## Criterios de aceptación
```gherkin
Escenario: navegar por un Espacio
  Dado "lucia" con el Espacio "Lucía" que contiene "Viajes/2024" con 3 fotos JPEG con miniatura
  Cuando abre /files, entra en "Lucía", después en "Viajes" y en "2024"
  Entonces ve las miniaturas, las migas "Lucía › Viajes › 2024" y axe no informa de infracciones serious ni critical

Escenario: carpeta grande con lista virtual
  Dado una carpeta con 2000 ficheros
  Cuando "lucia" la abre y baja hasta el final
  Entonces se cargan por páginas y el DOM nunca tiene más de unas decenas de filas

Escenario: compartido conmigo y migas recortadas
  Dado "pablo" con read en "Lucía/Viajes/2024" por una ACE y sin read en "Lucía" ni en "Viajes"
  Cuando abre /shared y entra en "2024"
  Entonces las migas muestran "… › 2024" sin los nombres "Lucía" ni "Viajes", y "subir un nivel" lleva a /shared

Escenario: los hijos sin read no aparecen
  Dado "pablo" con read en "Familia" y Deny = read en "Familia/Privado"
  Cuando abre "Familia"
  Entonces no ve "Privado"

Escenario: error, carpeta que ya no existe
  Dado "lucia" en /files/{id} de una carpeta que otra sesión envía a la papelera y purga
  Cuando refresca
  Entonces ve "No existe o no tienes acceso" y vuelve al nivel anterior visible

Escenario: permiso denegado por URL directa
  Dado "pablo" sin ningún permiso sobre "Lucía/Privado"
  Cuando navega a /files/{Privado}
  Entonces ve "No existe o no tienes acceso", el mismo texto que con un id inexistente

Escenario: miniatura no disponible
  Dado un fichero HEIC sin miniatura (status unsupported)
  Cuando se lista su carpeta
  Entonces aparece el icono genérico
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | *Store* del explorador (paginación con páginas incompletas), migas con tramos ocultos, revocación de los objetos locales de las miniaturas |
| E2E (Playwright) | Los escenarios con datos creados por la API; axe en `/files`, una carpeta y `/shared`, en móvil y escritorio |

## Notas de diseño
- Sin pedir permisos de cada hijo al listar (decisión local, pwa.md §2.3).
- Orden por nombre del servidor; ordenar por otra columna solo reordena lo cargado (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
