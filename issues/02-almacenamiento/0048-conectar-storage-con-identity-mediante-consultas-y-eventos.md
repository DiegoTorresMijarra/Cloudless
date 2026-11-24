---
id: 0048
titulo: Conectar Storage con Identity mediante consultas públicas y manejadores de eventos
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0008]
depende_de: [0026, 0028, 0033]
estado: pendiente
---

## Contexto
E2 es el primer módulo que consume eventos de otro. identity.md §3.4 prevé `IIdentityQueries` y §7.1 el evento `UserCreated`, pero ningún issue de E1 los crea, y Q27 dejó para E2 el mecanismo común. Este issue aplica la decisión del usuario en [Q36](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta; concreta Q27): cada módulo define sus manejadores en su `Contracts`, el publicador despacha tras el commit y los manejadores son idempotentes. Ver [storage.md §3.4 y §7.1](../../docs/modules/storage.md#34-puertos-y-fachadas-de-otros-módulos-que-usa-storage).

## Alcance
- En `Identity.Contracts`: `IIdentityEventHandler<TEvent>` y la fachada `IIdentityQueries` con `GetUserSummaryAsync` (id, nombre, rol, estado), `IsUserActiveAsync`, `GetDeviceOwnerAsync`, `GetDeviceSummaryAsync` (id, usuario, nombre, plataforma, estado), `ListUsersAsync` (paginado y filtrable por estado, para la reconciliación; y, con filtros aditivos, por **rol**, que usa 0324 para los superadmins activos, y por **creador** `CreatedByUserId`, que usa 0090 para `targetCreatedBy`; (auditoría de coherencia, 2026-11-24, hallazgo I9)) y `ListActiveDevicesAsync`; implementación en `Identity.Application`.
- El publicador de Identity (`IIdentityEventPublisher`) despacha cada evento, tras el commit, a todos los `IIdentityEventHandler<T>` registrados; el fallo de un manejador se registra en el log y no afecta al caso de uso ni a los demás manejadores.
- Publicación de `UserCreated(UserId, Role, CreatedBy)` en `CompleteSetup` (0021) y `CreateUser` (0025). `CreatedBy` (`UserId?`) es quien lo crea: el superadmin o admin que llama a `CreateUser`; nulo en `CompleteSetup` (el primer superadmin). Lo usan 0080 (asignación automática al admin creador) y 0051; ver [identity.md §7.1](../../docs/modules/identity.md).
- Mismo mecanismo para Storage: `IStorageEventPublisher` e `IStorageEventHandler<T>` en `Storage.Contracts`.
- Regla de arquitectura: un manejador de otro módulo solo referencia el `Contracts` del módulo emisor.

## Fuera de alcance
- Manejadores concretos de Storage (0051, 0054, 0067). Outbox transaccional (descartado en [Q36](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Criterios de aceptación
```gherkin
Escenario: UserCreated lleva quién lo creó
  Dado un manejador de prueba y un admin "marta"
  Cuando "marta" crea al usuario "lucia" y, aparte, se completa el asistente inicial
  Entonces el evento de "lucia" trae CreatedBy = marta y el del primer superadmin trae CreatedBy nulo

Escenario: UserCreated llega a un manejador de otro módulo
  Dado un manejador de prueba registrado para UserCreated
  Cuando un superadmin crea el usuario "lucia"
  Entonces el manejador recibe UserCreated con el id y el rol de "lucia" después del commit

Escenario: el asistente de primer arranque también publica UserCreated
  Dado una instalación sin usuarios y un manejador de prueba
  Cuando se completa el asistente
  Entonces el manejador recibe UserCreated del superadmin

Escenario: un manejador que falla no rompe el caso de uso
  Dado un manejador de DeviceLinked que lanza una excepción y otro que funciona
  Cuando se vincula un Dispositivo
  Entonces la vinculación responde con éxito, el segundo manejador recibe el evento y el error queda en el log

Escenario: no se publica si la transacción falla
  Dado un CreateUser que falla por username_taken
  Cuando termina el caso de uso
  Entonces ningún manejador recibe UserCreated

Escenario: consultas públicas
  Dado "lucia" desactivada y su Dispositivo revocado
  Cuando otro módulo llama a IsUserActiveAsync y GetDeviceSummaryAsync
  Entonces obtiene false y el estado revocado

Escenario: listar usuarios por rol y por creador
  Dados "ana" (superadmin, Active), "luis" (admin, Active, creado por "ana") y "eva" (user, Deactivated, creada por "luis")
  Cuando se llama a ListUsersAsync con rol superadmin y estado Active, y después con creador "luis"
  Entonces la primera devuelve solo "ana" y la segunda solo "eva"; los filtros se combinan con el de estado

Escenario: dependencia prohibida
  Dado un manejador de Storage que referencia un tipo de Identity.Application
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan

# Las consultas no son accesibles por HTTP: no hay caso de permiso denegado de un principal.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Despacho tras el commit con fakes; aislamiento de fallos de manejadores |
| Integración | `UserCreated`, `DeviceLinked` y `UserDeactivated` reales llegan a manejadores de prueba con PostgreSQL |
| Arquitectura | Regla "los manejadores solo usan el `Contracts` del emisor" con un canario |

## Notas de diseño
- Despacho síncrono en proceso tras el commit; si el proceso cae entre el commit y el despacho, el evento se pierde y lo repara la reconciliación de Storage (0051, 0054, 0067). Sin outbox por decisión de [Q36](../../docs/research/04-handoff-especificador.md#preguntas-abiertas).
- Toca código de Identity (E1) por ser una necesidad de E2 sin issue asignado; se registra en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
