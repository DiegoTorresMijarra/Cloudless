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
Decisión del usuario: mientras no exista ningún usuario, la PWA muestra un asistente de primer arranque; el primer usuario creado es el `superadmin` y el asistente se desactiva. Sin credenciales por defecto ni contraseñas en variables de entorno. Decisión del usuario en [Q23](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): para que nadie que alcance el servidor antes que el usuario pueda crear el superadmin, el asistente exige un **código de instalación de un solo uso** que se imprime en los logs del contenedor. Ver [identity.md §6.2](../../docs/modules/identity.md#62-primer-arranque). La pantalla se hace en 0035.

## Alcance
- Casos de uso `GetSetupStatus` y `CompleteSetup` en `Identity.Application`.
- Puerto `IInstallationCodeStore` en `Identity.Application` y adaptador en memoria en `Identity.Infrastructure`: al arrancar, si el primer arranque no está completado, genera un código de 12 símbolos Crockford base32 (`XXXX-XXXX-XXXX`) y lo escribe en la salida estándar del contenedor (no por `ILogger`); cada reinicio con el primer arranque pendiente genera uno nuevo; se invalida al completar el primer arranque.
- `CompleteSetup` recibe `installationCode`: si la instalación ya existe, `409 setup_already_completed`; si el código no coincide (comparación en tiempo constante tras normalizar lo introducido: mayúsculas, sin guiones ni espacios, `O`→`0` e `I`/`L`→`1`), `403 installation_code_invalid` auditado como `identity.access.denied`, sin consumir el código.
- Endpoints `GET /api/setup/status` y `POST /api/setup` en `DeviceCloud.Api` (contrato de §10.1), con límite de peticiones por dirección de origen.
- Creación atómica de `Installation` + usuario `superadmin` `Active` con su contraseña (`TryCompleteAsync`).
- Auditoría `identity.setup.completed` e `identity.user.created`.
- `deploy/README.md`: cómo leer el código (`docker compose logs devicecloud-server`).

## Fuera de alcance
- Pantalla del asistente, con el campo del código (0035).

## Criterios de aceptación
```gherkin
Escenario: crear el superadmin
  Dado un servidor sin usuarios y el código de instalación impreso en la salida estándar del contenedor
  Cuando se envía POST /api/setup con ese código, "admin", "Administrador" y "caballo grapa batería"
  Entonces responde 201, existe un usuario superadmin Active y GET /api/setup/status devuelve setupRequired = false

Escenario: código de instalación incorrecto
  Dado un servidor sin usuarios
  Cuando se envía POST /api/setup con un código distinto del impreso
  Entonces responde 403 installation_code_invalid, se audita identity.access.denied, no se crea ningún usuario y el código impreso sigue valiendo

Escenario: el código no sobrevive a un reinicio ni a la instalación
  Dado un código de instalación impreso
  Cuando se reinicia el Host antes de completar el asistente
  Entonces el código anterior responde 403 installation_code_invalid y se imprime uno nuevo
  Y tras completar el asistente no se imprime ningún código en los arranques siguientes

Escenario: el código no llega a los logs exportados
  Dado el Host arrancado con el primer arranque pendiente
  Cuando se inspeccionan los registros emitidos por ILogger
  Entonces ninguno contiene el código de instalación

Escenario: el asistente queda desactivado
  Dado un servidor con el primer arranque completado
  Cuando se envía POST /api/setup
  Entonces responde 409 setup_already_completed y no se crea ningún usuario (no se audita como identity.access.denied, que el catálogo reserva a los 403)

Escenario: dos asistentes a la vez
  Dado un servidor sin usuarios
  Cuando dos POST /api/setup con el código válido llegan simultáneamente
  Entonces uno responde 201 y el otro 409, y solo existe un superadmin

Escenario: contraseña que no cumple la política
  Dado un servidor sin usuarios
  Cuando se envía POST /api/setup con el código válido y la contraseña "password"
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
| Aplicación | `CompleteSetup` con fakes: feliz, ya completado, código incorrecto (antes de validar la política), política, auditoría emitida |
| Integración | Endpoints con PostgreSQL (Testcontainers), carrera de dos peticiones, 429; adaptador del código: generación al arrancar, salida estándar capturada, nuevo código tras reinicio, ausencia en los registros de `ILogger` |

## Notas de diseño
- Mientras `setupRequired = true`, el resto de endpoints autenticados siguen respondiendo 401 (no hay forma de autenticarse).
- Detalles del código (decisión local): unos 60 bits, solo en memoria (sin tabla nueva), impreso directamente en la salida estándar para que no lo exporte OpenTelemetry (0011). El límite de peticiones del endpoint acota los intentos de adivinarlo. Se sigue recomendando en `deploy/README.md` completar el asistente en la LAN antes de exponer el servidor (ADR-0018).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
