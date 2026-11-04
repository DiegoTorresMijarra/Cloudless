# ADR-0022: Once módulos, con Notifications y Settings

- Estado: Aceptado
- Fecha: 2026-11-04
- Complementa a [ADR-0002](0002-monolito-modular-hexagonal.md) (no lo sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0002](0002-monolito-modular-hexagonal.md) enumera **diez** módulos del monolito (Identity, Authorization, Storage, Ingest, Backup, Replication, Migration, Approvals, Audit, Settings). La [arquitectura §2](../research/03-arquitectura-propuesta.md#2-módulos-monolito-modular) enumera **once**: añade **Notifications** (que exige [ADR-0020](0020-notificaciones.md)) y llama al último «Admin/Settings».

La Fase 0 creó los once módulos, con Settings como `DeviceCloud.Settings.*`, y dejó la discrepancia como pregunta abierta ([Q10](../research/04-handoff-especificador.md#preguntas-abiertas)). El usuario la ha resuelto (2026-11-04): se confirman los once módulos. Este ADR lo registra sin editar ADR-0002.

## Opciones consideradas
- **A.** Diez módulos (lectura literal de ADR-0002): los avisos de ADR-0020 vivirían dentro de otro módulo (p. ej. Approvals o Backup).
- **B. Once módulos**: Notifications es un módulo propio y Settings se llama `DeviceCloud.Settings.*` (no «Admin»).
- **C.** Once módulos con un módulo «Admin» que agrupe la administración de todos los demás.

## Decisión
**Opción B.**
- Los módulos del monolito son **once**: Identity, Authorization, Storage, Ingest, Backup, Replication, Migration, Approvals, **Notifications**, Audit y **Settings**.
- **Notifications** es el módulo de [ADR-0020](0020-notificaciones.md): canales (Web Push, notificación local Android, webhooks) detrás del puerto `INotificationChannel`. Consume eventos de los demás módulos y no ofrece fachadas que decidan nada en otros módulos.
- **Settings** se llama `DeviceCloud.Settings.*` (Domain, Application, Infrastructure, Contracts). Es el «Admin/Settings» de la arquitectura: configuración global y valores por defecto (`ISettingsRepository`). La **administración** de cada área (usuarios, Espacios, ACL, asignaciones) sigue en su módulo y no se centraliza en Settings.
- Mientras Settings no tenga épica, cada módulo lee sus ajustes de la configuración con su propio puerto (`IIdentitySettings`, `IStorageSettings`, `IAuthorizationSettings`). La edición desde la PWA se especifica con la administración de E5 ([Q17](../research/04-handoff-especificador.md#preguntas-abiertas)).
- Las reglas de ADR-0002 (capas por módulo, comunicación por `Contracts` o eventos en proceso, tests de arquitectura) se aplican igual a los once módulos.

## Consecuencias
- Positivas:
  - La solución de la Fase 0 ya coincide con la decisión: no hay que mover ni renombrar proyectos.
  - Los avisos tienen un dueño claro y no se mezclan con la lógica de Backup o Approvals.
- Negativas:
  - Un módulo más que mantener en los tests de arquitectura.
  - Settings existe sin épica: hasta E5 solo tiene proyectos vacíos.
- Implementación: estructura creada en la Fase 0 (PR #1). Notifications se especifica en E9 y la edición de ajustes, en E5.
