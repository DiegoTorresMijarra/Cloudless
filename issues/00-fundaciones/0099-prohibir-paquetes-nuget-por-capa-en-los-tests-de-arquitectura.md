---
id: 0099
titulo: Prohibir paquetes NuGet por capa en los tests de arquitectura
epica: E0 Fundaciones
tipo: test
tamaño: S
adrs: [ADR-0002, ADR-0017, ADR-0022]
depende_de: []
estado: pendiente
---

## Contexto
Los tests de arquitectura de la Fase 0 (`tests/Architecture.Tests`) comprueban las reglas de ADR-0002 por tipos (ArchUnitNET, `TypeDependencyRules`) y por referencias de proyecto en los csproj (`ProjectDependencyRules`). Con los ensamblados aún vacíos, la segunda es la que tiene efecto. Ninguna impide que un csproj de `Domain` o `Application` añada, por ejemplo, EF Core o ASP.NET Core como paquete: el fallo solo aparecería cuando algún tipo lo usara.

Decisión del usuario en [Q13](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): los tests de arquitectura prohíben también **paquetes NuGet concretos por capa**, a nivel de csproj. Afecta a los once módulos de [ADR-0022](../../docs/adr/0022-once-modulos-con-notifications-y-settings.md).

## Alcance
- Lectura de los `PackageReference` de cada csproj de la solución (y de los `FrameworkReference`, que es como llega ASP.NET Core) en `tests/Architecture.Tests`, igual que hoy se leen los `ProjectReference`.
- Reglas por capa (`PackageDependencyRules`), con la misma forma que `ProjectDependencyRules` (devuelven el motivo de la violación):
  - `Domain`: ningún paquete ni `FrameworkReference` salvo una lista blanca vacía por defecto.
  - `Application`: prohibidos `Microsoft.EntityFrameworkCore*`, `Npgsql*`, `Microsoft.AspNetCore.*` (y `FrameworkReference Microsoft.AspNetCore.App`), `OpenIddict*`, `AWSSDK*`, `ModelContextProtocol*` y `Konscious.Security.Cryptography*`.
  - `Contracts`: las mismas prohibiciones que `Application`.
  - Proyectos de `Shared` (`DeviceCloud.Contracts`, `DeviceCloud.Client`): prohibidos los paquetes de servidor (EF Core, Npgsql, OpenIddict y ASP.NET Core).
- **Atributo `Sdk`** del csproj: `Microsoft.NET.Sdk.Web` (que trae ASP.NET Core sin `FrameworkReference` explícito) está prohibido en `Domain`, `Application` y `Contracts` (revisión del PR #8).
- **Paquetes heredados**: también se leen los `PackageReference` y `FrameworkReference` de los `Directory.Build.props` que se apliquen a cada proyecto (de su carpeta hacia arriba), para que un paquete prohibido no entre por ahí (revisión del PR #8).
- Canarios (como los actuales de `Canaries.cs`), uno por regla: un paquete prohibido en `Domain`, un `FrameworkReference` de ASP.NET Core en `Application`, un csproj de `Domain` con `Sdk="Microsoft.NET.Sdk.Web"` y un `Directory.Build.props` que añade un paquete prohibido a un proyecto de `Application`.
- Mensaje de error que nombra el proyecto, el paquete y la regla.
- Un comentario en `PackageDependencyRules` explica cómo ampliar la lista cuando una épica apruebe un paquete nuevo.

## Fuera de alcance
- Reglas de versión de paquetes (las fija el CPM de `Directory.Packages.props`).
- Paquetes de los proyectos de test y del Host (raíz de composición, que puede referenciarlo todo).

## Criterios de aceptación
```gherkin
Escenario: la solución real cumple las reglas
  Dado la solución con los csproj actuales
  Cuando se ejecuta dotnet test tests/Architecture.Tests
  Entonces las reglas de paquetes pasan junto a las de proyectos y tipos

Escenario: paquete prohibido en Domain
  Dado el canario de Domain con un PackageReference a Microsoft.EntityFrameworkCore
  Cuando se evalúan las reglas de paquetes
  Entonces falla con un mensaje que nombra el proyecto, el paquete y "Domain must not reference packages"

Escenario: ASP.NET Core en Application por FrameworkReference
  Dado un csproj de Application con FrameworkReference Microsoft.AspNetCore.App
  Cuando se evalúan las reglas de paquetes
  Entonces falla igual que con un PackageReference prohibido

Escenario: SDK web en Domain
  Dado el canario de Domain con Sdk="Microsoft.NET.Sdk.Web"
  Cuando se evalúan las reglas de paquetes
  Entonces falla indicando el proyecto y que Domain no puede usar el SDK web

Escenario: paquete prohibido heredado de Directory.Build.props
  Dado un Directory.Build.props de canario que añade Npgsql a un proyecto de Application
  Cuando se evalúan las reglas de paquetes
  Entonces falla nombrando el proyecto, el paquete y el Directory.Build.props de origen

Escenario: paquete de servidor en Shared
  Dado DeviceCloud.Contracts de Shared con un PackageReference a Npgsql
  Cuando se evalúan las reglas de paquetes
  Entonces falla indicando que los proyectos compartidos no pueden depender de paquetes de servidor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Arquitectura | Reglas de paquetes sobre la solución real y canarios que deben fallar |

## Notas de diseño
- La lista concreta de paquetes prohibidos es una **decisión local** a partir de las dependencias aprobadas en los ADRs y en Q21, Q22 y Q28; se registra en el PR y se amplía con cada paquete nuevo que se apruebe.
- **Ampliación de E8** (Q108, resuelta el 2026-11-11): [0279](../08-mcp/0279-leer-el-exif-sin-ubicacion-en-get-metadata.md) añade a `PackageDependencyRules` una regla **por proyecto**: `MetadataExtractor*` y `XmpCore*` solo en `DeviceCloud.Storage.Infrastructure`. No cambia el alcance de este issue.
- Se lee el XML de los csproj (sin `dotnet list package`) para no depender de una restauración previa, igual que la regla de proyectos.
- En este issue el escenario de «permiso denegado» de la plantilla no aplica: no hay principales ni Nodos; su equivalente es el canario que debe fallar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
