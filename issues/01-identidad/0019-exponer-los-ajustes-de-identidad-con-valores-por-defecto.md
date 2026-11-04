---
id: 0019
titulo: Exponer los ajustes de identidad con valores por defecto y validación al arrancar
epica: E1 Identidad
tipo: feature
tamaño: S
adrs: [ADR-0008, ADR-0018, ADR-0002]
depende_de: [0016]
estado: pendiente
---

## Contexto
Las duraciones de tokens, sesiones, bloqueo, Invitaciones y Códigos de vinculación deben ser configurables. El módulo Settings no tiene épica asignada ([Q17](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), así que Identity los lee a través de un puerto propio con un adaptador de configuración. Ver [identity.md §8](../../docs/modules/identity.md#8-ajustes).

## Alcance
- Puerto `IIdentitySettings` en `Identity.Application` con un `IdentitySettingsSnapshot` inmutable.
- Adaptador en `Identity.Infrastructure` sobre `IOptionsMonitor` (sección `Identity` de la configuración, variables de entorno `Identity__…`).
- Valores por defecto y rangos de la tabla de §8; `LockoutThreshold` fijo en 5 y no configurable.
- Validación al arrancar (`ValidateOnStart`): un valor fuera de rango o una `PublicUrls` vacía o no absoluta impide arrancar el Host con un mensaje que nombra el ajuste.
- `deploy/.env.example` y `deploy/README.md` documentan las variables.

## Fuera de alcance
- Edición desde la PWA y persistencia en BD (cuando se especifique Settings).
- Ajustes de otros módulos.

## Criterios de aceptación
```gherkin
Escenario: valores por defecto
  Dado una configuración sin sección Identity salvo PublicUrls
  Cuando arranca el Host
  Entonces AccessTokenLifetime es 15 min, PwaRefreshLifetime 30 días, DeviceRefreshLifetime 180 días, LockoutDuration 15 min y DeviceLinkCodeLifetime 10 min

Escenario: valor fuera de rango
  Dado Identity__AccessTokenLifetime = 02:00:00
  Cuando arranca el Host
  Entonces el arranque falla indicando "Identity:AccessTokenLifetime" y el rango admitido

Escenario: intento de cambiar el umbral de bloqueo
  Dado Identity__LockoutThreshold = 10
  Cuando arranca el Host
  Entonces el arranque falla indicando que el umbral es fijo

Escenario: URL pública ausente
  Dado una configuración sin PublicUrls
  Cuando arranca el Host
  Entonces el arranque falla indicando que hace falta al menos una URL pública absoluta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validador de rangos (tabla de casos) |
| Integración | Arranque del Host con configuración válida e inválida (`WebApplicationFactory`) |

## Notas de diseño
- Los valores por defecto marcados como "decisión local" en §8 se listan en el PR.
- El snapshot se lee en cada caso de uso; un cambio de configuración en caliente afecta a las nuevas emisiones, no a los tokens ya emitidos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
