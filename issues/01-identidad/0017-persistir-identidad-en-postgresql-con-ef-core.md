---
id: 0017
titulo: Persistir el dominio de identidad en PostgreSQL con EF Core y migraciones del módulo
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0002, ADR-0017]
depende_de: [0016]
estado: pendiente
---

## Contexto
ADR-0006 fija PostgreSQL con EF Core y un esquema por módulo. Identity es el primer módulo con persistencia, así que este issue además introduce los paquetes de EF Core/Npgsql en el CPM y la convención de migraciones que seguirán los demás módulos. Ver [identity.md §2 y §3.1](../../docs/modules/identity.md#3-puertos).

## Alcance
- Puertos de salida en `DeviceCloud.Identity.Application`: `IUserRepository`, `IInstallationRepository`, `IInvitationRepository`, `IDeviceRepository`, `IDeviceLinkCodeRepository`, `ITokenStore` (firmas de §3.1).
- `IdentityDbContext` en `DeviceCloud.Identity.Infrastructure`, esquema `identity`, tabla de historial de migraciones propia del módulo, migración inicial.
- Restricciones: único `NormalizedUserName`, único `Token.Prefix`, índice parcial "una Invitación vigente por (UserId, Purpose)" y "un Código vigente por usuario", fila única de `Installation`, concurrencia optimista por `RowVersion` (`xmin`).
- Operaciones atómicas: `TryCompleteAsync` (Installation + superadmin en una transacción), `TryConsumeAsync` y `TryRedeemAsync` con `UPDATE … WHERE … IS NULL`.
- Registro del módulo en el Host (`AddIdentityModule`) y aplicación de migraciones al arrancar (decisión local; desactivable por configuración).
- Paquetes `Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL` y herramientas de diseño en `Directory.Packages.props`.

## Fuera de alcance
- Tablas de OpenIddict (0022) y de auditoría (0020).
- Casos de uso.

## Criterios de aceptación
```gherkin
Escenario: guardar y recuperar un usuario
  Dado una base PostgreSQL vacía con las migraciones aplicadas
  Cuando se guarda un User con su UserCredential y se recupera por nombre normalizado
  Entonces se obtiene el mismo agregado

Escenario: nombre de usuario duplicado
  Dado un usuario "diego"
  Cuando se guarda otro usuario "Diego"
  Entonces el repositorio informa username_taken y no se guarda nada

Escenario: canje concurrente de un Código de vinculación
  Dado un Código de vinculación vigente
  Cuando dos peticiones lo canjean a la vez
  Entonces solo una obtiene el código y la otra recibe null

Escenario: primer arranque concurrente
  Dado una instalación sin completar
  Cuando dos llamadas a TryCompleteAsync se ejecutan a la vez
  Entonces solo una devuelve true y existe un único superadmin

Escenario: conflicto de concurrencia
  Dado dos copias del mismo User modificadas a la vez
  Cuando se guardan ambas
  Entonces la segunda falla con un error de concurrencia y no sobrescribe la primera

Escenario: arranque sin base de datos
  Dado una cadena de conexión a un PostgreSQL inaccesible
  Cuando arranca el Host con migraciones automáticas
  Entonces el arranque falla con un mensaje que indica el problema de conexión
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Repositorios y migraciones contra PostgreSQL con Testcontainers; concurrencia de `TryRedeemAsync`, `TryConsumeAsync` y `TryCompleteAsync` |
| Arquitectura | EF Core solo aparece en `Identity.Infrastructure`; `Identity.Application` no referencia `Identity.Infrastructure` |

## Notas de diseño
- Las colecciones (`ScopeNodeIds`, `ScopeActions`) se guardan como arrays de PostgreSQL (decisión local).
- La migración inicial no siembra datos: no hay usuarios por defecto.
- Los paquetes de EF Core y Npgsql solo en `Identity.Infrastructure`: lo verifican también las reglas de paquetes por capa del issue 0099 ([Q13](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
