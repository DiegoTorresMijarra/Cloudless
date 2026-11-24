---
id: 0217
titulo: Cerrar la API REST de Nodos y Storage a las Sesiones Device
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0032, ADR-0007, ADR-0023]
depende_de: [0086, 0108, 0139, 0185]
estado: pendiente
---

## Contexto
Decisión del usuario U1 (2026-11-09, revisión del PR #14): además de los endpoints de restauración de ADR-0032, **se cierra la API REST de Nodos y Storage para las Sesiones `Device`**. Un Dispositivo solo puede usar el protocolo de backup (E4) y el de restauración (E6); una credencial robada solo sube backups por el protocolo y lee sus `DeviceRoot`. **Ampliado después** por [ADR-0039](../../docs/adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) (*feed* de avisos del canal Android, E9) y [ADR-0041](../../docs/adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md) (export en el PC, E10): ver las notas de cambio del Alcance (auditoría de coherencia, 2026-11-24, I12). Cambia contratos de E2 y E3. Ver [storage.md §13.1](../../docs/modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1) y [authorization.md §15](../../docs/modules/authorization.md#15-ampliaciones-de-e6).

## Alcance
- Política `NotDeviceSession` en el adaptador de entrada, aplicada a los grupos de rutas de Storage (`/api/spaces*`, `/api/nodes*`, `/api/trash*`, `/api/me/storage`, `/api/me/shared`, `/api/storage/limits`, `/api/content/{ticket}`) y de Authorization sobre Nodos (`/api/nodes/{id}/acl`, `…/permissions`, `…/permissions/mine`): una Sesión `Device` recibe `403 session_kind_not_allowed` **antes de resolver el Nodo** (sin revelar si existe, coherente con Q90), auditado como `storage.access.denied` o `authorization.access.denied` (agregado).
- Comprobación también en los casos de uso que solo llama la API REST (defensa en profundidad). Las fachadas que usan Backup e Ingest con el principal del Dispositivo no cambian.
- Prueba de tabla de rutas: recorre todos los endpoints registrados con una Sesión `Device` y comprueba que solo responden algo distinto de `401`/`403` los de la lista permitida: `/connect/token`, `/connect/revoke`, `GET /api/backup/protocol`, `/api/backup/device/*`, las rutas del protocolo bajo `/api/backup/runs*`, `/api/uploads/*`, `/uploads`, `POST /api/devices/me/unlink` y `/api/agent-releases*`.
- Nota de cambio en los issues afectados de E2, E3 y E5 (0049, 0053, 0086, 0139), sin reescribirlos.

> **Nota de cambio de E9** (decisión del usuario U3, 2026-11-14, revisión independiente del PR #20; [ADR-0039](../../docs/adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)): la lista de rutas que admite una Sesión `Device` se **amplía** con `GET /api/notifications/device-feed` y `POST /api/notifications/device-feed/ack` (el *feed* del canal Android de su Dispositivo). Las demás rutas de `/api/notifications/*` le responden `403 session_kind_not_allowed`. La prueba de tabla de rutas de este issue no cambia aquí: la amplía [0334](../09-notificaciones/0334-crear-el-canal-android-y-su-feed-con-la-sesion-del-dispositivo.md).

> **Nota de cambio de E10** (decisión del usuario del 2026-11-23; [ADR-0041](../../docs/adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)): la lista se **amplía** también con las rutas del export del agente, `/api/replication/device/*`. Las de `/api/exports/*` le responden `403 session_kind_not_allowed`. La prueba de tabla de rutas la amplía [0374](../10-export-disco/0374-abrir-a-la-sesion-device-los-destinos-y-volumenes-del-export.md).

## Fuera de alcance
- Cambiar `IAuthorizationService` (no cambia: lo siguen usando las fachadas). Las rutas de Identity, Backup, Ingest y del resto de módulos que exigen una Sesión `Pwa` responden a una Sesión `Device` con el mismo `403 session_kind_not_allowed` (la política `InteractiveSession` de 0023 lo aplica desde la regla D2 de la auditoría de coherencia del 2026-11-24, [authorization.md §15.1](../../docs/modules/authorization.md#151-error-por-tipo-de-sesión-d2)); `interactive_session_required` queda para los Tokens y las Sesiones `OAuthClient`.

## Criterios de aceptación
```gherkin
Escenario: permiso denegado, una Sesión Device lee un Nodo de su propio DeviceRoot
  Dado el "Portátil" de "lucia" y un File de su DeviceRoot
  Cuando su Sesión Device llama a GET /api/nodes/{id}
  Entonces responde 403 session_kind_not_allowed y se audita storage.access.denied

Escenario: permiso denegado, un Nodo que no existe responde igual
  Dado un identificador de Nodo que no existe
  Cuando la Sesión Device del "Portátil" llama a GET /api/nodes/{id}
  Entonces responde 403 session_kind_not_allowed, igual que con un Nodo que existe

Escenario: permiso denegado en mutaciones y en Authorization
  Dado la Sesión Device del "Portátil"
  Cuando llama a PATCH /api/nodes/{id} sobre su DeviceRoot, DELETE /api/nodes/{id}, GET /api/spaces y GET /api/nodes/{id}/permissions/mine
  Entonces todas responden 403 session_kind_not_allowed y nada cambia

Escenario: el protocolo sigue funcionando
  Dado la misma Sesión Device
  Cuando consulta sus Jobs, completa una Ejecución con una subida tus y restaura un fichero por /api/backup/device/restore/*
  Entonces todo responde como en E4 y E6

Escenario: los demás principales no cambian
  Dado "lucia" con una Sesión Pwa y un Token suyo con read
  Cuando llaman a GET /api/nodes/{id} del mismo File
  Entonces responden 200

Escenario: error, ruta nueva sin la política
  Dado un endpoint de prueba añadido bajo /api/nodes sin la política NotDeviceSession
  Cuando se ejecuta la prueba de tabla de rutas
  Entonces falla nombrando la ruta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso de la API REST con un principal `Device`: rechazo antes de cargar el Nodo |
| Integración | Rutas reales con Sesiones `Device`, `Pwa`, Token y `OAuthClient`; tabla de rutas permitidas; auditoría agregada; los escenarios afectados de 0049, 0053, 0086 y 0139 actualizados |

## Notas de diseño
- Código `session_kind_not_allowed`: el que E6 ya usa en el catálogo del agente para un tipo de sesión no admitido (decisión del agente). No se usa `interactive_session_required` porque los Tokens y las Sesiones `OAuthClient` sí pueden usar estas rutas. Desde la regla D2 (auditoría de coherencia, 2026-11-24) es el código de **toda** ruta que no admite una Sesión `Device`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
