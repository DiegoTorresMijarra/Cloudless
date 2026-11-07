---
id: 0136
titulo: Modelar y persistir los ajustes de negocio con siembra desde el entorno y lectura en caliente
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0029, ADR-0022, ADR-0002, ADR-0006]
depende_de: []
estado: pendiente
---

## Contexto
Decisión del usuario para E5 ([Q17](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), [ADR-0029](../../docs/adr/0029-ajustes-de-negocio-en-base-de-datos.md)): los ajustes de negocio se guardan en la base de datos y se editan desde la PWA; la variable de entorno solo siembra el valor inicial y, si difiere de la base de datos una vez editado, se avisa en el log. El módulo Settings (`DeviceCloud.Settings.*`) existe vacío desde la Fase 0. Este issue pone el modelo, la persistencia, la siembra y la lectura; la API de edición llega en 0137 y el paso de los módulos a Settings en 0138. Ver [settings.md §3, §4 y §7.1](../../docs/modules/settings.md#3-modelo-de-datos).

## Alcance
- `Settings.Contracts`: `SettingDefinition`, `SettingKind`, `ISettingCatalogContribution`, `ISettingRuleContribution`, `ISettingsReader`, `ISettingsSnapshot`, el evento `SettingChanged` e `ISettingsEventHandler<T>` (settings.md §4.1).
- `Settings.Domain`: validación de un valor contra su definición (tipo, rango, nulo, campos de un compuesto).
- Tabla `settings.Setting` y migración del esquema `settings`; puertos `ISettingRepository`, `ISettingsEditLock`, `ISettingsConfigurationSource` e `ISettingsUnitOfWork` con sus adaptadores.
- Caso de uso `SeedSettings` al arrancar el Host, con los cuatro casos de settings.md §7.1 (sin fila; nunca editado con la configuración igual o distinta; editado con la configuración distinta → aviso en el log) y la vuelta al valor por defecto, marcada `invalid`, de un valor guardado que ya no es válido.
- `ISettingsReader` *singleton* con la instantánea en memoria y su `Revision`.
- Reglas de arquitectura: `Settings.Domain` y `Settings.Application` sin EF Core ni ASP.NET Core; `Settings.Application` solo referencia `Identity.Contracts` y `Audit.Contracts`; ningún `Domain` ni `Application` de otro módulo referencia `Settings.Contracts`.

## Fuera de alcance
- API de consulta y edición (0137). Catálogos de los módulos y cambio de sus adaptadores de ajustes (0138). Pantalla (0167).

## Criterios de aceptación
```gherkin
Escenario: siembra desde la configuración
  Dado un catálogo de prueba con "Test:Limit" (entero, por defecto 10, rango 1–100) y la variable de entorno Test__Limit=20
  Cuando arranca el Host con la base de datos vacía
  Entonces existe la fila "Test:Limit" con valor 20, Source = Environment y Version = 1, e ISettingsReader.Current devuelve 20

Escenario: sin configuración, el valor por defecto
  Dado el mismo catálogo sin variable de entorno
  Cuando arranca el Host con la base de datos vacía
  Entonces la fila tiene valor 10 y Source = Default

Escenario: la configuración manda mientras nadie edita
  Dado la fila "Test:Limit" = 20 con Source = Environment
  Cuando arranca el Host con Test__Limit=30
  Entonces la fila pasa a 30 con Version + 1

Escenario: editado, manda la base de datos y se avisa
  Dado la fila "Test:Limit" = 50 con Source = Edited
  Cuando arranca el Host con Test__Limit=30
  Entonces la fila sigue en 50, ISettingsReader devuelve 50 y el log tiene un aviso Warning con la clave y los dos valores

Escenario: error, configuración inválida impide arrancar si el ajuste no está editado
  Dado Test__Limit=500 (fuera de rango) y la fila "Test:Limit" sin editar (o sin fila)
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra la clave y el rango

Escenario: error, configuración inválida con el ajuste editado
  Dado Test__Limit=500 (fuera de rango) y la fila "Test:Limit" = 50 con Source = Edited
  Cuando arranca el Host
  Entonces arranca con 50 y el log tiene un aviso Warning con la clave y el motivo (revisión del PR #12, N11)

Escenario: valor guardado inválido tras un cambio de rango
  Dado la fila "Test:Limit" = 150 con Source = Edited y un catálogo cuyo rango es ahora 1–100
  Cuando arranca el Host
  Entonces arranca, ISettingsReader devuelve 10 (por defecto) y el ajuste queda marcado invalid, con un error en el log

Escenario: permiso denegado, un módulo de dominio no puede depender de Settings
  Dado un proyecto Domain o Application de otro módulo que referencia DeviceCloud.Settings.Contracts
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan con la regla de Settings
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Validación por tipo y rango (tabla de casos: entero, bytes, duración, porcentaje, booleano, compuesto, nulo) |
| Aplicación | `SeedSettings` en sus cuatro casos y con valor guardado inválido; claves duplicadas entre catálogos impiden arrancar |
| Integración | Migración y repositorio con PostgreSQL; arranque del Host con variables de entorno |
| Arquitectura | Reglas de Settings del alcance |

## Notas de diseño
- La clave del catálogo coincide con la ruta de configuración (`Storage:DefaultTrashDays` ↔ `Storage__DefaultTrashDays`).
- Mientras `Source` no sea `Edited`, la configuración sigue mandando en cada arranque (interpretación del agente de «solo siembra el valor inicial», settings.md §7.1).
- La instantánea es inmutable; cada caso de uso de cualquier módulo la lee una vez al empezar. La recarga es monótona por `Version` de cada clave (settings.md §7.2, N12).
- **Permiso denegado** (revisión del PR #12, N16): este issue no expone ningún endpoint ni caso de uso con principal (la siembra y la lectura son de sistema), así que no tiene un escenario de permiso denegado por usuario; el que hay es la regla de arquitectura. Los de usuario están en 0137 (admin, Token y superadmin fuera de `Pwa`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
