# ADR-0041: Export en el PC ejecutado por el agente con la Sesión del Dispositivo

- Estado: Aceptado (decisión del usuario del 2026-11-23, entrevista de E10; el mecanismo es propuesta del agente)
- Fecha: 2026-11-23
- Amplía la lista de rutas que admite una Sesión `Device` según la decisión U1 de E6 (revisión del PR #14), como ya hizo [ADR-0039](0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)
- Complementa a [ADR-0019](0019-export-disco-externo.md), [ADR-0031](0031-agente-pc-como-proceso-del-usuario.md) y [ADR-0032](0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0019](0019-export-disco-externo.md) prevé que un disco conectado a un PC lo detecte el agente, que «descarga del servidor y escribe en el disco». [ADR-0031](0031-agente-pc-como-proceso-del-usuario.md) deja el export fuera de E6 y el agente preparado para él.

Desde E6 (U1, [ADR-0032](0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md)) la API REST de Nodos y Storage está **cerrada** a las Sesiones `Device`, y una Sesión `Device` solo alcanza el subárbol de sus `DeviceRoot` ([authorization.md §5.1](../modules/authorization.md#51-pasos), paso 3.3). Un export desde el PC tiene que leer **otros** Espacios y carpetas del usuario.

Decisiones del usuario (2026-11-23):
- El usuario dueño de un Dispositivo PC registra y lanza el export a un disco conectado a su PC, **solo** de Espacios, carpetas o ficheros sobre los que tiene `read` en todo lo exportado, con el filtrado de E3 y E5: lo que no puede leer no se exporta ni se revela. Los admins no tienen un permiso especial de export. Desde el PC no hay volcado de la base de datos.
- Disco y alcance se configuran **desde la PWA** (Sesión `Pwa`). El agente solo **ejecuta**: detecta el marcador, consulta la configuración y descarga mediante **endpoints propios para la Sesión `Device`**; la API REST sigue cerrada a esa Sesión. Esto amplía E6 y el protocolo de forma aditiva.

Falta decidir cómo se limita lo que lee una credencial de Dispositivo y cómo se autoriza cada lectura sin abrirle la API REST ni cambiar el alcance general de la Sesión `Device`.

## Opciones consideradas
- **A.** Implementar `IDeviceReachContributor` con las raíces del export: amplía el alcance del Dispositivo para **todas** las acciones y para cualquier llamante de `IAuthorizationService`.
- **B. Endpoints del export con comprobaciones explícitas**: cada lectura comprueba que el Destino es del propio Dispositivo y está activo, que la Ejecución de export es de ese Destino y está activa, y que el Nodo o la Versión están en su **inventario**; después evalúa `read` (o `history`) **como el usuario dueño, sin las bases privilegiadas** (ni `Superadmin` ni `AdminAssignment`, ADR-0025 y ADR-0023), y solo entonces lee el contenido.
- **C.** Una credencial nueva solo para el export, emitida al registrar el disco.

## Decisión
**Opción B.**
- Rutas nuevas bajo `/api/replication/device/` (versión 1 del protocolo, cabecera `DeviceCloud-Protocol`, ampliación aditiva como la restauración de E6): Destinos del Dispositivo, volúmenes que detecta el agente, confirmación del marcador, abrir una Ejecución de export, páginas de su inventario, contenido de una Versión del inventario, progreso, incidencias, completar y cancelar. Detalle en [protocolo-backup.md §10](../modules/protocolo-backup.md#10-ampliaciones-de-e10) y [replication.md §10.2](../modules/replication.md#102-protocolo-del-agente-sesión-device).
- **Ampliación de U1 de E6**: estas rutas se añaden a la lista de rutas que admite una Sesión `Device`. El resto de rutas de Replication (`/api/exports/*`) le responden `403 session_kind_not_allowed` antes de resolver nada, como Storage, Authorization y Notifications.
- **`IAuthorizationService` no cambia** para la Sesión `Device` (paso 3.3 intacto) e `IDeviceReachContributor` sigue sin implementaciones. Authorization gana una consulta aditiva, `AuthorizeAsUserAsync` / `AuthorizeManyAsUserAsync`, que evalúa `read` o `history` como el usuario en una Sesión no interactiva (propiedad y ACL, sin bases privilegiadas) y que solo usa Replication.
- **Inventario por Ejecución**: al abrir la Ejecución, el servidor recorre el alcance del Destino con la regla de los listados de E5 (una carpeta sin `read` corta su subárbol; las Versiones anteriores solo con `history`) y guarda la lista. El agente solo puede pedir contenido de lo que está en ella, y cada descarga **vuelve a autorizar**: si el usuario perdió `read` entre medias, `404`.
- **Registro**: el Destino del PC lo crea su dueño en su Sesión `Pwa` (o por aprobación con `configure_replication`, ADR-0024), solo para un Dispositivo propio, `Active` y de plataforma Windows o Linux; cada raíz del alcance tiene que ser legible por el usuario con la misma evaluación sin bases. El perfil del PC nunca lleva volcado ni «servidor completo».
- **Credencial robada**: con la credencial del Dispositivo se puede leer lo que el usuario puede leer **dentro del alcance de los Destinos de ese Dispositivo** (que el usuario eligió) y solo a través de una Ejecución de export, auditada. No da acceso a la API REST ni a otros Espacios. Revocar el Dispositivo deshabilita sus Destinos.

## Consecuencias
- Positivas:
  - No hace falta credencial nueva, ni abrir la API REST, ni ampliar el alcance general de la Sesión `Device`.
  - Lo que puede leer el agente está acotado por tres cosas comprobadas en cada petición: su Destino, su Ejecución y su inventario; y por los permisos actuales del usuario.
  - El agente reutiliza `DeviceCloud.Client` y la biblioteca de formato de disco del servidor ([ADR-0040](0040-puerto-minimo-de-destinos-de-export-y-replica.md)).
- Negativas:
  - Una credencial de Dispositivo robada lee más que con E6: todo lo legible del alcance de sus Destinos. Se acepta porque es lo que el usuario eligió exportar a ese PC, y el riesgo es el mismo que tiene el propio disco en claro.
  - Endpoints, límites y auditoría nuevos que mantener; un inventario por Ejecución ocupa espacio en la base de datos hasta su purga.
  - La decisión cambia una decisión anterior del usuario (U1 de E6), por eso se registra en un ADR y se anota en los documentos y en el issue 0217.
- Implementación: [replication.md §10.2](../modules/replication.md#102-protocolo-del-agente-sesión-device), [agente-pc.md §20](../modules/agente-pc.md#20-ampliaciones-de-e10), [authorization.md §17](../modules/authorization.md#17-ampliaciones-de-e10) e issues 0357, 0374–0383.
