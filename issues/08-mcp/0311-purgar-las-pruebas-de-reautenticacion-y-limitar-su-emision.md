---
id: 0311
titulo: Purgar las pruebas de reautenticación caducadas y limitar su emisión en una partición propia
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0037, ADR-0018]
depende_de: [0060, 0303]
estado: pendiente
---

## Contexto
Sale de dividir [0303](0303-emitir-y-consumir-pruebas-de-reautenticacion-con-la-contrasena.md) en la revisión del PR #19 (N11). La tabla de pruebas de reautenticación ([ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)) crece con cada aprobación sensible y `POST /api/auth/reauthenticate` verifica contraseñas, así que necesita un límite de peticiones como el del inicio de sesión. Ver [identity.md §15.10](../../docs/modules/identity.md#1510-reautenticación-para-aprobar-q117).

## Alcance
- Trabajo diario `PurgeReauthenticationProofs` en `DeviceCloud.Jobs`, sobre la infraestructura de trabajos de [0060](../02-almacenamiento/0060-programar-los-trabajos-de-mantenimiento-y-aplicar-la-retencion.md) (`BackgroundService` con `PeriodicTimer` e `IMaintenanceLock`): borra por lotes las pruebas caducadas o consumidas hace más de 24 h. Idempotente.
- Partición propia del *rate limiter* para `POST /api/auth/reauthenticate` con la cifra de `RateLimits` del inicio de sesión (10 por minuto y dirección, §8), con la dirección que resuelve `ForwardedHeaders`; `429` con `Retry-After` y Problem Details.

## Fuera de alcance
- Emitir y consumir pruebas (0303).

## Criterios de aceptación
```gherkin
Escenario: purga diaria
  Dado pruebas consumidas o caducadas hace 25 horas y otras de hace 1 hora
  Cuando se ejecuta PurgeReauthenticationProofs
  Entonces se borran solo las de hace 25 horas y una segunda pasada no borra nada más

Escenario: límite de peticiones
  Dado 10 reautenticaciones en un minuto desde la misma dirección
  Cuando llega la undécima
  Entonces responde 429 con Retry-After y no se verifica la contraseña

Escenario: partición independiente del inicio de sesión
  Dado una dirección que agotó el límite de reautenticación
  Cuando hace POST /api/auth/login
  Entonces el inicio de sesión no está limitado por esas reautenticaciones

Escenario: permiso denegado: el trabajo no se lanza a mano por la API
  Dado un usuario admin
  Cuando intenta lanzar la purga con POST /api/admin/storage/maintenance/reauth-proofs
  Entonces responde 404, como cualquier tipo de trabajo desconocido de 0060
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Purga por lotes con reloj controlado |
| Integración | Trabajo con PostgreSQL; límite y partición con `WebApplicationFactory` |

## Notas de diseño
- Depende de 0060 porque es el issue que crea el host de trabajos de `DeviceCloud.Jobs` (N10); 0060 ya está entre los prerrequisitos de la fase B de E8.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
