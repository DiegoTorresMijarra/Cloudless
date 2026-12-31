# PWA (frontal)

Épica: **E5 PWA** · ADRs: [0003](../adr/0003-stack-tecnologico.md), [0007](../adr/0007-modelo-autorizacion-arbol-acl.md), [0008](../adr/0008-identidad-puerto-openiddict.md), [0012](../adr/0012-protocolo-subida-tus.md), [0017](../adr/0017-estrategia-testing.md), [0018](../adr/0018-exposicion-red.md), [0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md), [0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md), [0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md), [0029](../adr/0029-ajustes-de-negocio-en-base-de-datos.md), [0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md) · Issues: [05-pwa](../../issues/README.md#e5-pwa-05-pwa) · Servidor: [storage.md §12](storage.md#12-ampliaciones-de-e5), [ingest.md §12](ingest.md#12-subida-interactiva-desde-la-pwa-e5), [backup.md §14](backup.md#14-ampliaciones-de-e5), [identity.md §12](identity.md#12-ampliaciones-de-e5), [authorization.md §14](authorization.md#14-ampliaciones-de-e5) y [settings.md](settings.md)

> Este documento es el contrato del frontal para la épica E5. Las decisiones del usuario de la entrevista de E5 (2026-11-07) se aplican tal cual, y también sus respuestas a Q85–Q93 (2026-11-07, PR #13). Las que no salen de ellas ni de los ADRs están marcadas como **(decisión local)**; las cifras propias, como **propuesta local**. Las dudas abiertas enlazan a la tabla de [04-handoff-especificador.md](../research/04-handoff-especificador.md#preguntas-abiertas).

## 1. Responsabilidad y límites

La **PWA** (`src/Web/devicecloud-pwa`) es la interfaz de Device Cloud en el navegador, instalada como aplicación y empaquetada en el APK de Android. Hace:
- **Explorador**: Espacios, carpetas y ficheros con migas, miniaturas, búsqueda por nombre, «Compartido conmigo», crear carpetas, renombrar, mover (también entre Espacios), enviar a la papelera, subir ficheros y carpetas, vista previa y descargas (también de carpetas en ZIP).
- **Versiones** de un fichero: historial, descarga, restauración y borrado.
- **Papelera** por Espacio: restaurar, purgar y vaciar.
- **Compartir**: ACL de un Nodo con plantillas, marca «sin herencia» y explicación de permisos.
- **Administración por rol**: usuarios, grupos y asignaciones (E1 y E3, ya especificadas), Espacios, cuotas (con las Ejecuciones que retienen cuota, Q84), auditoría, ajustes de negocio y panel de salud.
- **Backup**: Jobs de cada Dispositivo, Ejecuciones e informes, y confirmación de borrados masivos.
- **Cuenta**: perfil, contraseña y Sesiones (E1), y aviso y actividad de seguridad (Q62).

**No** hace (y dónde se hace):

| Fuera de la PWA de E5 | Dónde |
|---|---|
| Autorización: la PWA oculta lo que el usuario no puede hacer, pero quien decide es siempre el servidor | Authorization (E3) y cada caso de uso |
| Armazón de autenticación, pantallas de usuarios, Dispositivos, Tokens, clientes OAuth, grupos y asignaciones | E1 (0035–0038, 0135) y E3 (0095), que ahora usan la tecnología de UI de [ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md) |
| Motor de backup en el móvil, plugin Kotlin, selector de carpetas del Dispositivo | E7 (Capacitor). E6 para el agente PC |
| Aprobaciones de acciones pedidas por una IA | E8 |
| Notificaciones Web Push y su configuración | E9 |
| Export a disco externo y réplica (y sus errores en el panel de salud) | E10 y E11 |
| Enlaces públicos | Fuera del MVP (decisión del usuario): solo ACL a usuarios y grupos |
| Funcionar sin conexión con datos | Fuera del MVP (decisión del usuario): solo el armazón está en caché |

### Términos

Se usan los del [glosario](../research/01-glosario.md). Además:

| Término | Definición |
|---|---|
| **Subida interactiva** | Subida de un fichero desde la PWA por tus a través de Ingest ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md), [ingest.md §12](ingest.md#12-subida-interactiva-desde-la-pwa-e5)) |
| **Política de conflicto** | Lo que hace la subida si ya existe el nombre: nueva Versión, mantener ambos u omitir ([storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)) |
| **Ticket de descarga** | URL de un solo propósito para que el navegador lea un contenido sin la cabecera `Authorization` ([storage.md §12.4](storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)) |
| **Ajuste de negocio** | Valor global editable por el superadmin ([settings.md](settings.md)) |

## 2. Arquitectura del frontal

### 2.1 Tecnología
- Angular 22 (la versión del esqueleto de la Fase 0) con componentes *standalone*, *signals* y rutas con carga diferida por área. Sin NgRx ni otra biblioteca de estado **(decisión local)**.
- **Tailwind CSS sin librería de componentes, con el Angular CDK** ([ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): `ScrollingModule` (listas y tablas virtuales), `Overlay` y `Dialog` (diálogos, menús, paneles), `DragDrop` y la API de arrastrar del navegador (subidas), `A11yModule` (`FocusTrap`, `LiveAnnouncer`, `FocusMonitor`).
- `angular-auth-oidc-client` (Q22) para el login, como en 0035.
- `@angular/localize` para los textos ([ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)).
- Cliente tus: **`tus-js-client`** detrás de la interfaz `TusUploader` (decisión del usuario en [Q85](../research/05-preguntas-resueltas.md#q85), resuelta; [ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md)).
- Tests: Vitest (el del esqueleto) para unidad y Playwright con `@axe-core/playwright` para E2E (base de 0014).

### 2.2 Estructura

```
src/app/
  core/            auth (0035), http (interceptores, Problem Details, reintentos), i18n, a11y, conexión, tema
    upload/        cliente tus, cola, arrastrar, conflictos (la usan el explorador y el armazón)
  shared/ui/       componentes propios sobre el CDK: botón, campo, diálogo, confirmación, menú, aviso (toast),
                   tabla virtual, migas, selector de carpeta, selector de principal, tamaño y fecha formateados
  shared/api/      clientes tipados por área (nodes, spaces, uploads, acl, backup, admin…), solo HTTP
  features/
    explorer/      listado, migas, acciones, búsqueda, papelera, versiones, vista previa, compartir
    backup/        Jobs, Ejecuciones, informes, borrados masivos
    admin/         Espacios, cuotas, auditoría, ajustes, salud (más usuarios, grupos y clientes de E1/E3)
    account/       cuenta (0035) y actividad de seguridad (0172)
  layout/          armazón: navegación y panel «Subidas»
```

Reglas **(decisión local)**, comprobadas por un test de la PWA (0152) que recorre el código: `features/*` no importan entre sí salvo `shared` y `core`; ningún componente llama a `HttpClient` directamente (solo `shared/api`); ninguna plantilla usa `[innerHTML]` y ningún fichero usa `bypassSecurityTrust*`.

Implementado en el issue 0152 (`src/app/shared/ui`; muestra en `/dev/components`, solo en los *builds* `development` y `e2e`):

| Pieza | Uso |
|---|---|
| `Button` (`button.ts`) | `<button dcButton variant="primary\|secondary\|danger">` (también en `<a>`); 44 × 44 px mínimo |
| `Field`, `FieldControl` (`field.ts`) | `<dc-field label hint? [error]><input dcControl class="dc-input"></dc-field>`; enlaza etiqueta, ayuda y error |
| `AppDialogs` (`app-dialogs.ts`) | `confirm({title, message, confirmLabel}) → boolean`; `open(Componente, {data?, labelledBy}) → resultado`; `sendWithConfirmation(send(confirm), describe(error))` para `409 confirmation_required` (devuelve `null` si se cancela) |
| `Menu` (`menu.ts`) | `<dc-menu label name? [items]="[{id, label, disabled?}]" (selected)="…" (opened)="…">`; `name` es el nombre accesible cuando `label` es un símbolo |
| `Notice` (`notice.ts`) | `<dc-notice />`, ya en el armazón; el texto lo pone `NoticeService.show(text, politeness?)`, que también lo anuncia |
| `VirtualList` (`virtual-list.ts`) | `<dc-virtual-list label [items] [key] [itemSize] maxHeight? (rangeChange)><ng-template dcVirtualListItem let-item let-index="index">`; `rangeChange` da las filas dibujadas; `key(item)` es obligatoria (ver debajo) |
| `VirtualTable` (`virtual-table.ts`) | `<dc-virtual-table label [columns]="[{id, header, text(row)}]" [rows] [key] [rowHeight] maxHeight?>` |
| `Breadcrumbs` (`breadcrumbs.ts`) | `<dc-breadcrumbs [items]="[{label, link?}]">`; el último es la página actual |
| `formatBytes`, `formatDateTime`, `dcBytes`, `dcDate` (`format.ts`) | Tamaños en base 1024 con un decimal y fechas en `es` |

**Identidad de las filas** **(decisión local)**: cada fila de las dos listas es de un elemento, identificado por `key` (el id), y ninguna vista se reutiliza para otro. La tabla lo hace con `templateCacheSize: 0`; `dc-virtual-list` no usa `cdkVirtualFor`, sino que es ella misma el repetidor del viewport del CDK, para poder dibujar además, fuera del rango visible, la fila de `keep`. Al volver a leer la lista, el menú abierto (que se recoloca), el foco y el estado siguen con su elemento; si ya no está, se cierran sin actuar. En el explorador, lo que ya no está en la carpeta se deselecciona, la selección con Mayús se ancla a un elemento y no a una posición, y la lista no cambia mientras dura un arrastre. El elemento arrastrado se fija al empezar y su fila sigue dibujada (`keep`) aunque se desplace la lista, así que se puede soltar en una carpeta de más abajo; si aun así la fila se destruye, el arrastre termina, la lista vuelve a actualizarse y no se mueve nada.

- Errores: `ErrorNotifier.notify(error)` (`core/http`) muestra y anuncia el texto del catálogo y devuelve `{text, details}`; `describeError(toApiError(error))` para pintarlo en la pantalla.
- `retryInterceptor` aplica §2.4 a `GET` y `HEAD` (no espera un `Retry-After` de más de 30 s). `AppUpdate` muestra «Hay una versión nueva».
- Listas de Dispositivos y Tokens compartidas entre áreas: `shared/devices`, `shared/tokens`.

### 2.3 Estado y datos
- **El servidor es la fuente de verdad.** Cada pantalla carga lo que necesita al entrar y tras cada mutación; no hay caché persistente de datos de la API (ni en el *service worker* ni en `localStorage`/`IndexedDB`). En memoria, cada área tiene un *store* con *signals* que se vacía al cerrar sesión **(decisión local)**.
- **Listas paginadas por cursor** (hijos, búsqueda, papelera, auditoría, Ejecuciones): carga incremental al llegar al final de la lista virtual. Una página puede venir incompleta o vacía con `nextCursor` (listados filtrados, [storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)): la PWA sigue pidiendo mientras haya cursor y la lista visible no llene la pantalla.
- **Acciones visibles**: la PWA pide `GET /api/nodes/{id}/permissions/mine` de la carpeta abierta y, al abrir el menú de un elemento, del elemento; con eso muestra u oculta acciones. Es solo una ayuda: el servidor vuelve a decidir **(decisión local: sin pedir permisos de cada hijo al listar)**.
- **Concurrencia optimista**: las ediciones con `ETag` (ACL, Jobs, ajustes) envían `If-Match`; ante `412` la PWA recarga el recurso, muestra «Otra persona lo cambió; revisa los datos» y conserva lo que el usuario había escrito para que lo vuelva a aplicar.

### 2.4 Autenticación y llamadas a la API
- Armazón de 0035: Authorization Code + PKCE, **access token solo en memoria**, refresh rotatorio coordinado entre pestañas con Web Locks, interceptor que añade el *bearer* y reintenta una vez tras refrescar.
- **Implementación de 0035** (`src/app/core/auth`):
  - `angular-auth-oidc-client` hace la petición de autorización y el canje del código en `/auth/callback`. Todos los *endpoints* OIDC se fijan al origen que sirve la PWA, diga lo que diga el documento de descubrimiento: la CSP solo admite `connect-src 'self'`.
  - El refresco (`grant_type=refresh_token`) lo envía `AuthService` a `/connect/token`, no la biblioteca. La biblioteca solo entrega el refresh token si tiene un access token, y tras recargar la página ya no lo tiene **(decisión local)**.
  - **Almacenamiento** (`DeviceCloudSecurityStorage`):
    - El access token y su caducidad están en memoria.
    - El estado PKCE en curso va en `sessionStorage` de la pestaña.
    - El refresh token, el id token y el descubrimiento van en `localStorage`, clave `dc.auth.dc`.
  - **Entre pestañas** (`BroadcastChannel` `dc-auth`):
    - Una pestaña nueva pide el access token a las demás antes de refrescar.
    - Cada token nuevo se comparte con el resto de pestañas.
    - El cierre de sesión llega a todas.
  - Al acabar la sesión (aquí o en otra pestaña), o al pasar a otra persona, se cierran todos los diálogos y paneles, también los que no se cierran con `Escape`; quien esperaba la respuesta la recibe como cancelada.
  - **Refresco coordinado** (Web Lock `dc-auth-refresh`): dentro del candado, si otra pestaña ya rotó el refresh token, se espera su access token en lugar de canjear otra vez (`RefreshReuseLeeway` = 0).
    - Antes de canjear, la pestaña pide su access token a las demás y espera 150 ms. Chromium propaga `localStorage` entre los procesos de las pestañas de forma asíncrona: la pestaña que toma el candado justo después de otra aún puede leer el refresh token ya rotado. Canjearlo revocaría la sesión **(decisión local, detectada en E2E)**.
  - El access token se renueva 30 s antes de caducar. Ante un `401`, se refresca una vez y se repite la petición; si falla otra vez, se vuelve a `/login` y se recuerda la ruta.
- **Sin cookies de sesión para la API**: todas las llamadas llevan `Authorization`. Por eso no hace falta protección CSRF en la API (la cookie `__Host-dc.auth` de E1 es solo del flujo de autorización y ya exige *antiforgery*).
- Contenido que el navegador carga por URL (vídeo, audio, PDF, descargas, ZIP): **tickets de descarga** ([storage.md §12.4](storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga), Q88). Miniaturas: con `Authorization` y como objeto local (`URL.createObjectURL` solo de respuestas `image/webp` del endpoint de miniaturas, que se revocan al salir de la carpeta).
- Reintentos automáticos solo para lecturas idempotentes ante `503` (con `Retry-After`) y errores de red: hasta 3 con espera creciente **(decisión local)**. Las mutaciones no se reintentan solas salvo la subida tus, que es idempotente por diseño.

## 3. Rutas y pantallas por rol

«Todos» = cualquier usuario con Sesión `Pwa`. Las rutas de administración tienen *guard* por rol, pero el servidor es quien deniega.

| Ruta | Pantalla | Quién | API principal | Issue |
|---|---|---|---|---|
| `/` | Redirige a `/files` | Todos | - | 0153 |
| `/files` | Espacios visibles y acceso a «Compartido conmigo» | Todos | `GET /api/spaces`, `GET /api/me/storage` | 0154 |
| `/files/:nodeId` | Carpeta: listado, migas, acciones, subida | Todos | `GET /api/nodes/{id}`, `…/children`, `…/permissions/mine` | 0154, 0155, 0158, 0159 |
| `/files/:nodeId/search?q=` | Resultados de búsqueda en la carpeta o el Espacio | Todos | `GET /api/nodes/{id}/search` | 0156 |
| `/shared` | Compartido conmigo | Todos | `GET /api/me/shared` | 0154 |
| Panel sobre `/files/:nodeId` | Vista previa y galería | Todos | tickets, miniaturas | 0157 |
| Panel sobre `/files/:nodeId` | Versiones de un fichero | Con `history` | `GET /api/nodes/{id}/versions` | 0160 |
| Diálogo sobre `/files/:nodeId` | Compartir y «por qué» | Con `share` o `admin` | ACL y permisos (E3) | 0162 |
| `/files/:nodeId/trash` | Papelera del Espacio | Todos (filtrada por `read`) | `GET /api/spaces/{id}/trash` | 0161 |
| Panel global | Cola de subidas | Todos | `/uploads`, `/api/uploads/*` | 0158 |
| `/consent?requestId=` (E1) | Consentimiento de un cliente OAuth de terceros (cookie del login, sin Sesión de la PWA) | Usuario que autoriza | `GET /api/auth/consent/{requestId}`, `POST /api/auth/consent` | 0038 |
| `/devices` (E1) | Dispositivos propios: vincular, revincular, forzar la revinculación, renombrar y revocar | Todos | `/api/devices`, `POST /api/devices/link-codes`, `POST /api/devices/{id}/force-relink` | 0037, 0135 |
| `/tokens` (E1) | Tokens propios: emitir (secreto una vez) y revocar | Todos | `/api/tokens` | 0037 |
| `/admin/users/:id/devices`, `/admin/users/:id/tokens` (E1) | Dispositivos y Tokens de una cuenta, solo para revocar | admin (cuentas `user`, Q19), superadmin | `GET /api/devices?userId=`, `GET /api/tokens?ownerId=` | 0037 |
| `/devices` (E1) → `/devices/:deviceId/jobs` | Jobs del Dispositivo | Propietario (gestiona); superadmin y admin gestor (solo lectura) | `/api/backup/jobs` | 0169 |
| `/jobs/:jobId` | Detalle del Job, Ejecuciones y borrados pendientes | Igual | `/api/backup/jobs/{id}/runs`, `…/pending-deletions` | 0170, 0171 |
| `/runs/:runId` | Informe de una Ejecución | Igual | `/api/backup/runs/{id}`, `…/issues` | 0170 |
| `/account` (E1) | Cuenta y actividad de seguridad | Todos | `/api/me/*` | 0172 |
| `/admin/users`, grupos, asignaciones, clientes OAuth | E1 y E3 | admin, superadmin (clientes: superadmin) | E1, E3 | 0036, 0038, 0095 |
| `/admin/spaces`, `/admin/spaces/:id` | Espacios: alta, edición, propietario, versionado, papelera, eliminación, reasignación | admin (asignados), superadmin | `/api/spaces/*`, `/api/admin/users/{id}/spaces/reassign` | 0163, 0164 |
| `/admin/quotas` | Cuotas por Espacio y usuario; Ejecuciones que retienen cuota | admin (asignados), superadmin (reservas: solo superadmin) | cuotas (E2), `GET /api/admin/backup/active-reservations` | 0165 |
| `/admin/audit` | Visor de auditoría | admin (su alcance), superadmin | `GET /api/admin/audit` | 0166 |
| `/admin/settings` | Ajustes de negocio | superadmin | `/api/admin/settings` | 0167 |
| `/admin/health` | Panel de salud | superadmin | `/api/admin/health/*` | 0168 |

**Navegación** (0153): en pantallas anchas, barra lateral; en el móvil, barra inferior con Archivos, Dispositivos, Cuenta y, según el rol, Administración. El menú de administración muestra solo las entradas del rol (`GET /api/me`). Un `user` que navega a `/admin/*` vuelve a `/files` con «No tienes permiso para ver esta página».

Implementado (0153):
- Hay un solo `nav` («Principal», `layout/shell.ts`): barra inferior fija en el móvil y lateral desde `md`. Las entradas de segundo nivel (Tokens bajo Cuenta y las páginas de Administración) solo se ven en la lateral; en el móvil se llega a ellas desde `/account` y `/admin`.
- `core/navigation/admin-menu.ts` (`adminMenu(rol)`) es la única lista de páginas de administración; la usan la lateral y `/admin`. superadmin: Usuarios, Grupos, Espacios, Cuotas, Auditoría, Ajustes, Salud y Clientes OAuth. admin: Usuarios, Grupos, Espacios, Cuotas, Auditoría y Mis asignaciones.
- *Guards* `adminGuard` y `superadminGuard` (`core/auth/guards.ts`). `/admin/settings`, `/admin/health` y `/admin/oauth-clients` usan `superadminGuard`.

**Superadmin y admin fuera de `Pwa`**: la PWA siempre es una Sesión `Pwa`, así que el superadmin y el admin asignado tienen aquí sus bases (auditadas). En el APK pasa lo mismo: la PWA empaquetada inicia sesión igual. La Sesión `Device` del motor de backup de Android no la usa la interfaz.

## 4. Explorador

- **Inicio** (`/files`): tarjetas de los Espacios visibles con uso y cuota (`GET /api/spaces`), el Espacio personal primero, y una entrada «Compartido conmigo».
- **Carpeta**: lista virtual (CDK) con icono o miniatura S, nombre, tamaño, fecha de modificación y menú de acciones; selección múltiple con teclado (espacio, mayúsculas + flechas) y con toque largo en el móvil. Orden por nombre (el del servidor); ordenar por otra columna solo reordena lo cargado **(decisión local)**.
- **Migas**: las de `GET /api/nodes/{id}` ([storage.md §12.2](storage.md#122-listados-filtrados-migas-recortadas-y-404-en-lecturas-sin-acceso-q55)); un tramo `{hidden: true}` se muestra como «…» sin enlace. Si `parentId` es null, «Subir un nivel» lleva a `/files` en la raíz de un Espacio y, con ancestros ocultos, a «Compartido conmigo». La raíz de un Espacio se reconoce porque su `path` es solo ella misma (`isSpaceRoot`), no por `parentId`, que también es null con el padre oculto: de esto dependen el enlace «Papelera», «Vaciar», «sin herencia» y «Política de versionado».
- **Acciones** (según `permissions/mine`): nueva carpeta (`write`), renombrar y mover (`move`; destino con el selector de carpeta, que lista los Espacios y carpetas con `write`; otros Espacios solo con `delete` sobre el elemento, Q87), enviar a la papelera (`delete`), descargar (`read`), descargar carpeta en ZIP (`read`), Versiones (`history`), compartir (`share` o `admin`), subir (`write`).
- **Mover entre Espacios** ([storage.md §12.1](storage.md#121-mover-nodos-entre-espacios-q38)): exige `move` **y `delete`** sobre el elemento (decisión del usuario en [Q87](../research/05-preguntas-resueltas.md#q87), resuelta) y `write` sobre el destino. Si `permissions/mine` del elemento no incluye `delete`, el selector de carpeta solo ofrece destinos del mismo Espacio **(decisión local)**; si aun así el servidor responde `403 node_action_denied`, «No tienes permiso para sacar este contenido de su Espacio». Si el destino está en otro Espacio, la PWA lo dice antes («Se moverá a otro Espacio: cambian su cuota, su política de versionado y quién tiene acceso») y trata las respuestas: `409 confirmation_required` → diálogo con `affectedVersions` y `affectedTrashedNodes` y botón «Mover igualmente» (reenvía con `confirm: true`); `507 quota_exceeded` → «No cabe en el Espacio destino: faltan X»; `409 device_root_cross_space_move` → «Las carpetas de Dispositivo no se pueden mover a otro Espacio, ni se puede mover nada desde otro Espacio a una de ellas» (el selector de destino ya no ofrece carpetas de Dispositivo de otro Espacio, decisión del usuario D4); `403 move_requires_superadmin` → «Solo el superadmin puede mover este contenido a ese Espacio».
- **Búsqueda**: campo en la barra de la carpeta; busca en la carpeta abierta (o en todo el Espacio desde su raíz) con el mínimo de caracteres que da `GET /api/storage/limits` (`searchMinChars`, 3 por defecto; N10) y 300 ms de espera tras teclear **(decisión local)**; resultados con su ruta recortada y enlace a la carpeta que los contiene.
- **«Compartido conmigo»**: lista de `GET /api/me/shared` con quién lo comparte (`via`) y las acciones; abrir un elemento entra en el explorador por ese Nodo.

Implementado (0154, `features/explorer`; datos por `shared/api/node-api.ts` y `space-api.ts`):
- `FolderStore` carga el Nodo y pide páginas de 100 hijos mientras haya `nextCursor` y la lista dibujada llegue cerca del final; no solapa peticiones y descarta las respuestas de una carpeta anterior. Con `invalid_cursor` vuelve a empezar, sin vaciar la lista entretanto.
- «Subir un nivel» lleva al padre si el servidor da `parentId`; si no, a «Compartido conmigo» cuando las migas tienen más de un tramo y a `/files` en la raíz de un Espacio (decisión del usuario).
- Ante un `404`, «No existe o no tienes acceso» y «volver» lleva al antecesor que aún se pueda leer (se recuerda en `sessionStorage`, solo ids) o a `/files` **(decisión local)**.
- `/files/:nodeId` de un fichero muestra su tamaño y fecha de subida **(decisión local)**.
- Miniaturas: se piden las de las filas dibujadas, con 4 peticiones a la vez como mucho; se revocan al cambiar de carpeta.
- Las acciones del menú de un elemento salen de `item-menu.ts` (`itemMenu(item, actions, online)`), con los permisos del elemento pedidos al abrirlo.

Implementado (0155, `features/explorer/node-operations.ts` y `shared/ui/folder-picker.ts`):
- «Nueva carpeta» en la carpeta; «Renombrar», «Mover a…» y «Enviar a la papelera» en el menú del elemento; «Mover a…» y «Enviar a la papelera» también para la selección, según los permisos de la carpeta **(decisión local)**. Sin conexión quedan desactivadas.
- `name_conflict` e `invalid_name` se muestran junto al campo, sin cerrar el diálogo; renombrar con el mismo nombre no envía nada **(decisión local)**.
- Enviar a la papelera pide confirmación **(decisión local)**. Mover o borrar varios son una petición por elemento; lo hecho no se deshace si otra falla, y un diálogo lista el resultado de cada uno. Entre Espacios se avisa una vez por lote y cada `409 confirmation_required` se confirma por elemento.
- El selector de carpeta recibe la acción exigida en el destino (`write` por defecto), un filtro `offers` de carpetas y la carpeta deshabilitada; lista los Espacios y lo compartido y baja carpeta a carpeta. No ofrece carpetas de Dispositivo de otro Espacio; no puede saber si una carpeta compartida está dentro de una, y en ese caso responde el servidor con `device_root_cross_space_move`.
- Arrastrar (CDK) a una carpeta de la lista o a un tramo de las migas mueve el elemento; exige `move` sobre la carpeta abierta y, al tacto, mantener pulsado 700 ms **(decisión local)**. La alternativa con teclado es «Mover a…».
- Tras un cambio, la carpeta se vuelve a cargar sin recargar la página.
- Mientras un diálogo está enviando (nombre, Compartir, Versiones, borrar un Espacio, su versionado) no se cierra, tampoco con `Escape`.
- Si mientras se prepara una confirmación se pasa a otra carpeta o pantalla, no se pregunta ni se hace nada.
- Los permisos de la carpeta abierta se piden al abrirla y una recarga no los descarta. «Reintentar» repite lo que falló: la recarga o la página siguiente.
- Una pulsación larga selecciona sin abrir, llegue o no un `click` detrás; el siguiente toque o tecla actúa con normalidad.

Implementado (0156, `features/explorer/search-box.ts` y `search-page.ts`):
- El campo está en la barra de la carpeta y lleva a `/files/:nodeId/search?q=`; escribir allí cambia `q` sin añadir historial. El mínimo sale de `searchMinChars`; con menos, «Escribe al menos N caracteres» y no se pide nada.
- Páginas de 50; cada búsqueda nueva cancela la anterior. Una página vacía con `nextCursor` sigue pidiendo; «Sin resultados» solo cuando no queda más, y mientras tanto el recuento es «Al menos N resultados».
- Cada resultado es un enlace con su nombre y ruta a la carpeta que lo contiene, con `?selected=<id>`: la carpeta carga páginas hasta encontrarlo, lo selecciona y lo lleva a la vista **(decisión local)**.

Implementado (0157, `features/explorer/preview-panel.ts` y `downloads.ts`; reglas en §7):
- Un clic en el nombre de un fichero abre la vista previa sobre la carpeta (con una tecla modificadora o sin conexión, es un enlace a `/files/:fileId`, que ofrece «Vista previa» y «Descargar»). El menú añade «Vista previa» y «Descargar» (ficheros) o «Descargar como ZIP» (carpetas) con `read`; la carpeta abierta tiene su propio «Descargar como ZIP» **(decisión local)**.
- Galería: recorre las imágenes cargadas de la carpeta, con botones, flechas y deslizamiento. Qué es imagen lo dice el `contentType` del ticket, así que para saltar las que no lo son se piden tickets `inline`, como mucho de 20 ficheros en cada sentido **(decisión local)**. JPEG, PNG y WebP se ven como imagen; GIF y HEIC se descargan.
- Vídeo y audio: ante un error, `HEAD` del mismo ticket. `404`: se pide otro, una sola vez hasta que vuelva a poder reproducir, y se sigue en la posición; si responde, «El navegador no puede reproducir este fichero».
- PDF: enlace a una pestaña nueva; el ticket se renueva a los 9 minutos con el panel abierto. Sin visor (`navigator.pdfViewerEnabled`), «Descargar».

Implementado (0160, `features/explorer/versions-panel.ts` y `authors.ts`; datos por `shared/api/node-api.ts`):
- «Versiones» está en el menú de cada fichero y en la página `/files/:fileId`, solo con `history`, y abre un panel sobre la carpeta. «Restaurar» exige `restore`; «Borrar», `delete` e `history`, y nunca se ofrece en la Versión actual. Restaurar no pide confirmación; borrar, sí **(decisión local)**. Tras cualquiera de las dos se recargan el panel y la carpeta (o el detalle del fichero), también si otra sesión se adelantó.
- Autor: el usuario (por el directorio, que solo lista activos), el Dispositivo o el Token por su prefijo. La API no da el nombre de Dispositivos ni Tokens ajenos: «un Dispositivo» o «un Token» **(decisión local)**.
- La vista previa, la descarga, los tickets repetidos por caducidad y la miniatura de una Versión anterior llevan `versionId`; esa vista previa no tiene galería **(decisión local)**.

Implementado (0161, `features/explorer/trash-page.ts` y `restored-name.ts`):
- El enlace «Papelera» está solo en la carpeta raíz del Espacio; quien solo tiene una asignación en una subcarpeta no lo ve (la ruta `/files/:nodeId/trash` sigue valiendo) **(decisión local)**.
- Lista virtual que encadena páginas mientras haya cursor, aunque vengan vacías; ante `invalid_cursor` vuelve a empezar una vez. Los tramos ocultos de la ruta original se ven como «…».
- «Vaciar papelera» exige `admin` sobre la raíz; antes de confirmar recorre todas las páginas para decir cuántos elementos se purgarán y nombra el Espacio; si entretanto se sale de esa papelera, no pregunta.
- `name_conflict` al restaurar pide un nombre junto al campo, con propuesta «nombre (restaurado).ext» **(decisión local)**. `parent_in_trash` nombra la carpeta que hay que restaurar antes solo si está cargada. Si otra sesión ya restauró o purgó, se explica y se recarga la lista.
- Al recargar, las filas de las páginas siguientes se mantienen hasta haberlas leído, y el foco solo se mueve a la fila si el usuario no lo ha puesto en otro sitio ni tiene un menú o un diálogo abierto **(decisión local)**.

## 5. Subida

Decisiones del usuario: tus vía Ingest ([ADR-0028](../adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)); arrastrar ficheros y carpetas; la PWA detecta los conflictos antes de subir.

### 5.1 Flujo
1. El usuario arrastra ficheros o carpetas a la carpeta abierta, o los elige con el botón (`<input type="file" multiple>` y, para carpetas, `webkitdirectory`). Las carpetas arrastradas se recorren con `DataTransferItem.webkitGetAsEntry()` (y `readEntries` en bucle hasta vaciarlo). Se ignoran los elementos que no son ficheros ni carpetas.
2. Validación local: nombres con las reglas de E2 (sin `/`, control, `.`, `..`; 1–255 caracteres tras NFC), tamaño ≤ `maxFileBytes` (de `GET /api/uploads/limits`). Los inválidos se muestran en la cola con su motivo y no se suben.
3. **Conflictos**: `POST /api/nodes/{id}/path-lookup` con las rutas (lotes de 1000). Por cada ruta existente, diálogo con las opciones de la tabla de abajo y la casilla «Aplicar a todos los conflictos»; por defecto, «Nueva Versión».
4. **Registro**: `POST /api/uploads/interactive` por lotes de hasta `maxBatchItems`, con la política de cada fichero. Un `507 quota_exceeded` del lote → «No hay espacio: faltan X en el Espacio (o en tu cuota)» y no se sube nada de ese lote.
5. **Transferencia**: la cola sube con el cliente tus (§5.3).
6. **Resultado**: `GET /api/uploads/{uploadId}`; la carpeta se refresca. Con «Nueva Versión», lo subido **siempre** pasa a ser la Versión actual, aunque el fichero local sea más antiguo que la actual (decisión del usuario en [Q89](../research/05-preguntas-resueltas.md#q89), resuelta; [storage.md §12.6](storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): no hay aviso de «versión anterior» ni acción «Hacerla actual» (desaparece lo que añadió N15 en la revisión del PR #12). Si el nombre final difiere (`finalName`), se muestra.
7. Las carpetas vacías arrastradas se crean con `POST /api/nodes/{id}/folders` por niveles; un `409 name_conflict` con una carpeta existente se trata como «ya existe» **(decisión local)**.

| Lo que hay en la ruta (`path-lookup`) | Opciones | Política enviada |
|---|---|---|
| Nada (`missing`) | - | `FailIfExists`: si alguien lo crea entre medias, el servidor responde `name_conflict` y el fichero vuelve al diálogo |
| Un fichero legible (`file`) | Nueva Versión (por defecto) · Mantener ambos · Omitir | `AddVersion` · `CreateWithSuffix` · no se registra |
| Una carpeta (`folder`) | Mantener ambos · Omitir | `CreateWithSuffix` · no se registra |
| Un tramo intermedio que es un fichero (`blocked`) | Omitir: ninguna política puede crear nada por debajo de un fichero (decisión del usuario) | no se registra |
| Algo que no se puede leer (`exists_hidden`) | Mantener ambos · Omitir (no se ofrece sobrescribir lo que no se ve) **(decisión local)** | `CreateWithSuffix` · no se registra |

### 5.2 Cola
- Concurrencia: 3 ficheros a la vez, como mucho `maxConcurrentPatches` **(propuesta local)**. Progreso por fichero y total, velocidad y tiempo restante estimado.
- Pausar, reanudar y cancelar por fichero y por lote (`POST /api/uploads/{uploadId}/cancel`, `DELETE /api/uploads/interactive/{batchId}`).
- Sin conexión, la cola se pausa y se reanuda al volver la conexión (§7). Al cerrar o recargar la página con subidas activas, el navegador pide confirmación (`beforeunload`): una subida no se reanuda tras recargar ([ingest.md §12.4](ingest.md#124-transferencia)).
- Errores por fichero con su mensaje (§6) y «Reintentar» cuando tiene sentido (`503`, red, `name_conflict` → vuelve al diálogo, `quota_exceeded` → tras liberar espacio).

### 5.3 Cliente tus
Decisión del usuario en [Q85](../research/05-preguntas-resueltas.md#q85) (resuelta, 2026-11-07): **`tus-js-client`** (MIT, el cliente de referencia) detrás de la interfaz `TusUploader`, registrada en [ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md). Sustituye al cliente propio que se había aplicado de forma provisional. La cola (§5.2) solo conoce `TusUploader`; el adaptador `TusJsClientUploader` es el único fichero que importa la biblioteca **(decisión local)**. Comportamiento que el adaptador tiene que dar (configuración de `tus.Upload` **(decisión local)**):
- **Creación**: `endpoint` = `/uploads`, `metadata` = `{uploadId, size, mtime}` (sin `filename` ni otros campos), `parallelUploads: 1` (el servidor no admite la extensión *concatenation*), sin `uploadDataDuringCreation`. Cabeceras `Tus-Resumable: 1.0.0` y `Upload-Length`, las de la biblioteca.
- **Nada en el navegador**: `storeFingerprintForResuming: false` (la biblioteca guardaría la URL de la subida en `localStorage`, y la PWA no guarda datos de la API, §2.3). Una subida no se reanuda tras recargar la página ([ingest.md §12.4](ingest.md#124-transferencia)).
- **`Authorization`**: la biblioteca hace sus peticiones con su propia pila HTTP, no con `HttpClient`, así que el interceptor no la ve. El adaptador pone el *bearer* en `onBeforeRequest` con el access token en memoria del servicio de autenticación (0035), sin guardarlo en las opciones de la subida.
- **Trozos**: `chunkSize` = `min(maxPatchBytes, 8 MiB)` (**propuesta local**, pensada para el móvil).
- **Reintentos**: los hace el adaptador (`retryDelays: null`), con esperas de 1, 2, 4, 8, 16, 30, 30, 30, 30 y 30 s (como mucho 10 intentos seguidos sin avance; la cuenta vuelve a empezar cuando la subida avanza). Cada intento es una **instancia nueva** de `tus.Upload`, y un contador de generación anula las anteriores: una subida pausada o cancelada no puede revivir por un temporizador o un token en camino **(decisión local)**. El reintento hace `HEAD` sobre la URL del recurso (`uploadUrl`, sin `endpoint`, para que un `410` en el `HEAD` no dispare un `POST`) y sigue desde `Upload-Offset`. Error de red, `5xx`, `423`, `429`, `409` de desplazamiento y `upload_finalizing` → reintentar; en `429` y `503` se espera al menos `Retry-After`; `401` → refrescar el token y reintentar una vez; `507`, `410 upload_gone`, `460 hash_mismatch` y el resto de `4xx` → error final. Agotados los intentos, el fichero queda en error con «Reintentar», que continúa el mismo recurso.
- **Otras respuestas**: `409 upload_in_progress` → se continúa la `Location` devuelta; `404` del recurso (caducado) → `POST` nuevo con el mismo `uploadId`; `503 blob_unavailable` con todos los bytes enviados → la cola pide la finalización, sin reenviar.
- Pausar y cancelar de la cola: `abort()`; reanudar: instancia nueva sobre la misma URL.
- La PWA no calcula el SHA-256 ([Q93](../research/05-preguntas-resueltas.md#q93), resuelta).

Implementado (0158; `core/upload/`, `shared/api/upload-api.ts` y `layout/upload-panel.ts`):
- La cola es el servicio raíz `UploadQueue`, en `core/upload/` y no en `features/upload/` (§2.2) porque el explorador la usa y una *feature* no puede importar otra **(decisión local)**. El panel «Subidas» está en el armazón, así que navegar no corta nada. El cliente tus se carga de forma diferida al empezar la primera transferencia.
- En la carpeta abierta, con `write`, el botón «Subir ficheros» (sin conexión, desactivado). Al terminar un fichero se refresca la carpeta solo si es la abierta. Cerrar sesión detiene la cola y suelta los ficheros.
- Un nombre ocupado queda «En conflicto» y «Reintentar» abre el diálogo de conflictos (0159). Un `503` del registro se repite tras `Retry-After`, como mucho 5 veces (el `429`, más abajo).
- Los lectores de pantalla oyen el inicio («Subiendo N ficheros») y el final («N ficheros subidos»), no el porcentaje.

Implementado (0159; `core/upload/upload-intake.ts`, `dropped-items.ts`, `conflicts.ts`, `conflict-dialog.ts` y `features/explorer/folder-page.ts`):
- Toda la carpeta abierta es la zona de soltar (con `write` y con conexión), más los botones «Subir ficheros» y «Subir carpeta» (`webkitdirectory`). Las entradas se recogen en el propio evento `drop`. Solo se atienden los arrastres con `Files`, así que el arrastre interno de Nodos (CDK) no se ve afectado; fuera de la zona, el armazón anula el soltar para que el navegador no abra el fichero.
- `UploadIntake` procesa las selecciones de una en una: `path-lookup` por lotes de 1000, diálogo, cola y carpetas vacías. El panel y la cola muestran la ruta relativa.
- Un tramo intermedio `blocked` solo admite «Omitir»: el servidor no puede crear nada por debajo de un fichero con ninguna política. Con «Aplicar a todos», los conflictos que no admiten la opción elegida se siguen preguntando uno a uno. Al cerrar el diálogo sin decidir, lo pendiente de decisión cuenta como omitido y no se pregunta más en esa selección **(decisión local)**.
- Si `path-lookup` falla, se registra con `FailIfExists` y los conflictos aparecen en la cola. Las carpetas vacías se crean aunque se cierre el diálogo **(decisión local)**.
- «Cancelar todo» detiene también lo que aún se está analizando: las consultas de rutas pendientes, las selecciones en espera y las carpetas vacías sin crear. Las carpetas ya creadas se quedan y la carpeta abierta se refresca.

La cola con carpetas grandes (0159) **(decisiones locales)**:
- **Registro según se consume**: un lote de hasta 100 ficheros (o `maxBatchItems`, si es menor) cada vez, y el siguiente solo cuando quedan menos de un lote registrados esperando turno. No se registra lo pausado ni sin conexión.
- **`429`** (`rate_limited` de `InteractiveTusRequestsPerMinute`, o `too_many_registered_uploads`): no es un error del fichero. Registro, estado, finalización y cancelaciones esperan `Retry-After` (5 s si no llega) y siguen, sin límite de intentos; con `too_many_registered_uploads`, los ficheros en espera lo dicen.
- Si `finalize` responde con el resultado, se vuelve a leer el estado para tener `finalName`.
- La carpeta abierta se relee como mucho una vez cada 2 s, con una lectura en curso a la vez y siempre una después del último fichero (`FolderStore.refreshSoon`).
- El panel usa la lista virtual (filas de 152 px) y un avance solo redibuja las filas visibles. Al «Cancelar» o «Quitar», el foco pasa a la fila siguiente o, si no la hay, al título «Subidas» (el panel sigue hasta «Quitar terminadas»).

Cortes y fallos pasajeros (0158, 0159) **(decisiones locales)**:
- **Sin respuesta** (estado 0 o el `504` vacío del *service worker*) al pedir los límites, registrar, consultar el estado o finalizar: los ficheros no pasan a error. Se avisa a `ConnectivityService`, se quedan pendientes o «Guardando» con «Esperando a la conexión», no se hacen peticiones mientras no hay red y la cola sigue sola al volver. Lo ya enviado no se reenvía. Si solo se perdió la respuesta de un registro, el que quedó en el servidor no se puede recuperar (no hay consulta de subidas por `clientKey`): ocupa cupo hasta caducar.
- **Token**: si no se puede obtener o refrescar y la Sesión sigue, se reintenta con las esperas de §5.3 y, agotadas, el fichero queda reanudable. Solo termina sin reintentar cuando ya no hay Sesión.
- **Fichero local ilegible** (movido, borrado o cambiado; se comprueba leyéndolo cuando una petición queda sin respuesta): error «No se ha podido leer el fichero: se ha movido, borrado o cambiado», sin «Reintentar».
- El aviso `beforeunload` cubre también el análisis de la selección (`path-lookup`, diálogo de conflictos y carpetas vacías).

## 6. Errores (Problem Details `code`)

Toda respuesta de error de la API es Problem Details con `code`. `core/http` lo traduce con un catálogo de mensajes en el fichero de traducción; un `code` desconocido muestra «Algo ha fallado ({code})» **(decisión local)**. Reglas generales:

| Respuesta | Qué hace la PWA |
|---|---|
| `401` | Refresca el token y repite una vez; si vuelve a fallar, cierra la sesión y lleva a `/login` conservando la ruta |
| `403 interactive_session_required` | No debería pasar en la PWA; se registra en la consola y se muestra «Esta acción no está disponible» |
| `403` con otro `code` | Mensaje del `code` («No tienes permiso para…»); la pantalla no cambia |
| `404` (`node_not_found`, `space_not_found`, `job_not_found`, `run_not_found`…) | «No existe o no tienes acceso»: el mismo texto para los dos casos, porque el servidor tampoco los distingue ([Q90](../research/05-preguntas-resueltas.md#q90)). En una ruta, vuelve al nivel anterior visible |
| `409 confirmation_required` | Diálogo de confirmación con los datos de la respuesta y reenvío con `confirm: true` |
| Otros `409` | Mensaje del `code` y recarga del recurso |
| `412` | §2.3 |
| `413` | Mensaje con los límites de la respuesta (`zip_too_large`, `batch_too_large`, `file_too_large`) |
| `429`, `503` | Reintento automático en lecturas (§2.4); en el resto, «El servidor está ocupado; inténtalo en X s» |
| `507 quota_exceeded` | «No hay espacio en el Espacio (o en tu cuota): faltan X», según el ámbito y los bytes de la respuesta |
| Sin respuesta | Aviso de conexión (§7) |

Mensajes propios de E5 (además de los de E1–E4): `move_requires_superadmin`, `device_root_cross_space_move`, `invalid_name`, `node_in_trash`, `root_node_immutable`, `node_action_denied`, `invalid_move`, `parent_not_folder`, `max_depth_exceeded`, `device_root_nesting`, `not_a_folder`, `move_too_large`, `purge_in_progress`, `space_deleting`, `search_query_too_short`, `zip_too_large`, `too_many_zip_downloads`, `content_ticket_invalid` (la vista previa caducó: se pide otro ticket una vez de forma transparente), `zip_scan_limit_exceeded`, `invalid_cursor` (la lista se recarga desde el principio), `name_conflict`, `too_many_registered_uploads`, `user_staging_limit`, `staging_full`, `invalid_client_path`, `invalid_setting_value`, `setting_version_mismatch`, `superadmin_required`, `run_not_manageable`, `pending_deletion_not_pending`, `notice_not_found`, `approval_version_required` («La solicitud ha cambiado: se recarga y vuelves a decidir»; el cliente envía siempre `If-Match`), `invalid_batch` (error de programación: «No se pudo enviar el lote»; se registra y se reintenta una vez). Los textos van en el fichero de traducción y los comprueba un test unitario que recorre la lista de códigos de la documentación **(decisión local)**.

Mensajes de E6 (0210 y 0211): `package_not_found`, `session_kind_not_allowed`, `invalid_bandwidth_limit`, `device_settings_not_manageable`.

Códigos del puente de la app Android (E7, [app-android.md §9](app-android.md#9-puente-api-del-plugin)); no llegan como Problem Details, sino como `code` del rechazo, y van en el mismo catálogo. Con 0244: `invalid_server_url`, `server_not_reachable`, `server_change_requires_unlink`, `cancelled_by_user` y `bridge_unsupported`; cualquier otro `code` de `configureServer` muestra «No se pudo guardar la dirección del servidor». Con 0253 se añaden los textos de `invalid_grant`, `link_outcome_unknown`, `network`, `link_rejected`, `credential_not_persisted`, `permission_denied`, `unsupported_provider`, `regrant_mismatch`, `update_signature_mismatch`, `update_hash_mismatch` y `unknown_sources_not_allowed`.

**Nombres de usuario en los mensajes**: siempre por interpolación de Angular (escapada), nunca como HTML.

## 7. Vista previa y descargas seguras

Decisión del usuario: imagen (miniaturas de E2 y galería), vídeo y audio con los reproductores del navegador y `Range`, PDF con el visor del navegador; lo demás se descarga; el contenido de usuario se sirve de forma segura.

| Tipo (lo decide el servidor por los primeros bytes) | Vista previa | Cómo |
|---|---|---|
| Imagen (JPEG, PNG, WebP; HEIC si 0065 lo valida) | Miniatura M en un panel con galería (anterior y siguiente entre las imágenes de la carpeta cargada), con precarga de la siguiente | `GET /api/nodes/{id}/thumbnail?size=m` con `Authorization` → objeto local. «Descargar original» con un ticket `attachment` |
| Imagen sin miniatura (`thumbnail_not_available`) | Icono genérico y «Descargar» | - |
| Vídeo, audio | `<video>` / `<audio>` con controles y `preload="metadata"` | Ticket `inline`; el navegador pide los rangos. Si el códec no se puede reproducir, «Descargar» |
| PDF | Visor del navegador en una pestaña nueva (`noopener`) | Ticket `inline`. En el APK o en navegadores sin visor, se descarga |
| Cualquier otro (también SVG y HTML) | Sin vista previa | Ticket `attachment` y descarga |

- Un ticket `inline` se pide al abrir la vista previa y vive como mucho 1 h (decisión del usuario D3). Si la respuesta es `404 content_ticket_invalid` (caducado), la PWA pide otro sin molestar al usuario y, en vídeo y audio, vuelve a poner la fuente y sigue desde la posición en la que estaba; si el nuevo también falla, muestra «No existe o no tienes acceso».
- Los tickets de descarga y de ZIP son de **un solo uso** y deben empezar en 60 s (D3): la PWA los pide justo antes de navegar a la URL y, si la descarga se corta, pide otro.
- La PWA **nunca** crea un objeto local (`blob:`) a partir de contenido de usuario que no sea la miniatura WebP, nunca inserta contenido de usuario en el DOM como HTML y nunca lo pone en un `<iframe>` sin `sandbox` **(decisión local)**.
- **Descargar un fichero**: ticket `attachment` y navegación a un enlace oculto con `download`.
- **Descargar una carpeta** (ZIP): `POST /api/nodes/{id}/zip-tickets`; con `201`, navegación a la URL; con `413 zip_too_large`, diálogo: «La carpeta tiene al menos N ficheros y X GiB; el máximo para descargar en ZIP es M ficheros y Y GiB. Para copias grandes, usa el export a disco» (E10). `429 too_many_zip_downloads` → «Ya hay descargas en ZIP en curso». `413 zip_scan_limit_exceeded` → «La carpeta es demasiado grande para revisarla; usa el export a disco» (N3). Si se revoca la Sesión o el acceso a la carpeta durante la descarga, el servidor la corta (N2) y el navegador la muestra como fallida.

## 8. Administración, compartir y cuenta

- **Usuarios** (0036, implementado; `src/app/features/admin/users`, cliente `shared/api/user-admin-api.ts`, contratos de [identity.md §10.4](identity.md)):
  - `/admin/users`: filtros por rol, estado y texto (`q`).
    - Si llega una respuesta antigua tarde, se descarta.
    - Marca «Bloqueado» con el campo `locked` que el servidor envía en cada elemento del listado.
  - `/admin/users/new`: nombre de usuario, nombre visible y los roles que el actor puede asignar (superadmin, todos; admin, solo `user`, Q19).
  - `/admin/users/:id`: datos, Dispositivos y Tokens activos, bloqueo, y solo las acciones permitidas (`user-admin-rules.ts`):
    - Un admin gestiona solo cuentas `user` (Q19).
    - En la cuenta propia solo se edita el nombre visible: sin cambio de rol, desactivación ni enlace de restablecimiento **(decisión local)**.
    - Desactivar y reactivar piden confirmación (`alertdialog` del CDK).
    - Un `403` o un `409` muestran el mensaje del `code` y no recargan nada.
  - Los enlaces de invitación y de restablecimiento van de la respuesta a un diálogo del CDK (`shared/ui/app-dialogs.ts`, compartido con los Tokens) y no se guardan en el estado.
    - El diálogo tiene un campo de solo lectura, el botón «Copiar el enlace» con aviso en `role="status"`, el aviso «No se volverá a mostrar» y la caducidad.
    - No se cierra pulsando fuera ni con `Escape`, para no perder el enlace por accidente **(decisión local)**.
- **Grupos y asignaciones de admin** (0095, implementado; `src/app/features/admin/groups`, `src/app/features/admin/assignments`, clientes `shared/api/group-api.ts` y `shared/api/assignment-api.ts`). Implementado en el issue 0095:
  - `/admin/groups`: lista y alta de grupos; `/admin/groups/:id`: renombrar, miembros (selector con los usuarios que el actor puede añadir) y eliminar.
    - Eliminar pide confirmación y, si el servidor responde `409 confirmation_required`, una segunda con el número de permisos (`aceCount`); solo borra si se confirma.
    - La PWA nunca ofrece añadirse ni quitarse a uno mismo.
  - `/admin/users/:id` (superadmin sobre un admin): sección «Asignaciones» con el panel `app-admin-assignments-panel` (Espacios y usuarios, con su origen). Quitar un Espacio alcanzable por su propietario muestra el mensaje de `space_reachable_via_user` con el nombre del propietario y mantiene la asignación.
  - `/admin/assignments` (solo admin): «Mis asignaciones» en solo lectura (`GET /api/me/assignments`). Un `user` no ve ninguna de estas entradas en `/admin`.
  - Los candidatos del superadmin salen de `GET /api/admin/users` (rol `user`, activos) **(decisión local)**.
- **Clientes OAuth y consentimiento** (0038, implementado; `src/app/features/admin/oauth-clients`, `src/app/features/consent`, clientes `shared/api/oauth-client-api.ts` y `shared/api/consent-api.ts`, contratos de [identity.md §6.8 y §10.7](identity.md)):
  - `/admin/oauth-clients` (solo superadmin): alta (nombre, direcciones de retorno, una por línea, y scopes, todos marcados de partida), `client_id` con la URL de descubrimiento y botón de copiar tras crear (cliente público, sin secreto, con PKCE), edición en la fila y desactivación con confirmación. Los clientes de Device Cloud se listan sin acciones. `concurrent_update`, `client_not_found` y `client_is_first_party` muestran el mensaje y recargan la lista.
  - `/consent`: la solicitud se lee y se responde solo con la cookie del login (sin `Authorization`). Muestra el nombre del cliente saneado (sin caracteres de control ni de formato, truncado por grafemas, `shared/ui/untrusted-text.ts`) junto a `client_id` y el dominio de la `redirect_uri`, y los scopes en lenguaje claro (uno desconocido, tal cual). «Denegar» va antes que «Aprobar» y una sola pulsación envía una sola petición. Solo navega a la `redirectUri` de la respuesta si es una ruta relativa del mismo origen. Con `401` pide empezar de nuevo desde la aplicación; con `404` o `400 consent_request_invalid`, mensaje y sin botones.
  - `/consent`, elección del alcance (0293): el selector de carpetas necesita una Sesión `Pwa`; si no la hay, la pantalla la inicia con el flujo OIDC normal y vuelve a `/consent?requestId=…` (un solo intento automático por solicitud, marcado en `sessionStorage`; después, error y botón para reintentar). Si la Sesión es de otro usuario que el de la solicitud, no se abre el selector ni se cierra esa Sesión: solo se puede denegar. «Denegar» no necesita Sesión. El nombre del cliente y quien lo registró se recortan a 64 grafemas. El editor de alcance (`shared/grants`) es reutilizable (0294); las carpetas que ya no existen o ya no se pueden conceder se marcan y no se envían; con 412 se recarga, se conserva lo elegido y se avisa.
- **Dispositivos y Tokens** (0037, implementado; `src/app/features/devices`, `src/app/features/tokens`, clientes `shared/api/device-api.ts` y `shared/api/token-api.ts`, contratos de [identity.md §10.5 y §10.6](identity.md)):
  - `/devices`: lista propia con los revocados (`includeRevoked=true`), estado, plataforma, vinculación y última conexión; botón «Actualizar la lista».
    - «Vincular dispositivo» pide `POST /api/devices/link-codes` y muestra el código en un panel en la página (no en un diálogo) con la dirección del servidor (`location.origin`, porque el Host sirve la PWA y la API, Q30) y una cuenta atrás. La cuenta atrás se mide contra la cabecera `Date` de la respuesta, para que un reloj local desfasado no la acorte **(decisión local)**. Al caducar, el código desaparece y se ofrece «Generar otro código».
    - Si hay Dispositivos en `relink_required`, «Vincular dispositivo» pide antes confirmación con sus nombres y sugiere «Revincular»; se puede continuar con «Generar un código nuevo».
    - «Revincular» solo en `relink_required` (Q34), con el aviso «Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo» y «Revocar» al lado (Q65). El código de revinculación usa el mismo panel, con el nombre del Dispositivo en el título.
    - «Renombrar» en la propia fila; «Revocar» pide confirmación y oculta el código de revinculación de ese Dispositivo si estaba a la vista.
    - «Este equipo no llegó a conectarse» (0135, Q69, implementado) solo en los Dispositivos `active` y solo en la vista del propietario (no en `/admin/users/:id/devices`). Pide confirmación («Si su agente sí llegó a conectarse, dejará de funcionar hasta que lo revincules», botón «Pasar a pendiente de revincular») y llama a `POST /api/devices/{id}/force-relink` sin cuerpo; tras el `204` recarga la lista, anuncia ««nombre» está pendiente de revincular» y la fila muestra «Revincular». `409 device_not_active` («El Dispositivo ya no está activo») recarga la lista como los demás `409`.
    - Un `404` o un `409` de una acción (`device_not_relink_required`, `device_already_revoked`, `device_not_active`…) muestran el mensaje y recargan la lista **(decisión local, igual que la regla general de §6 para los `409`)**.
  - `/tokens`: lista propia con los revocados: nombre, tipo, solo el prefijo (`dc_ak_…_…`), acciones, número de Nodos, fechas y estado (Vigente, Caducado, Revocado). Solo un Token vigente ofrece «Revocar», con confirmación.
    - Aprobación fuera de banda (0301, implementado; [identity.md §15.4](identity.md)): con el tipo «Token de IA» el formulario muestra la casilla, marcada de partida, y envía `requireOutOfBandApproval`; con «API key» ni se muestra ni se envía. La lista etiqueta «Aprobación fuera de banda» los Tokens de IA que la exigen. En `/tokens`, un Token de IA vigente ofrece «Dejar de exigir aprobación» (con confirmación) o «Exigir aprobación fuera de banda» (sin ella), por `PATCH /api/tokens/{id}`; la vista de administración no ofrece la acción. Tras cualquier fallo se recarga la lista; `404 token_not_found` muestra «Este Token ya no existe». Si la lista no trae el campo, no hay etiqueta ni acción.
    - Formulario: nombre (1 a 100), tipo (API key o Token de IA), acciones del catálogo sin `share`, `admin` ni `token.issue` (no aparecen en el formulario), identificadores de Nodo (uno por línea; el selector de Nodos llega con el explorador) y fecha de caducidad obligatoria, a 30 días por defecto y como mucho a 365.
    - El máximo de 365 días es el valor por defecto de `ApiTokenMaxLifetime`: el servidor no lo publica, así que si está configurado más bajo se muestra su `expiration_too_long` **(decisión local)**. `expiresAt` = ahora + los días completos hasta la fecha elegida.
    - El secreto va de la respuesta al diálogo de un solo uso de `shared/ui/app-dialogs.ts` (botón «Copiar el token», aviso «No se volverá a mostrar») y no se guarda en el estado ni en el almacenamiento del navegador.
  - `/admin/users/:id/devices` y `/admin/users/:id/tokens`: se llega desde la ficha del usuario («Ver sus Dispositivos», «Ver sus Tokens»). Solo listan y revocan: el código de vinculación solo se emite al dueño. Un `user` que navega ahí vuelve al inicio con el aviso de permiso denegado (el *guard* de `/admin`).
- **Compartir** (0162): diálogo con las ACEs propias del Nodo y las heredadas (con su Nodo de origen si es legible), plantillas Lector, Editor y Gestor traducidas, edición fina de `allow` y `deny`, selector de usuarios y grupos (`GET /api/directory/principals`, desde 1 carácter, espera de 300 ms), interruptor «sin herencia» y pestaña «¿Por qué?» con la explicación de permisos de un principal (`GET /api/nodes/{id}/permissions`). Mensajes para `share_exceeds_own_permissions`, `ace_affects_self` y `acl_version_mismatch` (con `If-Match`).
  Implementado (0162): se abre desde el menú de un elemento y desde la carpeta o el fichero abierto, solo con `share` o `admin`. Se edita una ACE cada vez; el `412` recarga la ACL y conserva lo que se editaba. **(decisión local)** La ACE propia y las ACEs con acciones que el actor no tiene no ofrecen «Editar» ni «Quitar», y esas acciones salen desactivadas; las ACEs de los grupos del actor las rechaza el servidor (la PWA no conoce sus grupos). **(decisión local)** Quitar una ACE y activar «sin herencia» piden confirmación. El interruptor no se ofrece en la raíz de un Espacio ni en un fichero. El error al guardar se pinta junto a los botones del formulario y los demás arriba del diálogo; ambos se desplazan a la vista. Al elegir a alguien en el selector el foco vuelve al campo de búsqueda.
- **Espacios** (0163, 0164): listado de administración (los asignados al admin; todos para el superadmin) con uso, cuota, propietario y marca de propietario desactivado; alta, renombrado, cuota, cambio de propietario (`cannot_take_ownership`, `owner_change_requires_superadmin`), eliminación con el nombre escrito, reasignación de los Espacios de un usuario desactivado; política de versionado y `TrashDays` del Espacio y override por carpeta con la confirmación de endurecimiento (`affectedVersions`).
  - Implementado (0163), `/admin/spaces` y `/admin/spaces/:id` **(decisión local)**: la cuota se lee y se escribe en MB, GB o TB de 1024 (50 GB son 53.687.091.200 bytes) y un valor sin tocar devuelve los bytes exactos; antes de cambiar el propietario se vuelve a leer el Espacio y, si otra persona lo cambió, se muestra `space_owner_changed` sin enviar el cambio; un Espacio en eliminación se consulta cada 5 s hasta 72 veces (después, «Comprobar otra vez») y solo mientras la página está abierta; el propietario se elige entre los usuarios activos que devuelve `GET /api/admin/users` más la propia persona.
  - Implementado (0164) **(decisión local)**: «Política de versionado» (menú de una carpeta y carpeta abierta, solo con `admin`; no en la carpeta raíz de un Espacio, cuyo override protegería todo el Espacio y anularía en silencio la política de `/admin/spaces/:id`) muestra la política efectiva, su origen y si hay una propia; quitarla es una acción aparte. Cuando `inheritedFromNodeId` es nulo se dice «Heredada del Espacio», o «del Espacio o de una carpeta superior que no puedes ver» si el `path` tiene tramos ocultos (la API no distingue los dos casos). Versiones y días se envían aunque estén fuera de intervalo (1–1000 y 1–3650, que la API no publica): el formulario avisa y el servidor responde `invalid_policy` o `invalid_trash_days`. La confirmación de endurecimiento usa `affectedVersions` (con 0, que el servidor también pide, dice que ahora no se elimina ninguna Versión pero que se conservará menos historial); al cancelar no se guarda nada y el formulario conserva lo escrito. El Versionado y la Papelera del Espacio son dos secciones de `/admin/spaces/:id`.
- **Cuotas** (0165): cuotas por Espacio y por usuario con uso, reservado (`reservedBytes`) y porcentaje; para el superadmin, la sección «Ejecuciones que retienen cuota» por Espacio o por usuario ([backup.md §14.1](backup.md#141-ejecuciones-activas-con-reserva-de-cuota-q84)) con «Cancelar Ejecución» (confirmación que recuerda que el agente puede abrir otra y enlaza a ajustar la cuota o revocar el Dispositivo).
  - **(decisión local)** Pestañas «Espacios» (`GET /api/spaces`) y «Usuarios» (`GET /api/admin/users` y un `GET …/storage` por fila, 4 a la vez; la fila que falla muestra su error y «Reintentar» sin afectar a las demás).
  - **(decisión local)** El porcentaje se calcula en el cliente (el `percent` del servidor está topado a 100 y no cuenta lo reservado), redondeado hacia abajo; los avisos «Cerca del límite» (80 %) y «Cuota completa» (100 %) siguen solo lo usado y van en texto visible y en el nombre de la barra (`<progress>`). Sin cuota no hay barra ni porcentaje; con cuota 0, 0 % si está vacío y 100 % si no.
  - **(decisión local)** La sección de Ejecuciones tiene un selector con «Sin filtrar» como valor inicial. Una reserva huérfana se lista con su caducidad y sin acción. Tras cancelar, también si el servidor responde `run_not_active`, se recargan las reservas y las cifras, y el foco va al título de la sección.
  - **(decisión local)** El campo de cuota (valor y unidad) es `shared/ui/quota-field.ts`, compartido con el detalle de Espacio; sin tocarlo se conservan los bytes exactos.
- **Auditoría** (0166): filtros de 0090, lista virtual con carga por cursor y detalle de cada entrada como pares clave-valor en texto (nunca HTML).
  - Implementado (0166) **(decisión local)**: los filtros viven en la URL con los nombres del servidor (`from` y `to` como días locales; nunca el cursor) y se envían como el primer y el último instante de esos días. «Cuenta creada por» (`targetCreatedBy`) es solo del superadmin y a un admin se le ignora aunque venga en la URL. Persona y Espacio se eligen por nombre; Nodo, objetivo y principal, por id. Una entrada anónima (un login) dice en la fila sobre qué cuenta es (`targetId`). Cada fila abre un diálogo con la entrada completa; `details` se aplana a claves (`a.b[0]`) hasta seis niveles y lo demás va como JSON. La ficha de un admin enlaza, para el superadmin, con `?principalId=…&targetCreatedBy=…`. El servidor no devuelve el rango máximo con `invalid_audit_query`: el texto cita los 366 días por defecto.
- **Ajustes** (0167): ajustes de negocio agrupados por módulo con su valor, el por defecto, el **origen** (por defecto, entorno, editado por quién y cuándo), aviso si la configuración difiere y si el valor guardado es inválido; edición con el rango del esquema y `If-Match`; «Volver al valor del entorno».
  - Implementado (0167) **(decisión local)**: cada clave tiene una tarjeta (nombre y descripción en el fichero de traducción; una clave desconocida se muestra con su clave). Los valores se ven y editan en la mayor unidad que no redondea, con coma decimal; un valor sin tocar se envía tal cual. El rango se valida con el esquema antes de enviar y las reglas entre ajustes del servidor se traducen por su `rule` (una desconocida muestra el mensaje del servidor). Un `412` relee la lista, conserva lo escrito y muestra el valor actual. «Volver al valor del entorno» (o «por defecto» si la configuración no lo trae) aparece en los editados o inválidos y pide confirmación.
- **Salud** (0168): tarjetas de disco del almacén de Blobs (o «no disponible» con S3, Q92) y del staging, trabajos de mantenimiento con su última ejecución, y Dispositivos con su última conexión, sus últimas Ejecuciones y sus Jobs atrasados (primero los más atrasados). Una tarjeta por consulta (`/api/admin/health/{storage,ingest,backup}`), cada una con el mantenimiento de su módulo, su hora y su propio error con «Reintentar»; los datos anteriores siguen a la vista si una recarga falla. Se recarga cada 60 s solo con la página visible (y al volver a ella), sin solapar peticiones ni anunciar nada; solo «Actualizar» anuncia el resultado. No se muestran las miniaturas pendientes ni las subidas abiertas. **(decisión local)**
- **Cuenta** (0172): tras iniciar sesión, si hay avisos de restablecimiento sin leer (Q62), diálogo que no se cierra con `Escape` ni pulsando fuera: «Tu contraseña la restableció {nombre} ({usuario}) el {fecha}. Si no lo pediste, cámbiala y avisa al superadmin», con «Entendido». En `/account`, sección «Actividad de seguridad» con los restablecimientos y el último cambio de contraseña.
  - Implementado (0172) **(decisión local)**: el aviso lo pide el armazón (cubre el inicio de sesión y la sesión restaurada al recargar); si la consulta falla no se muestra nada y se vuelve a pedir la próxima vez. Con varios avisos se muestran de uno en uno («Aviso 1 de 2») y cada uno se marca solo con «Entendido»; si falla, el diálogo sigue abierto con «No se pudo guardar; inténtalo otra vez», salvo `404 notice_not_found`, que se da por hecho. La fecha es la de emisión (`issuedAt`); sin `issuedBy`: «Tu contraseña se restableció desde el servidor el {fecha}. …». «Cambiar la contraseña» cierra el diálogo sin marcar nada y lleva el foco al formulario de `/account`; el aviso vuelve en el próximo inicio de sesión o recarga. «Actividad de seguridad» dice también cuándo se marcó cada aviso (o que está sin marcar) y muestra los casos sin cambios ni restablecimientos; su error no afecta al resto de la página.

## 9. Backup: Jobs, Ejecuciones y borrados masivos

- **Jobs** (0169): pestaña «Copias» en el detalle de cada Dispositivo. Solo el propietario crea, edita, activa, desactiva, pide «ejecutar ahora» y borra (Q74); el superadmin y el admin gestor ven los Jobs sin `clientPath` y sin botones de gestión.
- **Formulario**: nombre; destino con el selector de carpeta; orígenes (nombre y ruta del Dispositivo **escrita a mano**, con la ayuda y la validación de formato de la plataforma, [backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes); sin rutas UNC en Windows desde Q100, §14); pauta por intervalo (mínimo 15 min) o cron simple con zona horaria (la del navegador por defecto); «solo Wi-Fi» y «solo cargando»; filtros (incluir, excluir, tamaño máximo, ocultos); `DeleteMode` con la explicación de `propagate` y del borrado masivo; activado. Al guardar, si `deviceRootReused`, aviso con `deviceRootPath`. Edición con `If-Match` (`revision`).
  - **(decisión local, 0169)** Ruta `/devices/:deviceId/jobs` (enlace «Copias» en cada Dispositivo, propio o de un usuario); es de solo lectura si lleva `?userId=` de otro usuario. Nombre del Job, destino y orígenes viven en un formulario en la propia página. La pauta ofrece intervalo, diaria, semanal y, solo si el cron guardado no cabe en esas, «Expresión cron actual», que se devuelve intacta si no se toca (igual que la pauta y los filtros no editados, incluidos los filtros por carpeta de origen, que el formulario no muestra). El selector de destino exige `backup.manage`. Tras `412` se recarga la revisión, se conserva lo cambiado por el usuario y el resto toma lo guardado entretanto. `invalid_client_path` se muestra junto a la carpeta de origen cuyo nombre indica `source`.
  - Además de los mensajes comunes de §5: `invalid_schedule`, `invalid_filter`, `too_many_sources`, `job_name_taken`, `source_name_taken`, `job_limit_reached`, `device_root_in_trash` y `job_disabled`.
- **Ejecuciones e informes** (0170): lista paginada por Job con estado, fechas, contadores y `endReason`; informe con `stats` e incidencias (rutas del servidor, nunca `clientPath`); estado del Dispositivo y aviso de Job atrasado. Cancelar una Ejecución activa: el propietario y el superadmin (Q82); el admin gestor ve el botón desactivado («Solo el propietario o el superadmin»), y si llega `403 run_not_manageable` se muestra ese texto.
  - **(decisión local, 0170)** Rutas `/jobs/:jobId` (enlace «Ver Ejecuciones» en cada Job) y `/runs/:runId`, con `?userId=` propagado en los enlaces. Quién es el propietario no sale de la URL: lo es quien tiene el Dispositivo del Job entre los suyos (si el Job ya no existe, solo cancela el superadmin). El botón desactivado usa `aria-disabled` y su motivo visible con `aria-describedby`. «Cargar más» descarta Ejecuciones repetidas; si al releer hay más Ejecuciones nuevas que una página (ninguna de las cargadas vuelve), la lista y el cursor se sustituyen para no dejar un hueco. Sin refresco automático. Los contadores por código no nombran el origen («del Job»). Un `endReason` o una incidencia desconocidos salen como «motivo no reconocido» o «Incidencia no reconocida», con su código. Mensajes comunes nuevos o cambiados: `run_not_active` y `run_not_manageable`.
- **Borrados masivos** (0171): aviso en el Job cuando hay un borrado pendiente (solo el propietario lo ve, Q83); detalle con la lista paginada de rutas; «Enviar a la papelera» exige marcar «Entiendo que se enviarán N ficheros a la papelera» y confirmar; resultado con los enviados y los saltados (`seen_by_later_run`); «Rechazar» no toca nada. El superadmin y el admin gestor ven solo el contador `deletionPending` del informe.
  - Implementado (0171), en `features/devices`: la sección va en `/jobs/:jobId`, sin ruta nueva. La lista de Jobs marca el Job con borrado pendiente, solo al propietario del Dispositivo, con como mucho 4 consultas a la vez; si alguna falla se avisa y la lista sigue **(decisión local)**.
  - Rutas paginadas por `offset` de 100 en 100 («Cargar más»). Ni enviar ni rechazar abren un diálogo: marcar la casilla y pulsar es la confirmación **(decisión local)**.
  - El resultado agrupa los saltados por motivo; un motivo desconocido se muestra como «Otro motivo (código)» y los que el servidor no lista (`fileCount - trashed - skipped`) como ya inexistentes o ya en la papelera. Si el borrado caducó o se decidió en otro sitio, se dice y se recarga **(decisión local)**.

## 10. Sin conexión, *service worker*, accesibilidad e idioma

### 10.1 *Service worker*
Decisión del usuario: solo el armazón; sin conexión, «sin conexión».
- `ngsw-config.json`: grupo `app` con el HTML, el JS y el CSS del build (`prefetch`); grupo `assets` limitado a las carpetas de recursos del build (`/assets/**`, `/media/**`), **sin** el patrón `/**/*.(png|jpg|webp…)` del esqueleto, que podría coincidir con rutas de la API; **sin `dataGroups`**; `navigationUrls` excluye `/api/**`, `/connect/**`, `/uploads/**` y `/.well-known/**`.
- Indicador de conexión: `navigator.onLine` y los errores sin respuesta de `HttpClient` → banda «Sin conexión» y acciones que necesitan red desactivadas; la cola de subidas se pausa.
  - `core/connectivity/ConnectivityService.online` (señal de solo lectura, sin dependencias de pantallas). Lo alimentan los eventos `online` y `offline` y `connectivityInterceptor`. Sin respuesta es un estado `0` o un `504` sin cuerpo (lo que devuelve el *service worker* de Angular cuando no puede enviar la petición).
  - Mientras el servidor no responde, se pide `GET /api/setup/status` cada 5 s para recuperarse solo.
  - El armazón envuelve `main` en un `fieldset` desactivado sin conexión: las pantallas no tienen que desactivar sus controles de formulario. Los enlaces siguen activos. Lo que se pinte fuera de `main` (diálogos, menús del CDK, panel de subidas) y las acciones que no sean controles de formulario (arrastrar y soltar) deben leer `online()`.
- Nueva versión de la aplicación (`SwUpdate`): aviso «Hay una versión nueva» con «Recargar»; nunca recarga sola con subidas activas.

### 10.2 Accesibilidad, diseño y temas
Decisión del usuario: responsive pensado primero para el móvil; WCAG 2.1 AA básico (teclado, foco visible y contraste) comprobado con axe en los E2E; tema claro y oscuro según el sistema.
- Todo se puede hacer con teclado: orden de tabulación lógico, foco visible (anillo de 2 px con contraste ≥ 3:1), diálogos con `FocusTrap` y devolución del foco, menús y listas con flechas, `Escape` cierra (salvo el aviso de Q62, el enlace o secreto de un solo uso y un diálogo mientras envía).
- En las listas virtuales paginadas, `aria-setsize` es `-1` mientras queden páginas.
- Alternativa al arrastrar: botones «Subir ficheros» y «Subir carpeta».
- Contraste AA en los dos temas (paleta de Tailwind fijada en 0152); tamaño táctil mínimo de 44 × 44 px en el móvil **(propuesta local)**.
- Anuncios para lectores de pantalla (`LiveAnnouncer`) del progreso y del fin de las subidas, de los errores y de los cambios de carpeta.
- Etiquetas accesibles en los iconos; `lang="es"`.

### 10.3 Idioma
Solo español; todos los textos con `$localize` o `i18n` y un fichero de traducción `messages.es.xlf` (idioma de origen `es`). Fechas, tamaños y números con el formato de `es` **(decisión local)**.

Implementado en 0152: `src/locale/messages.es.xlf` se regenera con `npm run i18n` tras cambiar textos; el script (`scripts/i18n.mjs`) quita la posición en el código y ordena por `id`, así que solo cambia cuando cambia un texto. `npm run i18n:check` falla si no coincide con lo extraído y la CI lo ejecuta en el job `frontend`. El test de estructura (`src/testing/structure-rules.ts`) falla además con textos sueltos en plantillas.

## 11. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Dónde |
|---|---|---|
| Unidad (Vitest) | Servicios de `shared/api`, *stores*, mapeo de Problem Details (todos los códigos de §6 tienen texto), adaptador `TusJsClientUploader` (con `tus-js-client`) contra un servidor tus simulado (cortes, `409`, `404`, `401`, `Retry-After`, nada guardado en `localStorage`), cola de subidas, decisión de conflictos (tabla de §5.1), validación de nombres y de rutas de orígenes por plataforma, saneado del nombre de descarga, *guards* por rol, reglas de estructura de §2.2 (sin `[innerHTML]` ni `bypassSecurityTrust*`) | `src/Web/devicecloud-pwa` |
| E2E (Playwright, base de 0014) | Cada issue de pantalla, contra el servidor en contenedores, con datos creados por la API (usuarios, Espacios, ACEs, ficheros subidos con un cliente tus de pruebas en Node) | `tests/E2E` |
| Accesibilidad | En cada pantalla de E5, `@axe-core/playwright` sin infracciones `serious` ni `critical` (WCAG 2.1 A y AA), en tema claro y oscuro (`colorScheme`), y recorridos con teclado de los flujos principales | `tests/E2E` |
| Responsive | Proyectos de Playwright de escritorio (Chromium) y móvil (viewport de un Pixel) | `tests/E2E` |
| Seguridad | Issue 0175: nombres de fichero con HTML y scripts, contenido HTML y SVG subido, cabeceras y CSP, tickets, caché del *service worker* sin datos de la API, fugas por listados, migas, búsqueda, ZIP, miniaturas y Problem Details | `tests/E2E` y `tests/Integration` |

Cada issue de pantalla incluye sus escenarios de error y de permiso denegado en E2E.

## 12. Seguridad del frontal

| Amenaza | Mitigación |
|---|---|
| XSS por nombres de fichero, de carpeta, de usuario o de grupo | Solo interpolación de Angular (escapada); prohibidos `[innerHTML]` y `bypassSecurityTrust*` (test de 0152); CSP estricta de la PWA con **Trusted Types** (`require-trusted-types-for 'script'`, política de Angular) **(decisión local)** |
| XSS por contenido subido (HTML, SVG) | Contenido servido con tipo deducido en el servidor, `nosniff`, CSP `sandbox` y `attachment` salvo la lista blanca ([storage.md §12.4](storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)); la PWA nunca crea objetos locales ni `iframe` sin `sandbox` con ese contenido |
| Robo del access token | Solo en memoria; nunca en la URL ni en el *service worker*. Los tickets de descarga dan acceso a un solo contenido, caducan pronto y se invalidan con la Sesión (Q88) |
| CSRF | La API no usa cookies (solo `Authorization`); la cookie de E1 del flujo de autorización ya exige *antiforgery* |
| Datos en caché tras cerrar sesión o en un equipo compartido | Sin `dataGroups`; *stores* en memoria que se vacían al cerrar sesión; miniaturas como objetos locales revocados |
| Revelar la existencia de lo que no se puede leer | El servidor filtra y responde `404` (Q55, Q90); la PWA usa el mismo texto para `404` en todos los casos |
| *Clickjacking* | CSP `frame-ancestors 'none'` en la PWA |
| Abuso de la cola de subidas | Límites del servidor por usuario ([ingest.md §12](ingest.md#12-subida-interactiva-desde-la-pwa-e5)); concurrencia limitada en el cliente |

**CSP de la PWA** (la sirve el Host, 0035; E5 la fija en 0152) **(decisión local; `style-src` corregido en la revisión del PR #12, N14)**: `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self'; connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types angular angular#bundler devicecloud-sw`. `'unsafe-inline'` vale **solo para estilos**: Angular y el CDK (`Overlay`, posiciones de menús y diálogos, listas virtuales) ponen estilos en línea en los elementos, y un estilo no ejecuta código. Los **scripts** siguen estrictos: `script-src 'self'` sin `'unsafe-inline'` ni `'unsafe-eval'`, con Trusted Types; el build no inserta scripts en línea (sin el `onload` de `inlineCritical`, o con *nonce* si se activa).

> **Decisión del usuario, 2026-12-01** (implementada en 0035). La CSP original tenía `base-uri 'none'`, y eso hacía que el navegador ignorase `<base href="/">`: en una ruta anidada como `/auth/callback`, los scripts se pedían en `/auth/…` y llegaba `index.html` en su lugar. Además, con `require-trusted-types-for 'script'`, el registro del *service worker* falla si solo existen las políticas `angular` y `angular#bundler` (NG05604). Se resuelve así:
> - `base-uri 'self'`.
> - Una política de Trusted Types propia, `devicecloud-sw` (`src/app/core/service-worker-script.ts`). Solo crea el `TrustedScriptURL` de `ngsw-worker.js` y rechaza cualquier otra URL; ese valor es el que recibe `provideServiceWorker`.
> - El resto de la CSP no cambia.
>
> **Cómo debe servirla el Host:**
> - La cabecera `Content-Security-Policy` va en `index.html`, también cuando `index.html` es el *fallback* de una ruta de la SPA (`/login`, `/auth/callback`, `/account`…).
> - Puede ir también en el resto de ficheros estáticos de la PWA.
> - Las respuestas de `/api`, `/connect`, `/uploads` y `/.well-known` no son *fallback* de la SPA: conservan sus propias cabeceras.
> - La suite E2E comprueba esa cabecera (`tests/E2E/specs/csp.spec.ts`) contra el Host.
>
> **Implementado en el Host (0035, parte de servidor):**
> - La imagen del servidor compila la PWA (etapa de build con Node 22) y copia `dist/devicecloud-pwa/browser` a `/app/pwa`, de solo lectura para el usuario `app`. El ajuste `Pwa:RootPath` (`Pwa__RootPath=/app/pwa` en la imagen) indica al Host dónde está.
> - Sin `Pwa:RootPath`, el Host arranca sin servir la PWA (desarrollo y tests de integración que no la compilan). Con `Pwa:RootPath` y sin `index.html` en esa ruta, el Host **no arranca**.
> - Solo los GET y HEAD que no casan con ningún *endpoint* llegan a la PWA. Nunca caen al *fallback*: `/api`, `/connect`, `/uploads`, `/.well-known`, `/health` y `/metrics`.
> - Todos los ficheros de la PWA llevan la CSP y `X-Content-Type-Options: nosniff`; `index.html` lleva además `Cache-Control: no-cache`.
> - `ngsw.json`, `ngsw-worker.js`, `safety-worker.js` y `worker-basic.min.js` llevan `Cache-Control: no-cache` y responden 404 si faltan (sin *fallback*).
> - Caddy (perfil `proxy`) reenvía la CSP del Host sin cambiarla (`deploy/verify-compose.sh proxy`).

## 13. Dependencias abiertas

Todas las preguntas de E5 están resueltas (Q88 en la revisión del PR #12; Q85–Q87 y Q89–Q93 el 2026-11-07, PR #13).

| Pregunta | Efecto en la PWA |
|---|---|
| [Q85](../research/05-preguntas-resueltas.md#q85) | Resuelta: `tus-js-client` detrás de `TusUploader` ([ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md), §5.3) |
| [Q87](../research/05-preguntas-resueltas.md#q87) | Resuelta: mover a otro Espacio exige también `delete` sobre el elemento (§4) |
| [Q88](../research/05-preguntas-resueltas.md#q88) | Resuelta: tickets de descarga cortos para vídeo, audio, PDF, descargas y ZIP |
| [Q89](../research/05-preguntas-resueltas.md#q89) | Resuelta: «Nueva Versión» desde la PWA siempre queda como Versión actual; sin aviso ni «Hacerla actual» (§5.1) |
| [Q90](../research/05-preguntas-resueltas.md#q90) | Resuelta: mismo texto para «no existe» y «no tienes acceso» |
| [Q91](../research/05-preguntas-resueltas.md#q91) | Resuelta: la pantalla de ajustes muestra el catálogo de [settings.md §2](settings.md#2-catálogo-de-ajustes) |
| [Q92](../research/05-preguntas-resueltas.md#q92) | Resuelta: disco del almacén de Blobs «no disponible» con el motor S3 hasta que S1 decida el motor |
| [Q93](../research/05-preguntas-resueltas.md#q93) | Resuelta: la PWA no calcula el hash de lo que sube |

## 14. Ampliaciones de E6

> **Ampliado por E6** (2026-11-09; issues [0210](../../issues/06-agente-pc/0210-mostrar-la-version-del-agente-y-la-pagina-de-instalacion-en-la-pwa.md) y [0211](../../issues/06-agente-pc/0211-configurar-el-limite-de-subida-de-un-dispositivo-desde-la-pwa.md)). El agente PC no tiene UI local: el estado completo se ve en la PWA ([ADR-0031](../adr/0031-agente-pc-como-proceso-del-usuario.md)). Mismas reglas de este documento (Tailwind con el CDK, textos en el fichero de traducción, axe en los E2E, access token solo en memoria).

| Ruta | Pantalla | Quién | API principal | Issue |
|---|---|---|---|---|
| `/devices/install` | Instalar el agente PC: paquetes por plataforma con tamaño, SHA-256 y firma minisign, clave pública, instrucciones y vinculación | Todos | `GET /api/agent-releases`, `GET /api/agent-releases/packages/{fileName}`, `POST /api/devices/link-codes` | 0210 |
| `/devices/{deviceId}/jobs` (copias del Dispositivo; desde `/devices` o, para un administrador, desde los Dispositivos del usuario) | Sección «Agente»: versión, sistema, última conexión, «hay una versión nueva» y «el agente necesita actualizarse» | Propietario; superadmin y admin gestor (lectura) | `GET /api/backup/devices/{deviceId}/status` | 0210 |
| `/devices/{deviceId}/jobs` (no hay pantalla de detalle del Dispositivo) | Sección «Límite de subida» | Propietario (edita); superadmin y admin gestor (lectura) | `GET`/`PUT /api/backup/devices/{deviceId}/settings` | 0211 |

- **Instalar el agente** (0210): una tarjeta por paquete del catálogo (Windows MSI, Linux `.deb`, Linux `tar.gz`) con versión, tamaño, SHA-256 y enlace a su firma `.minisig` (también descargable); La orden de `minisign` solo se muestra si la clave del catálogo (`signingPublicKey`, la línea base64 de 56 caracteres) y el nombre del fichero son seguros de pegar en una terminal; si no, la página avisa y remite a la clave de la documentación. «Descargar» hace `fetch` con `Authorization`, crea un `Blob` y lo guarda con un enlace temporal (`URL.createObjectURL`, revocado al terminar); muestra el progreso y, si el navegador no puede con el tamaño, el error. Instrucciones por plataforma: **verificar la firma minisign antes de extraer o ejecutar** (`minisign -Vm <paquete> -P <clave>`, con la **clave pública** que la página muestra con botón de copiar y que también está en la documentación; decisión del usuario U3, 2026-11-09, revisión del PR #14), instalar sin administrador (MSI por usuario, `tar.gz`) o con `sudo` (`.deb`), activar el arranque (`devicecloud-agent startup enable`) y vincular con `devicecloud-agent link <url>`, que pide el código por teclado (botón «Generar código» de 0037 y la URL del servidor). El SHA-256 se muestra solo para detectar una descarga corrupta, no como prueba de autenticidad. Avisa de que no hay autoactualización y de que la clave de la PWA la sirve el propio servidor: si se sospecha del servidor, hay que compararla con la de la documentación. Si el catálogo está vacío: «Este servidor no tiene paquetes del agente».
- **Sección «Agente»** (0210): versión y sistema que informó el agente, `reportedAt`, distintivo «Hay una versión nueva (x.y.z)» con enlace a `/devices/install` si `updateAvailable`, y aviso de error «Este agente usa un protocolo que el servidor ya no admite: actualízalo» si `protocolRejectedAt` es posterior a la última conexión correcta. Para Dispositivos Android (E7), la misma sección (sin enlace a `/devices/install`, que solo ofrece `devicecloud-agent-pc`).
- **Límite de subida** (0211): selector con «Sin límite», 1, 2, 5, 10, 20 y 50 Mbit/s y «Otro» (en Mbit/s, convertido a bytes por segundo), validado con el rango del servidor (0,524288 a 8589,934592 Mbit/s, con coma o punto decimal); guarda con `If-Match` (`412` → «Alguien lo cambió: recarga» y botón «Recargar», que actualiza el valor y la versión sin tocar lo elegido en el formulario); texto «El agente lo aplica en su siguiente consulta (unos minutos)». El superadmin y el admin gestor lo ven sin poder cambiarlo (`403 device_settings_not_manageable` → mensaje).
- Mensajes de error nuevos en la tabla de §6: `invalid_bandwidth_limit`, `device_settings_not_manageable`, `package_not_found`, `session_kind_not_allowed`.
- **«Ejecutar ahora»** (0169): el texto de ayuda dice que el agente lo ejecuta aunque no se cumplan «solo Wi-Fi» y «solo cargando», igual que `run-now` ([agente-pc.md §5](agente-pc.md#5-pauta-y-condiciones); decisión del agente, revisión del PR #14, N14). Lo añade 0211.
- **Orígenes vaciados**: en el informe, `client_source_suspicious_empty` explica que el agente no envía esos borrados y que, si el origen se vació a propósito, los ficheros se envían a la papelera desde el explorador.
- Las incidencias `client_*` nuevas de E6 ([protocolo-backup.md §8.4](protocolo-backup.md#84-incidencias-del-cliente)) se traducen en el informe de una Ejecución (0170), con un texto que explica qué hacer (p. ej. `client_source_unsupported`: «Las unidades de red no se copian en esta versión»).
- **Rutas de red en los orígenes** (Q100, decisión del usuario del 2026-11-09; cambia 0148 y 0169): el formulario de Jobs (§9) marca como no válida una ruta UNC (`\\servidor\recurso\…` o `//servidor/recurso/…`) en un Dispositivo Windows con el texto «Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo», y el mismo texto se muestra si el servidor responde `400 invalid_client_path` con `reason: "network_path_not_supported"` ([backup.md §14.3](backup.md#143-formato-de-las-rutas-de-los-orígenes)). La ayuda del campo avisa de que una letra de unidad de red (`Z:\…`) no se puede detectar al guardar y que el agente la omitirá con `client_source_unsupported` en el informe.

## 15. Ampliaciones de E7

> **Ampliado por E7** (2026-11-10; issues 0244–0251 y 0253). La misma PWA se empaqueta en el APK con Capacitor ([app-android.md §3](app-android.md#3-la-pwa-dentro-del-apk), [ADR-0033](../adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md)). Las reglas de este documento siguen valiendo (Tailwind con el CDK, textos en el fichero de traducción, axe, *access token* solo en memoria, sin `[innerHTML]`). Lo que cambia o se añade:

### 15.1 La PWA dentro del APK

- **Configuración `android`** del build: `runtime: 'capacitor'`, sin *service worker* (no se crea la política `devicecloud-sw`, que la CSP de la concha no admite), URL base de la API desde la concha (`API_BASE_URL`, `''` en el navegador). Todo lo nativo pasa por `shared/native/` (envoltorio tipado del puente); la prueba de estructura de 0152 comprueba que ninguna otra carpeta importa `@capacitor/*`. En el navegador, el envoltorio responde `notAvailable` y las pantallas de este apartado no aparecen.
- **Inicio de sesión** con el cliente `devicecloud-android` en una Activity propia de la app con un WebView aislado y sin puente (decisión del usuario U1, 2026-11-10; [ADR-0034](../adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md), [identity.md §14.1](identity.md#141-cliente-oauth-devicecloud-android)): `angular-auth-oidc-client` con la autoridad del servidor vinculado; el plugin abre la Activity con la URL de autorización y devuelve la redirección capturada con el evento `authCallback`. En la app, `/login` solo tiene el botón «Iniciar sesión» (sin formulario de contraseña ni `?request`). Antes de canjear se comprueban la `redirect_uri`, `state` e `iss` (si viene) de la redirección; cualquier otra redirección, repetida o tardía se descarta, y el canje tiene un límite de 30 s. Cancelar vuelve a la pantalla de entrada sin aviso. El *refresh token* queda en el almacenamiento del WebView y el de acceso solo en memoria ([app-android.md §3.3](app-android.md#33-sesión)); cerrar sesión también funciona sin red (borra lo local). La Sesión guarda el origen del servidor que la emitió: si no está entre las direcciones configuradas (o no consta), se descarta al arrancar sin enviar nada, y al configurar direcciones se borra si ninguna se conocía ya; si alguna se conocía, se conserva y el origen anotado pasa a ser ese. En el navegador, una Sesión sin origen sigue valiendo.
- **CSP** con los orígenes exactos del servidor vinculado, que pone la concha ([app-android.md §3.2](app-android.md#32-csp)); `frame-src 'none'` y `form-action 'none'`.
- **Descargas y vista previa** (revisión del PR #16, N2): los enlaces con ticket `attachment` (descargas, ZIP, versiones) los abre el navegador del sistema. En el APK no hay `iframe`: imágenes, vídeo y audio se ven con `<img>`/`<video>`/`<audio crossorigin="anonymous">` del servidor (con CORS en los tickets de contenido), y lo que en el navegador se ve en un `iframe sandbox` (texto, HTML y **siempre el PDF**) se abre en el navegador del sistema. En el navegador, la prueba de estructura prohíbe cualquier `iframe` del mismo origen sin `sandbox`. Restaurar en el móvil es descargar desde aquí (no hay restauración desde el plugin en E7).
- **Versión**: aviso «Actualiza la app» si el servidor es más nuevo que la app, y «El servidor tiene una versión anterior» si es al revés ([app-android.md §3.1](app-android.md#31-origen-carga-y-navegación)). Entre `x.y.z-rc.1` y `x.y.z` manda la versión final. En «Este móvil» no se muestra: allí solo el puente dice si hay versión nueva, y la sección vuelve a preguntarle al recuperar la conexión, cuando el estado del móvil la anuncia (`updateAvailable`) y al volver a primer plano; con el aviso o un error a la vista no dice «La app está al día».
- «Copiar ahora»: «empezará en unos segundos» caduca a los 30 s sin progreso («Android decide el momento») y sin red dice que empezará cuando vuelva la conexión. Cuando lo pulsado desaparece (vincular, desvincular, «Volver a conceder», «Descargar»), el foco pasa al título o al resultado.

### 15.2 Pantallas nuevas (solo en el APK)

| Ruta | Pantalla | API o puente | Issue |
|---|---|---|---|
| `/setup/server` | «Conectar con tu servidor»: URL principal y alternativa, ayuda sobre la CA propia del perfil LAN (Q107) | `configureServer` | 0244 |
| `/this-device` | «Este móvil»: estado de la vinculación y de la credencial (sin secretos), Jobs con su próxima y última Ejecución, orígenes con su permiso y su sonda, avisos, batería (con la oferta opcional de la exención y su explicación), permiso de notificaciones, «Copiar ahora», «Detener», versión y actualización | `getDeviceStatus`, `runNow`, `stopRun`, `requestBatteryExemption`, `requestNotificationPermission`, `openNotificationSettings`, evento `runProgress`, `GET /api/backup/jobs`, `checkForUpdate`, `downloadUpdate`, `installUpdate`, `POST /api/devices/link-codes`, `GET /api/devices` | 0247, 0249, 0251 |
| `/this-device/link` | Vinculación automática: nombre propuesto editable (hasta 60 caracteres, limpiado como lo hará el plugin: sin comillas ni invisibles y con los espacios juntos; con esa misma normalización se marca el Dispositivo «Probable») y, tras el canje, la confirmación nativa con la cuenta dueña (si se rechaza, el Dispositivo se revoca); revinculación, «Terminar la vinculación» tras una respuesta perdida eligiendo el usuario el Dispositivo de una lista (siempre que el código es para un Dispositivo existente, revincular o forzar, `link` recibe `relinkDeviceId`; rechazar la confirmación de un Dispositivo existente no revoca: se le dice que sigue pendiente de volver a vincularse y puede reintentar, Q148.3. Lo decide `data.existingDevice` del rechazo y, si falta, la pantalla lo deduce de la acción pulsada), y «Vincular como Dispositivo nuevo» si está revocado | `link`, `POST /api/devices/link-codes`, `POST /api/devices/{id}/force-relink` | 0247 |
| `/this-device/unlink` | Desvincular: «Revincular más tarde» (por defecto), «Revocar» y «Solo en este móvil» | `unlink` | 0247 |
| `/setup/server/unlink` | Desvincular este móvil sin Sesión (Q148.2): solo «Solo en este móvil», con la confirmación nativa y sin ninguna petición autenticada ni al servidor anterior; «Revincular más tarde» y «Revocar» se explican con un enlace a iniciar sesión o, si hay Sesión, con el aviso de entrar con la cuenta del móvil. El aviso «otra cuenta» de `/this-device` (y de sus pantallas) enlaza aquí. Al terminar vuelve a `/setup/server` | `getDeviceStatus`, `unlink` (`mode: 'local'`) | 0247 |

- **Cambiar de servidor** (0244): en la app, `/login` y «Cuenta» enlazan a `/setup/server`. Con el móvil vinculado, el puente responde `server_change_requires_unlink`; la pantalla lo explica y enlaza a `/this-device/unlink` si hay Sesión y a `/setup/server/unlink` si no la hay (Q148.2).
- **Formulario de Jobs** (0169) para **este** móvil: botones «Elegir carpeta…», «Elegir fichero…» (decisión del usuario U3, 2026-11-10), «Cámara y galería» y «Ruta (acceso a todos los archivos)», esta última oculta en Android 10 sin el modo heredado ([app-android.md §4.2](app-android.md#42-selector)); para otros Dispositivos, la ruta a mano como hasta ahora. Al añadir «Cámara y galería», el formulario **propone `keep`** y explica la diferencia con `propagate` («Liberar espacio» de Google Fotos o la papelera de la galería borran del móvil lo que sigue en el servidor); el usuario puede elegir `propagate` (decisión del usuario U2, 2026-11-10). «Volver a conceder» reabre el selector en la misma URI y solo acepta la idéntica. `clientPath` se guarda byte a byte, sin normalizar. Al guardar un Job o pulsar «Ejecutar ahora», la PWA llama a `refreshJobs()` (0248).
- Orígenes del móvil (0248): los botones salen solo si el Dispositivo del Job es el `deviceId` del puente. Cada elección rellena la primera fila sin ruta o añade una, con el nombre que da el selector. Una URI elegida se muestra como «almacenamiento/ruta» (sin la URI) con «Quitar este origen», y «Volver a conceder» si el Job ya la tenía guardada. «Ruta (acceso a todos los archivos)» abre los ajustes de Android y, con el acceso concedido, ofrece elegir carpeta o fichero. Sin el permiso de fotos y vídeos no se añade «Cámara y galería». En «Este móvil», «Volver a conceder» sale en cada origen al que le falta un permiso, con la URI leída de `GET /api/backup/jobs`, y después llama a `refreshJobs()`. En la app, guardar, «Ejecutar ahora», activar, desactivar o eliminar un Job de este móvil llama a `refreshJobs()`.
- «Este móvil», estado de las copias (0249): la última Ejecución correcta y el retraso (`overdueSince`) se leen del servidor; la fecha es el campo `lastSuccessfulRunAt` del Job de la API (null: todavía ninguna); si el servidor no da el campo no se afirma nada y, sin servidor, se dice que no está disponible. La web no la calcula. El aviso de retraso solo sale sin exención. «Detener» (`stopRun`, sin Job) aparece con una Ejecución en curso. De la cuota se dice cuánto falta (`missingBytes` del aviso) si el servidor lo dio. Con una app sin el método (`UNIMPLEMENTED`) se pide actualizarla.
- Las rutas de notificación (`device-status`, `job-runs`, `pending-deletions`, `relink`, `update`) se traducen a estas pantallas y a las de Jobs (0170, 0171) (0250).
- Tocar una notificación cuya pantalla ya está abierta vuelve a navegar a ella (`onSameUrlNavigation: 'reload'`, solo en esa navegación). El detalle de un Job y el de una Ejecución releen entonces, y también al volver a primer plano, sin vaciar lo que muestran; si la lectura falla se queda lo que había. Antes de abrir un Job o una Ejecución se comprueba que la cuenta con Sesión es la dueña de la vinculación del móvil (`getDeviceStatus().ownerUserName`); si es de otra cuenta, la notificación lleva a «Este móvil» (sin Sesión se conserva la ruta, y si el estado no se puede leer se navega igual).

### 15.3 Cambios en pantallas existentes

- **Instalar el agente** (`/devices/install`, 0210): tarjeta del **APK** con versión, tamaño, SHA-256, firma `.minisig` y la **huella del certificado de firma** (`signingCertificateSha256`), con instrucciones para la primera instalación: descargar en el móvil, permitir «instalar apps desconocidas» para el navegador, y comprobar la huella con `apksigner verify --print-certs` o la firma con `minisign` en un PC (0253). La tarjeta avisa, a la vista, de que la huella y la clave las sirve el propio servidor y hay que compararlas con las de la documentación; una huella que no tenga el formato de 32 pares hexadecimales en mayúsculas separados por `:` no se muestra. Sin entrada `apk` en el catálogo: «Este servidor no tiene la app Android». Dentro de la app no se ofrece ninguna descarga (las `blob:` no funcionan en el WebView): se remite al navegador.
- **Informe de una Ejecución** (0170): texto de `client_source_access_lost` («La app perdió el permiso sobre este origen: vuelve a elegir la carpeta o concede el acceso desde "Este móvil". No se ha borrado nada»), seguido de «En "Cámara y galería", puede faltar el permiso de ubicación de las fotos» (Q147: el código no lo distingue) (0253).
- **Sección «Agente»** de un Dispositivo Android (0210): la misma, con la versión como `devicecloud-android x.y.z (arquitectura)` (0253).
- Mensajes nuevos en la tabla de §6 para los códigos del puente ([app-android.md §9](app-android.md#9-puente-api-del-plugin)).

## 16. Ampliaciones de E8

> **Ampliado por E8** (2026-11-11; issues [0292](../../issues/08-mcp/0292-crear-la-bandeja-de-aprobaciones-en-la-pwa.md)–[0294](../../issues/08-mcp/0294-gestionar-las-conexiones-de-ia-desde-la-pwa.md) y [0301](../../issues/08-mcp/0301-elegir-la-aprobacion-fuera-de-banda-al-emitir-tokens-de-ia-en-la-pwa.md)). Decisiones del usuario: bandeja de aprobaciones con contador (push y webhooks son de E9), consentimiento con la selección de alcance ([ADR-0035](../adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)) y aprobación solo por el dueño en Sesión `Pwa` ([ADR-0036](../adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md)). Las reglas de este documento siguen valiendo; en particular, todo texto que venga de una IA, de un cliente OAuth o de un nombre de fichero se pinta como texto (sin `[innerHTML]`, 0152). Servidor: [approvals.md §10](approvals.md#10-api-rest) e [identity.md §15](identity.md#15-ampliaciones-de-e8).
>
> **Resoluciones del usuario del 2026-11-11** (después del PR #18): la contraseña al aprobar operaciones sensibles (Q117, [ADR-0037](../adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)) y el rechazo de solicitudes ajenas por el superadmin con aviso al dueño (Q113) los implementa [0306](../../issues/08-mcp/0306-pedir-la-contrasena-y-mostrar-los-rechazos-del-superadmin-en-la-bandeja.md) (§16.2); el alta de clientes OAuth confidenciales con el secreto mostrado una vez y su rotación (Q118), [0309](../../issues/08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md) (§16.6).

### 16.1 Rutas nuevas

| Ruta | Pantalla | Quién | API principal | Issue |
|---|---|---|---|---|
| `/approvals` | Bandeja de aprobaciones: pendientes primero, con su caducidad; filtro por estado; el superadmin además «Todas» (puede rechazar las ajenas, no aprobarlas: Q113) | Todos (las suyas); superadmin (todas) | `GET /api/approvals`, `GET /api/approvals/summary` | 0292 |
| `/approvals/:id` | Detalle: qué pide la IA (resumen del servidor), quién la pide (Token o cliente, con su nombre), objetivos con su estado actual y rutas recortadas, caducidad; «Aprobar» y «Rechazar» | El dueño; el superadmin ve las ajenas solo con «Rechazar» (Q113) | `GET`, `POST …/approve`, `POST …/reject` | 0292 |
| `/consent` (E1) | Consentimiento con la selección de carpetas y acciones | Usuario que autoriza | `GET /api/auth/consent/{requestId}`, `POST /api/auth/consent` | 0293 |
| `/account/connections` | Conexiones de IA: clientes con su alcance, último uso y Sesiones; editar el alcance y «exigir aprobación fuera de banda»; revocar; cómo conectar un cliente (URL de `/mcp`) | Todos | `/api/me/connections` | 0294 |
| Tokens (E1, 0037) | Emisión de un Token de IA con la casilla «Exigir aprobación fuera de banda», marcada por defecto, y su cambio en Tokens ya emitidos (U3) | Todos | `POST /api/tokens`, `PATCH /api/tokens/{id}` | 0301 |
| `/admin/oauth-clients` (E1, 0038) | Alta con el tipo de cliente (público o confidencial), secreto mostrado una vez y «Rotar secreto» (Q118) | Superadmin | `POST /api/admin/oauth-clients`, `POST …/{clientId}/secret` | 0309, 0310 |

### 16.2 Bandeja de aprobaciones
- **Contador** en la navegación (barra lateral y barra inferior, 0153) con `GET /api/approvals/summary`, que se pide al entrar, al volver a la pestaña (`visibilitychange`) y cada 60 s mientras la PWA está visible (**propuesta local**); sin *polling* con la pestaña oculta. E9 añadirá el aviso por Web Push.
- **Detalle** (revisión del PR #18): el resumen del servidor; **aparte**, en un recuadro rotulado «Texto proporcionado por la IA», los textos libres que escribió la IA (`aiText`: nombres de Jobs, de Tokens, de ficheros o carpetas nuevos, nombres visibles…) (N5); en `set_acl`, el principal resuelto con su `userName` y su `displayName` o «no existe», y `share` y `admin` destacados si se conceden; en `write_file`, el tamaño, el SHA-256 y un fragmento saneado (N9); en `move_node`, los lectores nuevos (U5); en Jobs, los avisos de N4; y, si existe, el aviso de una solicitud igual que empezó y no se sabe si llegó a completarse, interrumpida o aún en ejecución pasado el tiempo límite (N7). `requester.kind` se muestra como «Token de IA» (`token`), «Cliente OAuth» (`clientGrant`) o «Credencial de IA» (cualquier otro). Si `aiText` llega con otra forma que `[{label, value}]`, se enseña en crudo y saneado dentro del mismo recuadro. Si al releer (volver a la pestaña o reintentar) cambia el `viewHash` de una pendiente, se avisa con «Ha cambiado desde que la abriste; revísala otra vez», se cierra el diálogo abierto y hay que revisarla de nuevo antes de aprobar.
- **Textos enteros y comillas**: lo que se aprueba (resumen, rutas, avisos, nombres y texto de la IA) no se recorta; a partir de 300 caracteres va en un bloque con desplazamiento, enfocable y con nombre (`app-long-text`). Si el `preview` de un fichero llega cortado por el servidor, no se presenta como entero. Todo texto ajeno se sanea (formato, U+061C, U+00AD y el bloque de etiquetas U+E0000–U+E007F) y, entrecomillado, usa `quoted()` («»; las comillas interiores pasan a ‹›), también en los nombres de Token.
- **Foco**: el diálogo lleva `aria-describedby` con lo que se aprueba; al cancelar el foco vuelve al botón que lo abrió y, tras decidir, va al panel del secreto, al aviso o al estado.
- **Fallos**: cada código que puede dar una operación aprobable tiene texto propio (`approval-labels.ts`). Con `timeout` y `execution_failed` no se sabe si llegó a hacerse algo y se pide comprobarlo (en `identity.issue_token`, con enlace a Tokens). Un `503` dice que la solicitud sigue pendiente. Un `reauthentication_required` en una solicitud que no pedía contraseña relee el detalle y lo explica.
- **Resultado y solicitud igual**: del resultado público solo se muestra `finalName`; el aviso de la solicitud igual enlaza con ella.
- **Bandeja**: un fallo en «Cargar más» conserva la lista y ofrece «Reintentar»; `invalid_cursor` recarga desde el principio; volver a la pestaña relee la primera página sin recortar lo ya cargado.
- **Aprobar** abre un diálogo de confirmación que repite el resumen y, en las operaciones destructivas, exige marcar «Entiendo lo que se va a hacer» **(decisión local)**. Envía `If-Match` con la versión, el `paramsHash` y el `viewHash` del detalle cargado. Ante `409 approval_stale`, muestra la vista nueva con «Ha cambiado desde que la abriste; revísala otra vez» y no aprueba (N6). Respuestas: `409 approval_expired` → «Ha caducado; la IA tendrá que pedirla otra vez»; `409 approval_not_pending` o `412` → recarga el detalle («Ya se decidió en otro sitio»); resultado `failed` → el motivo traducido (p. ej. `approval_target_changed`: «Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada»); `interrupted` → «No sabemos si se completó: comprueba el resultado».
- **Secretos mostrados una vez** (`shownOnce`): el secreto de un Token emitido o el enlace de una Invitación aparecen en un panel con «Copiar» y el aviso de que no se volverán a mostrar ni los verá la IA; no se guardan en el *store* tras cerrar el panel. Mientras viaja la aprobación de `identity.issue_token` o `identity.manage_user`, salir o cerrar la pestaña avisa. Si la solicitud acaba en hecho (o `interrupted`) sin que el secreto se haya enseñado, se dice al dueño que ya no se puede ver y qué hacer (revocar el Token en `/tokens` y pedir otro, o generar otro enlace desde la ficha del usuario). En `executing` se relee a los 2 s, doblando hasta 30 s, solo con la pestaña visible y sin salir de la pantalla.
- **Superadmin**: la pestaña «Todas» lista las de todos con el dueño; el detalle de una ajena no tiene «Aprobar» (`canDecide = false`) pero sí **«Rechazar»** (`canReject = true`) como freno de emergencia (Q113), con un diálogo que avisa de que rechazar no ejecuta nada y de que el dueño verá que la rechazó el superadmin.
- **Contraseña al aprobar** (Q117, ADR-0037): si el detalle trae `requiresReauthentication`, el diálogo de aprobación añade un campo de contraseña (`type="password"`, `autocomplete="current-password"`) y el texto «Para aprobar esta operación tienes que volver a escribir tu contraseña». Al confirmar, la PWA llama a `POST /api/auth/reauthenticate` con `{password, purpose: "approval", targetId}` y, con la prueba, a `POST …/approve` con `reauthProof`. La contraseña y la prueba viven solo en el componente del diálogo: no se guardan en el *store* ni en el almacenamiento y se borran al cerrarlo. `400 invalid_current_password` marca el campo («Contraseña incorrecta»); `403 account_locked` muestra «Tu cuenta está bloqueada temporalmente; vuelve a intentarlo en N minutos» y cierra el diálogo; `403 reauthentication_invalid` pide la contraseña otra vez. Si la aprobación falla después (`409`, `412`), la siguiente vez vuelve a pedir la contraseña.
- **Aviso de rechazo del superadmin** (Q113): con `rejectedBySuperadmin > 0` en el resumen, la bandeja muestra arriba «El superadmin rechazó N solicitudes de tus IA» y la lista marca esas solicitudes; el detalle dice «Rechazada por el superadmin «nombre» el …» y, al abrirlo, la PWA llama a `POST /api/approvals/{id}/acknowledge`. El contador de la navegación suma esos avisos a las pendientes.
- Un `user` sin solicitudes ve la bandeja vacía con una explicación breve de qué es.

### 16.3 Consentimiento
- Amplía `/consent` de 0038: arriba, el **cliente** (nombre saneado y truncado, `client_id`, dominio de la `redirect_uri`, quién lo registró y cuándo); en medio, la **selección de alcance** con el selector de carpetas de 0155 limitado a las que tienen `token.issue` (consulta `permissions/mine`) y casillas de acciones agrupadas («Ver y descargar», «Ver Versiones anteriores», «Crear y modificar», «Mover y renombrar», «Enviar a la papelera y borrar definitivamente», «Restaurar», «Gestionar copias de seguridad»); abajo, el aviso fijo de lo que **nunca** podrá hacer sin una aprobación aparte.
- Casilla «Exigir que apruebe en Device Cloud las acciones destructivas (recomendado si el cliente funciona sin supervisión)», desmarcada por defecto en el consentimiento (U3).
- Con una concesión vigente, la pantalla parte de su alcance. «Aprobar» queda deshabilitado sin al menos una carpeta y una acción.
- Errores del servidor (`grant_scope_required`, `forbidden_scope_action`, `invalid_scope`, `node_action_denied`) marcan el campo con el motivo; con `nodeId`, `invalid_scope` marca esa carpeta como «en la papelera».
- Tras un `412 grant_version_mismatch` se muestra la «Concesión vigente» (el mismo componente que en §16.4, con «Se quitará») junto a lo que la persona había marcado y hay que volver a aprobar. Con `consent_request_invalid` solo se muestra que la solicitud no es válida, ha caducado o ya se ha respondido. Si la respuesta no trae `client.registeredBy`, se dice solo «Registrado el …». Si la recarga tras el `412` falla, no se muestra ninguna «Concesión vigente» y se dice que no se pudo volver a leer. Un `invalid_scope` sin `nodeId` con más de 50 carpetas elegidas dice que son demasiadas. Al terminar la Sesión o cambiar de persona se cierran los diálogos abiertos (la pantalla está fuera de `Shell`) y se descarta todo lo de quien estaba (carpetas elegidas, concesión, errores y respuestas en vuelo); queda lo que pide la aplicación, y quien entre después empieza de cero con su propia concesión. Un secreto de un solo uso (Token, enlace de invitación o de restablecimiento, código de vinculación) que llega cuando quien lo pidió ya no está no se muestra, ni a quien venga después.

### 16.4 Conexiones de IA
- Lista de concesiones con el cliente, las carpetas (rutas recortadas; las que ya no existen, marcadas), las acciones, el último uso y el número de Sesiones activas.
- Si dos clientes comparten nombre y dominio se muestra además su `client_id` (también en los nombres accesibles y en el diálogo de revocar). Si la carga falla hay «Reintentar».
- La entrada está en `/account`. El editor es un diálogo (se cierra con la Sesión); ampliar se ve antes de guardar y reducir no pide confirmación; un `404 grant_not_found` al guardar o revocar quita la conexión con «Esta conexión ya no existe».
- **Editar** abre el mismo selector que el consentimiento (`PUT` con `If-Match`; ante `412`, recarga, conserva lo elegido, §2.3, y muestra la «Concesión vigente» con «Se quitará» en lo que se perdería al guardar y la aprobación fuera de banda si difiere de la elegida; tras un `412` o un `404`, al cerrar el editor la lista se vuelve a pedir al servidor). **Revocar** pide confirmación y avisa de que el cliente tendrá que volver a pedir acceso y de que sus solicitudes pendientes se cancelarán.
- **Cómo conectar**: la URL de `/mcp` sobre el origen que sirve la PWA (en la app, el servidor configurado), porque ninguna API da las URL públicas a un usuario; con botón de copiar y una explicación breve de las dos formas: un cliente OAuth registrado por el superadmin o un Token de IA (enlace a la pantalla de Tokens de 0037).

### 16.5 Errores nuevos (tabla de §6)

| `code` | Mensaje |
|---|---|
| `approval_expired` | «La solicitud ha caducado» |
| `approval_not_pending` | «La solicitud ya se ha decidido» |
| `approval_params_mismatch` | «La solicitud ha cambiado; vuelve a abrirla» |
| `approval_stale` | «Ha cambiado desde que la abriste; revísala otra vez» |
| `approval_owner_only` | «Solo su dueño puede decidir esta solicitud» |
| `grant_scope_required` | «Elige al menos una carpeta y una acción» |
| `grant_version_mismatch` | «Otra persona cambió esta conexión; revisa los datos» |
| `reauthentication_required` / `reauthentication_invalid` | «Vuelve a escribir tu contraseña para aprobar» (Q117) |
| `account_locked` | «Tu cuenta está bloqueada temporalmente» (Q117) |
| `client_not_confidential` | «Este cliente no tiene secreto» (Q118) |
| `client_type_immutable` | «El tipo de cliente no se puede cambiar; registra otro» (Q118) |

### 16.6 Clientes OAuth confidenciales (Q118)
Amplía `/admin/oauth-clients` de 0038 (issue [0309](../../issues/08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md); servidor en [identity.md §15.9](identity.md#159-clientes-oauth-confidenciales-q118)):
- El alta tiene un selector «Tipo de cliente»: «Público (aplicaciones de escritorio o de línea de órdenes, sin secreto)», por defecto, o «Confidencial (servicios web que guardan un secreto, como el conector de claude.ai)». Con «Confidencial», las `redirect_uri` de *loopback* se marcan como no admitidas antes de enviar.
- Tras el alta de un confidencial, un panel muestra el `client_id` y el **secreto** con «Copiar» y el aviso «No se volverá a mostrar. Si lo pierdes, rota el secreto». El secreto no se guarda en el *store* y desaparece al cerrar el panel, como el de los Tokens (0037).
- La regla de *loopback* se aplica también al editar las `redirectUris` de un confidencial (N5).
- El listado muestra el tipo y, en los confidenciales, la fecha de la última rotación; «Rotar secreto» (issue [0310](../../issues/08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md), rotación sin solape decidida por el usuario, D3) pide confirmación avisando de que el secreto anterior deja de valer al momento y de que se cerrarán todas las conexiones del cliente, y muestra el secreto nuevo en el mismo panel.
- Alta confidencial, rotación y emisión de un Token en `/tokens`: sin respuesta o con un `5xx` (el proxy perdió la respuesta, o falló después de guardar) no se sabe si se hizo; se relee la lista y se avisa de que puede haberse hecho y el secreto estar perdido (`mayHaveBeenDone`, `core/http/api-error.ts`).

## 17. Ampliaciones de E9

> **Ampliado por E9** (2026-11-11; issues [0336](../../issues/09-notificaciones/0336-crear-el-centro-de-avisos-en-la-pwa.md)–[0339](../../issues/09-notificaciones/0339-mostrar-los-avisos-del-sistema-y-la-lista-permitida-al-superadmin.md) y [0341](../../issues/09-notificaciones/0341-activar-los-avisos-en-este-movil-desde-la-pwa-del-apk.md)). Servidor: [notifications.md](notifications.md). Las reglas de este documento siguen valiendo (Tailwind con el CDK, textos en el fichero de traducción, axe, *access token* solo en memoria, sin `[innerHTML]`): los títulos y resúmenes de los avisos se pintan como texto.

### 17.1 Rutas nuevas

| Ruta | Pantalla | Quién | API principal | Issue |
|---|---|---|---|---|
| `/notifications/:noticeId` | Sin pantalla propia: marca el aviso como leído y redirige a su enlace (destino de Web Push, N6) | Todos | `POST /api/notifications/inbox/{id}/read`, `GET /api/notifications/inbox/{id}` | 0336 |
| `/notifications` | Centro de avisos: lista por fecha con no leídos destacados, «Marcar todo como leído», enlace de cada aviso | Todos | `GET /api/notifications/inbox`, `…/summary`, `…/read` | 0336 |
| `/account/notifications` | Avisos: tipos activados (con los obligatorios fijos), «Avisos en este navegador», webhooks (ntfy y JSON firmado), canal de este móvil (solo en el APK), tipos por canal, «Probar», reactivar, borrar, «Ocultar nombres», rotar el secreto | Todos (los tipos `system.*`, solo el superadmin) | `/api/notifications/preferences`, `/api/notifications/channels*` | 0337, 0338, 0341 |
| `/admin/notifications` | Estadísticas de entrega, rotación de las claves VAPID y enlace a la lista permitida | Superadmin | `/api/admin/notifications/*` | 0339 |
| `/admin/settings` (0167) | Editor de la lista permitida (tipo `destination-list`) | Superadmin | `/api/admin/settings` | 0339 |

### 17.2 Contador y navegación
- La campana de la navegación (0153) muestra la suma de avisos no leídos y del contador de la bandeja de aprobaciones (§16.2); se pide al entrar, al volver a la pestaña y cada 60 s con la pestaña visible (**propuesta local**, la misma cadencia que §16.2).
- Un aviso abre su enlace (ruta de la lista cerrada de [notifications.md §7.3](notifications.md#73-enlaces-profundos)) y se marca leído. La PWA nunca navega a una URL que venga en un aviso: construye la ruta a partir de `route` y `params` validados.

### 17.3 Web Push en el navegador (*service worker*)
- Complementa a [ADR-0027](../adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md) (ADR-0038): el *service worker* de Angular recibe el *push* y muestra la notificación (`notification` y `data.onActionClick`); sigue **sin** `dataGroups` ni caché de la API.
- «Avisos en este navegador» pide el permiso con un gesto del usuario, obtiene la clave (`GET …/web-push/key`), llama a `SwPush.requestSubscription({serverPublicKey})` y envía la suscripción con `PUT …/channels/web-push`. Al arrancar con sesión iniciada, si hay suscripción, la vuelve a enviar con `renewOnly: true` (renueva `LastSeenAt` y la liga a la Sesión nueva, Q124) **solo si el servidor confirma que ya era del usuario actual**; si responde `409 subscription_not_owned` (era de otro usuario o ya no existe), hace `SwPush.unsubscribe()` y ofrece «Avisos en este navegador» (N13, revisión del PR #20). Si su clave no coincide con la del servidor (rotación), se da de baja y se vuelve a suscribir; atiende `SwPush.pushSubscriptionChanges`.
- **Cerrar sesión**: antes de revocar la Sesión, `POST …/web-push/unregister` y `SwPush.unsubscribe()`.
- El enlace de una notificación Web Push es siempre `/notifications/{noticeId}` (N6): esa ruta marca el aviso como leído y redirige a su enlace de la lista cerrada; un aviso de otro usuario o inexistente muestra el texto común de «no existe» y lleva al centro de avisos. `SwPush.notificationClicks` con la PWA abierta hace lo mismo.
- Permiso denegado o navegador sin soporte (o el APK, sin *service worker*): la opción aparece desactivada con la explicación; en el APK se ofrece el canal del móvil (§17.5).

### 17.4 Webhooks
- Alta con formato (ntfy o JSON firmado), URL y, en ntfy, el token opcional. Errores de §8.5 de notifications.md con el motivo traducido (p. ej. `private_address_not_allowlisted`: «Esa dirección es de una red privada: pide al superadmin que la añada a la lista permitida»).
- En JSON firmado, el secreto se muestra **una vez** en un panel con «Copiar» y las instrucciones de verificación (firma `v1`, marca de tiempo de 5 minutos, `DeviceCloud-Delivery` para descartar repetidos); no se guarda en el *store* y desaparece al cerrar el panel, como los Tokens (0037). «Rotar secreto» avisa del solape de 24 h.
- La URL guardada solo se ve como `displayUrl`.
- «Ocultar nombres» aparece marcado por defecto si el destino es público y desmarcado si está en la lista permitida, con el texto «Los avisos llegarán sin los nombres de tus Dispositivos y Espacios» (decisión del usuario U2, 2026-11-14).

### 17.5 En el APK
- «Avisos en este móvil» crea el canal Android del Dispositivo vinculado (`deviceId` de `getDeviceStatus`) y pide `POST_NOTIFICATIONS` si falta. Rutas de notificación nuevas en la lista cerrada de la concha: `approval`, `approvals`, `inbox`, `files`, `account`, `health`, `notification-settings` ([app-android.md §19](app-android.md#19-ampliaciones-de-e9)).

### 17.6 Errores nuevos (tabla de §6)

| `code` | Mensaje |
|---|---|
| `invalid_webhook_url` | «La dirección no es válida» con el motivo (solo `https`, sin usuario ni contraseña…) |
| `webhook_destination_not_allowed` | «No se puede enviar a esa dirección» con el motivo |
| `invalid_push_subscription` | «Este navegador no se puede suscribir a los avisos» |
| `channel_limit_reached` | «Has llegado al máximo de canales de este tipo» |
| `channel_disabled` | «El canal está desactivado: reactívalo antes de probarlo» |
| `channel_test_rate_limited` | «Has probado este canal demasiadas veces; espera un poco» |
| `notification_type_mandatory` | «Este aviso no se puede desactivar» |
| `device_not_android` / `channel_already_exists` | «Este Dispositivo no es un móvil Android» / «Este móvil ya tiene sus avisos activados» |
| `invalid_channel_name` | «El nombre del canal no es válido» |
| `notification_type_not_allowed` | «Ese aviso no está disponible para tu rol» |
| `webhook_not_signed` | «Este canal no usa firma: no hay secreto que renovar» |
| `subscription_not_owned` | «Esta suscripción es de otro usuario; vuelve a activar los avisos en este navegador» |
| `channel_not_found` | «El canal ya no existe» (se recarga la lista) |
| `invalid_cursor` | «La lista se recarga desde el principio» (como en §6) |

## 18. Ampliaciones de E10

> **Ampliado por E10** (2026-11-23; issues [0389](../../issues/10-export-disco/0389-crear-las-pantallas-de-destinos-de-export-en-la-pwa.md)–[0391](../../issues/10-export-disco/0391-mostrar-el-export-en-el-panel-de-salud-y-los-avisos-de-la-pwa.md)). Servidor: [replication.md](replication.md). Las reglas de este documento siguen valiendo (Tailwind con el CDK, textos en el fichero de traducción, axe, *access token* solo en memoria, sin `[innerHTML]`).

### 18.1 Rutas nuevas

| Ruta | Pantalla | Quién | API principal | Issue |
|---|---|---|---|---|
| `/exports` | Discos de export: lista con estado, conexión, último export, atraso y espacio libre | Todos (cada uno los de sus PCs); superadmin, también los del servidor | `GET /api/exports/targets` | 0389 |
| `/exports/new` | Alta en pasos: ubicación (servidor solo para el superadmin; PCs propios Windows o Linux) → disco detectado → alcance (selector de Espacios, carpetas y ficheros con las reglas de E5) → Versiones → volcado (solo servidor completo) → disparo y pauta → verificación y papelera → **aviso de export en claro** con casilla obligatoria → contraseña si lleva volcado | Igual | `GET /api/exports/candidates`, `POST /api/exports/targets`, `POST /api/auth/reauthenticate` | 0389 |
| `/exports/:targetId` | Detalle y edición, «Exportar ahora» (con perfil sobrescrito opcional), «Verificar todo», desactivar, dar de baja, adoptar un disco no reconocido, Ejecuciones | Dueño del Destino o superadmin (servidor) | `/api/exports/targets/{id}*` | 0389, 0390 |
| `/exports/runs/:runId` | Informe: estado, motivo, recuentos, verificación, nombres codificados, incidencias por páginas | Igual | `GET /api/exports/runs/{id}`, `…/issues` | 0390 |
| `/admin/health` (0168) | Sección «Export a disco» | Superadmin | `GET /api/admin/health/replication` | 0391 |

**Navegación**: «Discos de export» dentro de Dispositivos (barra lateral y barra inferior); en el APK no aparece (Android no exporta en el MVP) **(decisión local)**.

**Revisión del PR #22**:
- **«Al conectar» en el servidor** (U3): si el candidato o el Destino del servidor no tiene `fsUuid` (`hasFsUuid = false`), la opción aparece **desactivada** con el texto «No disponible: el servidor no puede identificar este disco de forma segura. Usa el disparo manual o programado.» El manual y el programado funcionan.
- **Raíces sin acceso**: en la lista y en el detalle, una raíz que quien mira no puede leer se muestra como «sin acceso» (sin nombre ni ruta).
- **Disco con carpeta previa**: al registrar un disco con un `DeviceCloud-Export/` ajeno, el asistente avisa «Hay una copia anterior en este disco: se renombrará a DeviceCloud-Export.previo-<fecha> y no se borrará».
- **Tras reconstruir**: los Destinos `Disabled(server_restored)` muestran «Desactivado tras restaurar el servidor: reactívalo cuando hayas comprobado el disco» con el botón «Reactivar».
- **Panel de salud**: un Destino con `dumpStaleSince` muestra «El volcado del disco es del {fecha}: el último export no se completó».

### 18.2 Aviso de export en claro
Decisión del usuario: al registrar el disco, un panel destacado dice «Este export se guarda **sin cifrar**: quien tenga el disco podrá abrir todos los ficheros que copies. Te recomendamos cifrar el volumen con BitLocker (Windows), VeraCrypt o LUKS (Linux) antes de usarlo.» con enlace a la guía y una casilla «Lo entiendo» que habilita «Registrar». Con volcado, añade: «El volcado incluye la base de datos (usuarios, permisos y auditoría), sin claves, Sesiones ni contraseñas.»

### 18.3 Reautenticación
Con volcado (registrar, activarlo, *override* que lo añade, adoptar), la PWA pide la contraseña con el diálogo de 0306 y `purpose: "export_dump"`; el resto del flujo es el de la aprobación de operaciones sensibles (la prueba solo vive en memoria y se descarta al usarla).

### 18.4 Errores nuevos (tabla de §6)

| `code` | Mensaje |
|---|---|
| `disk_not_connected` | «El disco no está conectado» |
| `disk_already_registered` | «Este disco ya está registrado como otro destino de export» |
| `export_run_active` | «Ya hay un export en curso en este disco» |
| `invalid_profile` | «La configuración no es válida» con los motivos traducidos (`dump_requires_full_server`: «El volcado solo es posible con el servidor completo»…) |
| `plaintext_not_acknowledged` | «Confirma que has leído el aviso de export sin cifrar» |
| `device_not_eligible` | «Ese Dispositivo no puede exportar (revocado, pendiente de revincular o Android)» |
| `export_disks_not_configured` | «El servidor no tiene configurada una carpeta de discos externos» |
| `target_disabled` | «El destino está desactivado» con el motivo |
| `too_many_export_runs` | «Hay demasiados exports en curso; inténtalo más tarde» |
| `disk_registered_elsewhere` | «Este disco ya está registrado como destino de export en otro equipo» (con el nombre solo si puedes ver ese destino) |
| `foreign_marker_not_confirmed` | «Este disco tiene un export de otro servidor o de un destino dado de baja: confirma que quieres sustituirlo» |
| `too_many_targets` | «Este Dispositivo ya tiene el máximo de discos de export» |
| `marker_write_failed` | «No se pudo escribir en el disco: comprueba que no está protegido contra escritura»; error síncrono del registro, sin aviso |
| `blob_missing` | «Falta el contenido de un fichero en el almacén; avisa al superadmin» |
| `target_not_restored` | «Este destino no se ha restaurado: ese disco no se puede readoptar así» |
| `adoption_not_confirmed` | «Confirma que quieres readoptar este disco» |
| `marker_not_mismatched` | «Este disco no necesita adopción» |

## 19. Ampliaciones de E11

> **Ampliado por E11** (2026-11-23, con la revisión del PR #23; issues [0437](../../issues/11-replica/0437-crear-la-ui-generica-de-destinos-y-el-alta-s3-con-test-de-conexion.md)–[0442](../../issues/11-replica/0442-mostrar-la-replica-en-el-panel-de-salud-y-los-avisos-de-la-pwa.md)). Servidor: [replication-s3.md](replication-s3.md). Decisión del usuario: **UI genérica de Destinos por tipo de adaptador** (ADR-0015): alta, edición, test de conexión y estado. Las reglas de este documento siguen valiendo.

### 19.1 Rutas nuevas

Todas solo para el **superadmin** (guarda de ruta por rol; un usuario o admin que llega por URL ve «No tienes acceso»), salvo las de **restauración** (`/replicas/:targetId/browse`, `/replicas/restores/:jobId` y la acción «Restaurar desde la réplica» del explorador de E5), que admiten a cualquier usuario con las reglas de [replication-s3.md §16](replication-s3.md#16-restauración) (U3, revisión del PR #23).

| Ruta | Pantalla | API principal | Issue |
|---|---|---|---|
| `/replicas` | Destinos de réplica: estado, proveedor (host), kit confirmado, vínculos con su última Ejecución y atraso, retenciones | `GET /api/replication/targets` | 0437 |
| `/replicas/new` | Alta en pasos, dibujada con el **descriptor** del tipo (`GET /api/replication/target-kinds`): tipo → perfil (con «sin probar» en los de proveedores) → conexión (endpoint, región, direcciones, contenedor, prefijo, credenciales) → **test de conexión** (pasos con su estado) → papelera remota, Object Lock (modo `Governance` por defecto, `Compliance` en «Opciones avanzadas»; solo si el test lo ve admitido y la función está disponible, si no «No disponible en esta versión»), ventana, ancho de banda → contraseña (`replica_key`) → **kit**, que llega en la misma respuesta del alta | `POST …/test-connection`, `POST /api/replication/targets` | 0437, 0438 |
| `/replicas/connect` | Conectar una réplica existente: conexión, test (debe encontrar el marcador), kit (pegado o desde un fichero), **modo**: «Solo lectura (consultar, restaurar, simulacro)» por defecto o «Tomar el relevo», confirmación si es de otra instancia y si la réplica va por delante (U5), contraseña | Igual con `mode: readonly \| attach` | 0441 |
| `/replicas/:targetId` | Detalle y edición (mismo formulario del descriptor), vínculos, «Replicar ahora», «Reconciliar», «Verificar todo» (con el volumen estimado), «Comprobar mi kit», desactivar, reconectar, «Cambiar la clave», dar de baja | `/api/replication/targets/{id}*` | 0437, 0439, 0441 |
| «Restaurar desde la réplica» en el detalle de un fichero o carpeta de E5 | Destinos con copia y sus Versiones; abre el explorador en ese Nodo | `GET /api/replication/nodes/{nodeId}/copies` | 0440 |
| `/replicas/:targetId/bindings/new` · `/:bindingId` | Vínculo: raíz con el selector de Espacios y carpetas de E5, modo, pauta (intervalo o cron con zona; «Diaria» por defecto), volcado solo con servidor completo (contraseña `export_dump`) | `…/bindings` | 0439 |
| `/replicas/runs/:runId` | Informe de una Ejecución de réplica (el de E10 con peticiones por tipo y bytes subidos) | `GET /api/exports/runs/{id}` | 0439 |
| `/replicas/:targetId/browse` | Explorador de la réplica: Espacios, carpetas y ficheros con su estado frente al servidor y la fecha de purga remota (a un usuario, solo lo que podría restaurar); Versiones de un fichero; selección y «Restaurar en…» con el selector de carpeta | `…/browse`, `…/restores` | 0440 |
| `/replicas/restores/:jobId` | Progreso e informe de una restauración | `GET /api/replication/restores/{id}` | 0440 |
| `/admin/health` (0168) | Sección «Réplica» | `GET /api/admin/health/replication` | 0442 |

**Navegación**: «Réplica» en Administración, solo para el superadmin; los usuarios llegan a la restauración desde el detalle del Nodo; en el APK no aparece **(decisión local, como los discos de export)**. El alta de un disco externo sigue en `/exports/new`; la lista genérica de tipos lo enlaza.

### 19.2 Formulario genérico
- Cada campo del descriptor se dibuja con su tipo. Los `secret` son de solo escritura: al editar se muestran como «Configurado» con «Cambiar»; nunca se precargan ni se guardan en el estado de la aplicación más allá del envío.
- Los cambios de conexión o credenciales piden el test de conexión correcto y la contraseña antes de «Guardar».
- Textos de ayuda del descriptor en el fichero de traducción por clave (el servidor manda claves, no textos) **(decisión local)**.

### 19.3 Kit de recuperación
- Tras el alta, con el kit que trae la **misma respuesta** (una sola contraseña), una pantalla a pantalla completa:
  - el kit en texto (monoespaciado), el QR (SVG del servidor, como imagen) y los botones «Descargar .txt», «Copiar» e «Imprimir»;
  - el aviso «Esta clave se muestra **una sola vez**. Sin ella no podrás recuperar la réplica si pierdes el servidor. Guárdala fuera del servidor»;
  - el **grupo 10** resaltado en el kit y un campo «Escribe el grupo 10 de la clave para confirmar que la has guardado».
- No se puede salir sin confirmar sin pasar por un diálogo que explica que el Destino no replicará y que, si se pierde el kit antes de confirmarlo, habrá que generar una clave nueva.
- El kit vive solo en memoria del componente; se borra al confirmar o al salir. Nunca va a `localStorage`, al *service worker* ni a los registros de la consola.
- Si el Destino está `PendingKit` (se perdió la respuesta del alta), la pantalla ofrece «Generar una clave nueva» (contraseña, `POST …/kit`) y, tras hacerlo, avisa: «Descarta cualquier copia del kit anterior: ya no sirve».
- «Comprobar mi kit» (detalle del Destino): pegar o subir un kit guardado y ver si corresponde a este Destino, sin que el servidor muestre la clave.

### 19.4 Avisos de riesgo
- **Object Lock** (U1): al activarlo, cambiar de modo o alargar la papelera con él activo, la PWA pide la contraseña (`replica_key`) y muestra la **fecha de fin de la retención** de lo subido y el coste. `Governance`: «Durante {d} días nada de la réplica se podrá borrar salvo con credenciales con permiso especial; renovar la retención cuesta peticiones». `Compliance` (avanzado, como mucho 90 días): «Durante {d} días nada de la réplica se podrá borrar, ni siquiera tú ni el proveedor, y pagarás ese almacenamiento hasta el {fecha}». Si la función no está disponible en esta versión, el campo aparece desactivado con «No disponible en esta versión».
- **Réplica por delante** (U5): al conectar con relevo o reconectar, si la última confirmación remota es posterior al estado local: «Otro servidor sigue escribiendo en esta réplica (última confirmación del {fecha}). Si la tomas, ese servidor dejará de replicar aquí. Si solo quieres consultar o restaurar, conéctala en solo lectura» y una casilla obligatoria.
- **Reconectar tras restaurar**: «La réplica tiene {n} elementos más recientes que este servidor; con la primera réplica pasarán a la papelera remota durante {d} días, desde donde los puedes restaurar» y el botón «Replicar ahora» por vínculo.
- **Baja borrando lo remoto**: escribir el nombre del Destino y la contraseña; con Object Lock, aviso de que terminará cuando venzan las retenciones.
- **Wasabi**: el aviso de coste mínimo de almacenamiento del perfil.

### 19.5 Errores nuevos (tabla de §6)

| `code` | Mensaje |
|---|---|
| `invalid_endpoint` | «La dirección del proveedor no es válida» con el motivo |
| `destination_not_allowed` | «Esa dirección no está permitida. Las direcciones de tu red necesitan una entrada en la lista permitida de la réplica» |
| `replica_prefix_in_use` | «Ese contenedor y prefijo ya los usa otro destino» |
| `remote_not_empty` | «Ya hay una réplica en ese prefijo: usa «Conectar una réplica existente»» |
| `remote_not_found` | «No hay ninguna réplica en ese prefijo» |
| `foreign_replica_not_confirmed` | «Esa réplica es de otro servidor: confirma que este servidor toma el relevo» |
| `kit_mismatch` | «Ese kit no corresponde a esta réplica» |
| `kit_confirmation_mismatch` | «El grupo no coincide con el de la clave» |
| `kit_not_confirmed` | «Confirma primero que has guardado el kit» |
| `object_lock_not_supported` | «El contenedor no tiene Object Lock activado» |
| `target_requires_reconnect` | «Hay que reconectar este destino con sus credenciales y su kit» |
| `restore_too_large` | «La restauración supera el máximo por operación» |
| `manual_run_required` | «Lanza la primera réplica a mano tras reconectar» |
| `remote_ahead_not_confirmed` | «Otro servidor sigue escribiendo en esta réplica: confirma que quieres tomarla o conéctala en solo lectura» |
| `object_lock_unavailable` | «Object Lock no está disponible en esta versión» |
| `lifecycle_expires_objects` | «El contenedor tiene reglas que borran objetos de la réplica: quítalas antes de continuar» |
| `too_many_kit_checks` | «Demasiadas comprobaciones del kit; inténtalo más tarde» |

