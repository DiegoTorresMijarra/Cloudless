# ADR-0023: Precisiones de E3 al modelo de autorización

- Estado: Aceptado
- Fecha: 2026-11-04
- Complementa a [ADR-0007](0007-modelo-autorizacion-arbol-acl.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0007](0007-modelo-autorizacion-arbol-acl.md) fija el motor de autorización: acciones, roles globales, grupos, ACE de usuario o grupo con `allow` y `deny`, resolución por el Nodo más cercano, Tokens como intersección y Dispositivos limitados a su `DeviceRoot`. Remite el algoritmo completo a la [arquitectura §4](../research/03-arquitectura-propuesta.md#4-autorización).

Al especificar E3 ([authorization.md](../modules/authorization.md)) aparecieron reglas que ADR-0007 no recoge o que la arquitectura §4 ordena de otra forma. Quedaron como preguntas abiertas ([Q50](../research/04-handoff-especificador.md#preguntas-abiertas), [Q53](../research/04-handoff-especificador.md#preguntas-abiertas), [Q58](../research/04-handoff-especificador.md#preguntas-abiertas), [Q60](../research/04-handoff-especificador.md#preguntas-abiertas), [Q61](../research/04-handoff-especificador.md#preguntas-abiertas), [Q63](../research/04-handoff-especificador.md#preguntas-abiertas), [Q67](../research/04-handoff-especificador.md#preguntas-abiertas) y [Q68](../research/04-handoff-especificador.md#preguntas-abiertas)) y el usuario las ha resuelto (2026-11-04), incluidas las correcciones de la revisión del PR #8. Este ADR las registra sin editar ADR-0007.

## Opciones consideradas
- **A.** Dejar estas reglas solo en el documento del módulo (authorization.md).
- **B. Registrarlas en un ADR que complemente a ADR-0007**, como hizo [ADR-0021](0021-politica-de-versionado-por-espacio-con-override.md) con ADR-0004.
- **C.** Sustituir ADR-0007 por un ADR nuevo con el modelo completo.

## Decisión
**Opción B.** ADR-0007 sigue vigente; estas reglas lo precisan.

1. **Orden de evaluación** de `Can(principal, acción, Nodo)` ([authorization.md §5.1](../modules/authorization.md#51-pasos)). El primer paso que decide termina:
   1. **Filtros por tipo de principal**, antes que el rol: las acciones sensibles (`share`, `admin`, `token.issue`) se deniegan a un Token, a una Sesión `OAuthClient` y a una Sesión `Device` (Q26 y Q49); un Token queda limitado a sus scopes; un Dispositivo, a su `DeviceRoot` y a los destinos de sus Jobs. Superados los filtros, el principal se evalúa como su usuario (intersección).
   2. `superadmin` → permitido (auditado en Espacios ajenos).
   3. **Propietario** del Espacio → permitido.
   4. **Admin asignado** al Espacio (punto 3 de este ADR) → permitido y auditado. **Solo en una Sesión interactiva `Pwa` del admin**: un Token, una Sesión `OAuthClient` o un Dispositivo del admin no usan esta base y se evalúan solo con sus ACEs, la propiedad y sus scopes.
   5. **ACL** según ADR-0007.
   6. En otro caso, denegado.

   Corrige el orden literal de la arquitectura §4, que pone al `superadmin` antes que los límites de Tokens y Dispositivos y al propietario después de la ACL.
2. **Inmunidad a `deny`** (Q50): el propietario del Espacio y el admin asignado a ese Espacio tienen todas las acciones en él; una ACE con `deny` sobre ellos (o sobre sus grupos) no tiene efecto. La marca «sin herencia» tampoco les afecta: solo actúa sobre la ACL.
3. **Espacios asignados a un admin** (Q53): son los que tiene asignados explícitamente (`AdminAssignment(admin, Espacio)`) **más**, de forma **dinámica** (se calcula al autorizar), los Espacios cuyo **propietario actual** es un usuario asignado a ese admin (`AdminAssignment(admin, usuario)`), **incluidos el Espacio personal de ese usuario y los `DeviceRoot` de sus Dispositivos**. Ese acceso se pierde al retirar la asignación del usuario o al cambiar el propietario del Espacio. Una asignación cuyo admin ya no tiene rol `admin`, o cuyo usuario ya no tiene rol `user`, no da nada. Retirar la asignación explícita de un Espacio que el admin sigue alcanzando por su propietario se rechaza (`409 space_reachable_via_user`): hay que retirar antes la del usuario. **Excepción** (Q67): eliminar o reasignar el Espacio **personal** de un usuario desactivado lo hace **solo el `superadmin`**, aunque el admin acceda a él por esta regla.
4. **Cambio de propietario y reasignación** (Q58 y revisión del PR #8): no se crea ninguna ACE automática para el propietario anterior. En un cambio de propietario o una reasignación de Espacios, un `admin` no puede nombrarse propietario ni ser el destino (`403 cannot_take_ownership`), y si el nuevo propietario o el destino es un usuario que **él tiene asignado**, la operación la tiene que hacer el `superadmin` (`403 owner_change_requires_superadmin`): así un admin no convierte un Espacio que le asignaron en uno que alcanza por su propietario y que sobrevive a que le retiren esa asignación. El `superadmin` sí puede, con auditoría. Crear un Espacio no es un cambio de propietario: un admin puede crear un Espacio del que él mismo sea propietario.
5. **ACEs que afectan al propio actor** (Q60): nadie crea, modifica ni borra una ACE cuyo principal es él mismo o un grupo del que es miembro, tampoco el `superadmin`, el admin asignado ni el propietario. **Única excepción**: el propietario del Espacio puede poner o quitar en su propio Espacio ACEs de **grupos** de los que es miembro. Las ACEs **individuales** del propio actor están prohibidas a todos.
6. **`share` limitado** (Q63): nadie concede más de lo que tiene. Las acciones de `allow` y de `deny` de la ACE nueva y de la que sustituye deben estar entre los permisos efectivos del actor sobre el Nodo. Restablecer la herencia de una carpeta exige lo mismo sobre la unión de `allow` y `deny` de las ACEs que se reactivarían; cortarla no tiene esa restricción, porque nunca concede.
7. **Grupos** (Q61, Q68): un `admin` gestiona la pertenencia a los grupos que gestiona sin pasar por el `share` limitado. **Nadie puede añadirse a sí mismo a un grupo ni quitarse a sí mismo de uno** (`403 cannot_add_self`, `403 cannot_remove_self`), tampoco el `superadmin`.

## Consecuencias
- Positivas:
  - El modelo completo de E3 tiene un registro de decisión y no depende solo del documento del módulo.
  - El propietario y el admin asignado no se pueden quedar fuera de su propio Espacio por una ACE.
  - Asignar un usuario a un admin le da lo que el usuario espera de un «admin delegado» (ADR-0007: «todo sobre sus espacios y usuarios asignados»): gestionar al usuario y sus Espacios, sin que el superadmin tenga que asignarlos uno a uno.
  - Con la asignación automática al crear un usuario ([Q52](../research/04-handoff-especificador.md#preguntas-abiertas)), un admin accede al Espacio personal de los usuarios que crea.
- Negativas:
  - Un usuario no puede ocultar con `deny` ninguna carpeta de sus Espacios, ni siquiera del personal, a la sesión interactiva del admin que lo tiene asignado. Todo ese acceso se audita (`authorization.admin.access`).
  - Calcular los Espacios asignados exige leer en cada evaluación el propietario del Espacio y las asignaciones de usuario del admin (caché por petición).
  - Las reglas 4, 5 y 7 cierran la vía directa de autoasignarse acceso, y la regla 4 impide además «blanquear» un Espacio asignado pasándolo a un usuario asignado. Queda la vía indirecta del «usuario títere» ([Q62](../research/04-handoff-especificador.md#preguntas-abiertas)): el admin puede entrar **como** un usuario cuya contraseña controla, y seguir haciéndolo tras perder la asignación. Se acepta y se audita.
  - En la práctica, un admin no puede cambiar el propietario de un Espacio ni reasignar Espacios: el destino tiene que ser un usuario que gestiona (asignado), y en ese caso lo hace el superadmin.
- Implementación: issues [0075](../../issues/03-autorizacion/0075-resolver-permisos-efectivos-en-el-dominio-con-tabla-de-verdad.md), [0077](../../issues/03-autorizacion/0077-sustituir-la-politica-provisional-por-la-resolucion-con-acl-heredable.md), [0079](../../issues/03-autorizacion/0079-gestionar-las-asignaciones-de-admin.md), [0082](../../issues/03-autorizacion/0082-cambiar-el-propietario-de-un-espacio-con-las-reglas-de-e3.md), [0083](../../issues/03-autorizacion/0083-gestionar-grupos-de-usuarios-planos.md), [0084](../../issues/03-autorizacion/0084-consultar-y-modificar-la-acl-de-un-nodo-con-share-limitado.md) y [0085](../../issues/03-autorizacion/0085-cortar-la-herencia-de-una-carpeta.md).
