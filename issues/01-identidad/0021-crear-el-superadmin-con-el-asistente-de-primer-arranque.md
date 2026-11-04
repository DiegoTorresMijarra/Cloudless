---
id: 0021
titulo: Crear el superadmin con el asistente de primer arranque
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0007, ADR-0018]
depende_de: [0017, 0018, 0019, 0020]
estado: pendiente
---

## Contexto
Decisión del usuario: mientras no exista ningún usuario, la PWA muestra un asistente de primer arranque; el primer usuario creado es el `superadmin` y el asistente se desactiva. Sin credenciales por defecto ni contraseñas en variables de entorno. Ver [identity.md §6.2](../../docs/modules/identity.md#62-primer-arranque). La pantalla se hace en 0035.

## Alcance
- Casos de uso `GetSetupStatus` y `CompleteSetup` en `Identity.Application`.
- Endpoints `GET /api/setup/status` y `POST /api/setup` en `DeviceCloud.Api` (contrato de §10.1), con límite de peticiones por dirección de origen.
- Creación atómica de `Installation` + usuario `superadmin` `Active` con su contraseña (`TryCompleteAsync`).
- Auditoría `identity.setup.completed` e `identity.user.created`.

## Fuera de alcance
- Pantalla del asistente (0035).
- Código de instalación de un solo uso mostrado en los logs ([Q23](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).

## Criterios de aceptación
```gherkin
Escenario: crear el superadmin
  Dado un servidor sin usuarios
  Cuando se envía POST /api/setup con "admin", "Administrador" y "Abcdef1!"
  Entonces responde 201, existe un usuario superadmin Active y GET /api/setup/status devuelve setupRequired = false

Escenario: el asistente queda desactivado
  Dado un servidor con el primer arranque completado
  Cuando se envía POST /api/setup
  Entonces responde 409 setup_already_completed y no se crea ningún usuario (no se audita como identity.access.denied, que el catálogo reserva a los 403)

Escenario: dos asistentes a la vez
  Dado un servidor sin usuarios
  Cuando dos POST /api/setup llegan simultáneamente
  Entonces uno responde 201 y el otro 409, y solo existe un superadmin

Escenario: contraseña que no cumple la política
  Dado un servidor sin usuarios
  Cuando se envía POST /api/setup con la contraseña "password"
  Entonces responde 400 password_policy_violation con las reglas incumplidas y setupRequired sigue siendo true

Escenario: sin credenciales por defecto
  Dado un servidor recién desplegado con las migraciones aplicadas
  Cuando se inspecciona el esquema identity
  Entonces no existe ningún usuario ni credencial y GET /api/setup/status devuelve setupRequired = true
  (el intento de login con credenciales habituales se prueba en 0023)

Escenario: abuso del endpoint
  Dado más peticiones de las permitidas por minuto desde la misma dirección
  Cuando se envía otra a POST /api/setup
  Entonces responde 429
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `CompleteSetup` con fakes: feliz, ya completado, política, auditoría emitida |
| Integración | Endpoints con PostgreSQL (Testcontainers), carrera de dos peticiones, 429 |

## Notas de diseño
- Mientras `setupRequired = true`, el resto de endpoints autenticados siguen respondiendo 401 (no hay forma de autenticarse).
- Riesgo documentado en `deploy/README.md`: completar el asistente en la LAN antes de exponer el servidor (ADR-0018).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
