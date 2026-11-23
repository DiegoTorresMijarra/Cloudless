---
id: 0412
titulo: Dar de alta, probar, editar y habilitar Destinos S3 con el superadmin y la reautenticación replica_key
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0015, ADR-0025, ADR-0037, ADR-0029]
depende_de: [0138, 0405, 0410]
estado: pendiente
---

## Contexto
Decisión del usuario: solo el superadmin en Sesión `Pwa` crea Destinos S3 (credenciales de la instancia) desde la PWA. Casos de uso en [replication.md §18.9](../../docs/modules/replication.md#189-casos-de-uso) y API en [§18.18](../../docs/modules/replication.md#1818-api-rest).

## Alcance
- `ListTargetKinds` (descriptores por tipo, con `LocalDisk` apuntando al asistente de E10), `TestReplicaConnection` (con `ProbesPerMinute`), `RegisterReplicaTarget` con `mode: new` (el modo `attach` lo hace 0423), `UpdateReplicaTarget` (`If-Match`; conexión o credenciales con prueba `replica_key`, test correcto y marcador remoto del propio Destino), `DisableTarget`/`EnableTarget` ampliados y `GET /api/replication/targets`.
- Alta: valida §18.4, comprueba que el prefijo no tiene marcador (`remote_not_empty`), escribe el marcador y `keycheck`, guarda secretos y deja `PendingKit`. Con Object Lock, exige que el test lo haya visto activo (`object_lock_not_supported`).
- Credenciales enmascaradas en las respuestas (identificador de clave de acceso con los 4 últimos caracteres), nunca la clave secreta.
- Ajustes de negocio de [§18.21](../../docs/modules/replication.md#1821-ajustes) (salvo la lista permitida, de 0402, y los de retención, de 0418) con `ISettingCatalogContribution`, copiados al crear.
- `MaxS3Targets` (10).
- La acción `admin` sobre un Nodo no permite nada de esto ([Q131](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), provisional).
- Rutas cerradas a la Sesión `Device` y a Tokens y Sesiones `OAuthClient`; auditoría `replication.replica.target.*` y `.connection.tested`.

## Fuera de alcance
- Vínculos (0413), kit en la PWA (0434), conectar y reconectar (0423), baja (0424).

## Criterios de aceptación
```gherkin
Escenario: alta
  Dado el superadmin en su Sesión Pwa con una prueba replica_key para el draftId
  Cuando da de alta un Destino S3 contra un prefijo vacío
  Entonces el Destino queda PendingKit, el prefijo tiene replica.json y keycheck, y se audita sin credenciales

Escenario: sin prueba
  Cuando da de alta sin reauthProof
  Entonces 403 reauthentication_required y no se escribe nada en el proveedor

Escenario: permiso denegado, admin
  Dado un admin con admin sobre un Espacio
  Cuando pide POST /api/replication/targets
  Entonces 403 superadmin_required

Escenario: permiso denegado, Token del superadmin
  Cuando un Token del superadmin pide GET /api/replication/targets
  Entonces 403 interactive_session_required

Escenario: prefijo con réplica
  Dado un prefijo con replica.json
  Cuando se da de alta en modo new
  Entonces 409 remote_not_empty

Escenario: Object Lock no admitido
  Dado un contenedor sin Object Lock
  Cuando se da de alta con Object Lock
  Entonces 409 object_lock_not_supported

Escenario: cambio de credenciales
  Dado un Destino Active
  Cuando el superadmin cambia las credenciales con prueba y test correcto
  Entonces se guardan protegidas y el valor anterior se descarta

Escenario: endpoint privado
  Cuando se da de alta con un endpoint en 10.0.0.8 sin entrada en la lista permitida
  Entonces 400 destination_not_allowed

Escenario: credenciales en la respuesta
  Cuando se lista el Destino
  Entonces la clave secreta no aparece y el identificador va enmascarado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticación, `If-Match`, validaciones |
| Integración | Rutas con PostgreSQL y el motor S3 local |

## Notas de diseño
- `draftId`: UUID que genera la PWA al empezar el alta y que liga la prueba `replica_key` al alta **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
