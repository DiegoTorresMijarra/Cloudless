# ADR-0017: Estrategia de testing por capas y adaptadores

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Decisión
| Capa | Herramientas | Qué cubre |
|---|---|---|
| Dominio | xUnit + tests de propiedades (FsCheck/CsCheck) | Autorización (tablas de verdad), retención, GC (nunca borra un blob referenciado), árbol |
| Aplicación | xUnit con fakes de puertos | Casos de uso |
| Arquitectura | NetArchTest/ArchUnitNET | Reglas de dependencia hexagonal |
| **Contrato por puerto** | Suites abstractas | `IBlobStore`, `IReplicationTarget`, `IImportSource`, `IIdentityProvider`: cada adaptador hereda y pasa la suite |
| Integración | **Testcontainers for .NET** | PostgreSQL, SeaweedFS, RustFS, servidor completo; flujo de backup por API y tus |
| MCP | Cliente MCP del SDK contra el servidor en contenedor | Tools, autorización por scopes, MRTR y aprobaciones |
| E2E web | **Playwright** | PWA: login, navegación, restauración, administración |
| Agentes | Kotlin (JUnit, instrumentados) y .NET | Motor de backup contra servidor en contenedor; export a disco simulado |
| Recuperación | E2E | Servidor muerto → servidor nuevo restaurado desde disco de export |

- CI con **Docker-in-Docker** (o socket del runner) para Testcontainers.
- Las nubes externas se prueban con fakes HTTP basados en contratos grabados; las pruebas reales contra proveedores son manuales u opcionales.
- La suite de contrato de `IBlobStore` es la base del spike SeaweedFS vs RustFS.

## Consecuencias
- Positivas: cada adaptador es intercambiable con garantías.
- Negativas: CI más lenta. Se separa en etapas (unit → contrato/integración → E2E).
