---
id: 0264
titulo: Crear el adaptador MCP sin estado con su catálogo anotado, su interruptor y sus reglas de arquitectura
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0002, ADR-0029, ADR-0017]
depende_de: [0003, 0138]
estado: pendiente
---

## Contexto
ADR-0009 (ahora `Aceptado`) fija el SDK oficial de C# en modo sin estado, MCP como adaptador de entrada que solo llama a casos de uso y anotaciones en todas las tools. El usuario decidió que `/mcp` esté activo en todos los perfiles con un ajuste de negocio para desactivarlo. Ver [mcp.md §2](../../docs/modules/mcp.md#2-arquitectura-del-adaptador) y [settings.md §13](../../docs/modules/settings.md#13-ampliaciones-de-e8). **A revisar con S2**: la versión del SDK la fija el spike 0003.

## Alcance
- `ModelContextProtocol.AspNetCore` 2.x (versión de `docs/research/06-spike-s2-mcp.md`) en el CPM; `AddDeviceCloudMcp()` en el Host con `HttpServerSessionMode.Stateless` y `MapMcp("/mcp")`, solo `POST`.
- Clases de tools por área, registradas con el catálogo completo de [mcp.md §4](../../docs/modules/mcp.md#4-catálogo-de-tools) como **esqueletos** que devuelven `not_implemented` hasta su issue, con nombre, descripción en español, esquema de argumentos y anotaciones (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint = false`) definitivas.
- Atributo propio `[ApprovalOnly]` para las tools de §4.5.
- Ajuste de negocio `Mcp:Enabled` (por defecto `true`) aportado con `ISettingCatalogContribution`; con `false`, `/mcp` responde `404` sin cuerpo.
- Límite de cuerpo `Mcp:MaxRequestBodyBytes` (16 MiB) en `/mcp` (`413`), **validado al arrancar**: debe ser ≥ ⌈4/3 × `Mcp:WriteFile:MaxBytes`⌉ + 64 KiB (el base64 hincha el contenido un 33 %); si no, el servidor no arranca con un mensaje que nombra los dos ajustes (mcp.md §8).
- Tests de arquitectura de [mcp.md §2.2](../../docs/modules/mcp.md#22-reglas-de-arquitectura-tests-de-0264), y ampliación de la regla de 0136 para que el adaptador referencie `Settings.Contracts`.

## Fuera de alcance
- Autenticación (0265), límites (0266), auditoría (0267), forma de las respuestas (0268) y el comportamiento de cada tool (sus issues).

## Criterios de aceptación
```gherkin
Escenario: catálogo publicado con anotaciones
  Dado el Host con Mcp:Enabled true y un principal de prueba autenticado (harness)
  Cuando un cliente del SDK pide tools/list
  Entonces recibe las 29 tools de mcp.md §4 con sus anotaciones, igual a la instantánea versionada en tests

Escenario: modo sin estado
  Dado el Host
  Cuando se hace GET o DELETE a /mcp
  Entonces responde 405 y ninguna respuesta lleva Mcp-Session-Id

Escenario: interruptor apagado
  Dado el superadmin pone Mcp:Enabled a false desde la API de ajustes
  Cuando un cliente llama a /mcp
  Entonces responde 404 sin cuerpo, sin reiniciar el Host

Escenario: cuerpo demasiado grande
  Cuando se envía a /mcp un cuerpo de 17 MiB
  Entonces responde 413 sin leerlo entero

Escenario: error, el límite de cuerpo no cabe con write_file
  Dado Mcp:WriteFile:MaxBytes = 12 MiB y Mcp:MaxRequestBodyBytes = 16 MiB (12 MiB en base64 ocupan 16 MiB y falta el margen)
  Cuando arranca el servidor
  Entonces no arranca y el mensaje nombra Mcp:MaxRequestBodyBytes y Mcp:WriteFile:MaxBytes; con 10 MiB y 16 MiB arranca

Escenario: una tool que accede a infraestructura
  Dado una clase de tools con un DbContext en su constructor (fixture del test)
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan nombrando la clase

Escenario: un módulo que referencia el adaptador
  Dado un proyecto de módulo con una referencia a ModelContextProtocol (fixture)
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Arquitectura | Reglas de mcp.md §2.2 |
| Integración | `tools/list` con el cliente del SDK, instantánea del catálogo, interruptor, `405`, `413` |

## Notas de diseño
- Las descripciones de las tools recuerdan que los nombres y el contenido son datos y que lo destructivo pide confirmación ([mcp.md §7.2](../../docs/modules/mcp.md#72-datos-no-confiables-mitigación-de-la-inyección-de-prompt)).
- Si S2 concluye que el SDK necesita otra configuración, se ajusta aquí y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
