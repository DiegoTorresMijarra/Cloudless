---
id: 0095
titulo: Crear las pantallas de grupos y de asignaciones de admin en la PWA
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0003, ADR-0017]
depende_de: [0036, 0079, 0083]
estado: pendiente
---

## Contexto
El panel de administración es visible por rol desde cualquier dispositivo (requisitos). Los grupos y las asignaciones de admin son administración de usuarios, que ya tiene pantallas en E1 (0036); por eso sus pantallas son de E3. El diálogo de compartir de un Nodo, la explicación de permisos y el visor de auditoría cuelgan del explorador y de la administración general, que son de **E5**: no se hacen aquí.

## Alcance
- En la sección de administración de 0036, dos pantallas mínimas:
  - **Grupos** (superadmin y admin): listado, alta, renombrado, borrado (con la confirmación de `aceCount`), detalle con miembros, añadir y quitar miembros. Un admin solo ve los grupos que gestiona y solo puede añadir sus usuarios asignados; nadie puede añadirse a sí mismo (la PWA no lo ofrece y muestra el error `cannot_add_self`, [Q61](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
  - **Asignaciones** (solo superadmin): en el detalle de un usuario `admin`, sus Espacios y usuarios asignados con su origen; asignar y quitar. Los Espacios que cuentan por su propietario (`origin: owner_assigned`, [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) se muestran aparte, con el usuario por el que llegan y sin botón de quitar (se quitan quitando la asignación de ese usuario). Si el superadmin intenta quitar la asignación explícita de un Espacio que el admin sigue alcanzando por su propietario, la API responde `409 space_reachable_via_user` con `viaUserId` y la pantalla lo explica: «Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, {usuario}. Quita primero esa asignación» (decisión del usuario en la revisión del PR #8). En los grupos, la PWA tampoco ofrece quitarse a uno mismo (`cannot_remove_self`, Q68). Un admin ve sus propias asignaciones (`GET /api/me/assignments`) en solo lectura.
- Mensajes para `403 group_not_manageable`, `403 user_not_manageable`, `409 group_name_taken`, `409 confirmation_required`, `409 not_an_admin` y `409 target_not_assignable`.
- Visibilidad por rol: un `user` no ve las entradas de menú.

## Fuera de alcance
- Diálogo de compartir, plantillas, explicación de permisos, «compartido conmigo» y visor de auditoría (E5).

## Criterios de aceptación
```gherkin
Escenario: el superadmin crea un grupo y añade miembros
  Dado el superadmin en la pantalla de grupos
  Cuando crea "Familia" y añade a "pablo"
  Entonces el grupo aparece con un miembro

Escenario: el superadmin asigna un Espacio a un admin
  Dado el superadmin en el detalle de "marta" (admin)
  Cuando le asigna el Espacio "Lucía"
  Entonces aparece en sus asignaciones con origen manual

Escenario: un admin solo ve lo suyo
  Dado "marta" (admin) con el grupo "Primos" y "pablo" asignado
  Cuando abre la pantalla de grupos
  Entonces ve "Primos" y no "Familia", y el selector de miembros solo ofrece a "pablo"

Escenario: permiso denegado a un user
  Dado "pablo" con rol user
  Cuando navega a la ruta de grupos
  Entonces la PWA no muestra la pantalla y la API responde 403 si la llama

Escenario: borrar un grupo con ACEs
  Dado el grupo "Familia" con ACEs
  Cuando el superadmin lo borra
  Entonces la PWA pide confirmación indicando el número de ACEs y lo borra solo si se confirma

Escenario: quitar un Espacio que el admin alcanza por su propietario
  Dado "marta" con el Espacio "Viajes" asignado explícitamente y su propietario "pablo" también asignado
  Cuando el superadmin pulsa quitar en "Viajes"
  Entonces la PWA muestra el mensaje de space_reachable_via_user con el nombre de "pablo" y la asignación sigue en la lista
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Angular) | Componentes y servicios con la API simulada; visibilidad por rol |
| E2E (Playwright) | Los escenarios contra el servidor en contenedor (base de 0014) |

## Notas de diseño
- Las pantallas reutilizan el armazón de 0035 y los componentes de 0036; sin bibliotecas nuevas.
- **Tecnología de UI** (decisión del usuario para E5, [ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS y el Angular CDK, sin librería de componentes (son las únicas bibliotecas de UI; las instala 0035 o 0152); si [0152](../05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md) ya existe, se usan sus componentes de `shared/ui`. El alcance de este issue no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
