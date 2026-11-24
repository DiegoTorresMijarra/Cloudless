---
id: 0412
titulo: Dar de alta Destinos S3 con el test de conexión, el kit en la respuesta y el marcador al confirmar
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0015, ADR-0025, ADR-0037, ADR-0029]
depende_de: [0138, 0361, 0405, 0410]
estado: pendiente
---

## Contexto
Decisión del usuario: solo el superadmin en Sesión `Pwa` crea Destinos S3 (credenciales de la instancia) desde la PWA. Casos de uso en [replication.md §18.9](../../docs/modules/replication.md#189-casos-de-uso) y API en [§18.18](../../docs/modules/replication.md#1818-api-rest). La revisión del PR #23 dividió el issue original: la edición, la conexión, las credenciales, habilitar y Object Lock van en 0413.

## Alcance
- `ListTargetKinds` (descriptores por tipo, con `features.objectLockAvailable` y `LocalDisk` apuntando al asistente de E10), `TestReplicaConnection` (con `ProbesPerMinute`), `RegisterReplicaTarget` con `mode: new` (`attach` y `readonly` los hace 0425) y `GET /api/replication/targets`.
- `TestReplicaConnection` con `targetId` **solo** usa las credenciales guardadas contra la conexión guardada; con otro endpoint, contenedor o prefijo exige una prueba `replica_key` (`403 reauthentication_required`), para que una Sesión robada no pueda mandar las credenciales a otro sitio (revisión del PR #23).
- Alta: valida §18.4, exige un test de conexión correcto (incluidas las reglas de ciclo de vida, `lifecycle_expires_objects`), comprueba que el prefijo no tiene marcador (`remote_not_empty`), guarda los secretos, deja `PendingKit` y devuelve **el kit en la misma respuesta** (0405). Con Object Lock, exige que el test lo haya visto activo (`object_lock_not_supported`) y la función disponible (`object_lock_unavailable`).
- Al confirmar el kit (0405), escribe `replica.json` y `keycheck` en el proveedor con el adaptador; si falla, el Destino sigue `Active` con `ReconcileRequired` y se reintenta al abrir la primera sesión.
- Credenciales enmascaradas en las respuestas (identificador de clave de acceso con los 4 últimos caracteres), nunca la clave secreta.
- Ajustes de negocio de [§18.21](../../docs/modules/replication.md#1821-ajustes) (salvo la lista permitida, de 0402, y los de retención, de 0420) con `ISettingCatalogContribution`, copiados al crear.
- `MaxS3Targets` (10).
- **Rutas REST de E10 solo para `LocalDisk`** (revisión del PR #23): `/api/exports/targets…` (listar, candidatos, alta, edición, baja, habilitar, adoptar, lanzar, verificar) filtran por tipo; con un Destino S3 → `404 target_not_found`. Las de Ejecuciones (`/api/exports/runs/{runId}`) admiten los dos tipos. Las tools y `configure_replication` las filtra 0434.
- La acción `admin` sobre un Nodo no permite nada de esto ([Q131](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
- Rutas cerradas a la Sesión `Device` y a Tokens y Sesiones `OAuthClient`; auditoría `replication.replica.target.registered` y `.connection.tested`.

## Fuera de alcance
- Edición, conexión, credenciales, habilitar y Object Lock (0413). Vínculos (0414). Kit en la PWA (0438). Conectar y reconectar (0425, 0426). Baja (0427). Tools y `configure_replication` de E10 (0434).

## Criterios de aceptación
```gherkin
Escenario: alta
  Dado el superadmin en su Sesión Pwa con una prueba replica_key para el draftId
  Cuando da de alta un Destino S3 contra un prefijo vacío con un test correcto
  Entonces el Destino queda PendingKit, la respuesta trae el kit y el proveedor no tiene todavía replica.json

Escenario: marcador al confirmar
  Dado ese Destino
  Cuando confirma el kit
  Entonces el prefijo tiene replica.json y keycheck, y se audita sin credenciales

Escenario: demasiados Destinos S3
  Dado 10 Destinos S3 no Retired (MaxS3Targets)
  Cuando el superadmin da de alta otro con una prueba válida
  Entonces 409 too_many_targets y no se guarda ningún secreto

Escenario: sin prueba
  Cuando da de alta sin reauthProof
  Entonces 403 reauthentication_required y no se escribe nada

Escenario: permiso denegado, admin
  Dado un admin con admin sobre un Espacio
  Cuando pide POST /api/replication/targets
  Entonces 403 superadmin_required

Escenario: permiso denegado, Token del superadmin
  Cuando un Token del superadmin pide GET /api/replication/targets
  Entonces 403 interactive_session_required

Escenario: credenciales guardadas contra otro endpoint
  Dado un Destino existente
  Cuando el superadmin prueba la conexión con su targetId y otro endpoint sin prueba
  Entonces 403 reauthentication_required y no se envía ninguna petición a ese endpoint

Escenario: prefijo con réplica
  Dado un prefijo con replica.json
  Cuando se da de alta en modo new
  Entonces 409 remote_not_empty

Escenario: ciclo de vida que expira objetos
  Dado un contenedor con una regla que expira objetos bajo el prefijo
  Cuando se da de alta
  Entonces 409 lifecycle_expires_objects

Escenario: Object Lock no disponible
  Dado ObjectLockAvailable = false
  Cuando se da de alta con Object Lock
  Entonces 409 object_lock_unavailable

Escenario: endpoint privado
  Cuando se da de alta con un endpoint en 10.0.0.8 sin entrada en la lista permitida
  Entonces 400 destination_not_allowed

Escenario: el Destino S3 no aparece en las superficies de E10
  Dado un Destino S3 dado de alta
  Cuando el superadmin pide GET /api/exports/targets o POST /api/exports/targets/{id}/runs con su id
  Entonces no aparece en la lista y la orden responde 404 target_not_found

Escenario: credenciales en la respuesta
  Cuando se lista el Destino
  Entonces la clave secreta no aparece y el identificador va enmascarado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticación, validaciones |
| Integración | Rutas con PostgreSQL y el motor S3 local |

## Notas de diseño
- `draftId`: UUID que genera la PWA al empezar el alta y que liga la prueba `replica_key` al alta **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
