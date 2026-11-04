# Backlog de issues

Formato: `docs/templates/issue.md`. Numeración global y correlativa. Tamaños admitidos: S o M (los L se dividen).

## Spikes previos (`00-spikes/`)

| # | Spike | Dónde se ejecuta | Depende de |
|---|---|---|---|
| [0001](00-spikes/0001-crear-suite-contrato-iblobstore-y-harness-comparativo.md) | S1 Suite de contrato de `IBlobStore` y harness | Nube | - |
| [0002](00-spikes/0002-ejecutar-comparativa-seaweedfs-rustfs-y-decidir-motor.md) | S1 Comparativa SeaweedFS vs RustFS y decisión | Nube | 0001 |
| [0003](00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md) | S2 Servidor MCP mínimo con OAuth sin DCR | Nube | - |
| [0004](00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md) | S2 Tool destructiva con MRTR y aprobación | Nube + 2 clientes MCP del usuario | 0003 |
| [0005](00-spikes/0005-preparar-entorno-de-medida-s3-android-en-la-nube.md) | S3 Servidor tus y material de medida | **Nube** | - |
| [0006](00-spikes/0006-medir-subida-de-5-gb-con-cortes-en-android-real.md) | S3 Medición en Android real | **Local (usuario)** | 0005 |
| [0007](00-spikes/0007-validar-propagacion-rslave-con-hot-plug-simulado-en-la-nube.md) | S4 Propagación rslave simulada | **Nube** | - |
| [0008](00-spikes/0008-verificar-deteccion-de-disco-usb-en-docker-en-el-portatil-real.md) | S4 USB real en el portátil | **Local (usuario)** | 0007 |
| [0009](00-spikes/0009-disenar-emparejamiento-takeout-con-fixtures-sinteticos.md) | S5 Algoritmo de emparejamiento con fixtures | Nube | - |
| [0010](00-spikes/0010-validar-emparejamiento-con-un-takeout-real-de-google-fotos.md) | S5 Validación con Takeout real | **Local (usuario)** | 0009 |

En los spikes, el escenario de "permiso denegado" de la plantilla se sustituye por "spike fallido o inconcluyente".

## E0 Fundaciones (`00-fundaciones/`)

La solución, los tests de arquitectura, la CI, el compose de infraestructura y la PWA/agente vacíos se hicieron en la Fase 0 (PR #1, rama de trabajo `claude/phase-0-skeleton-30w75r`; el nombre previsto originalmente era `phase-0/skeleton`). Lo pendiente:

| # | Issue | Depende de |
|---|---|---|
| [0011](00-fundaciones/0011-anadir-observabilidad-con-opentelemetry-y-logs-estructurados.md) | Observabilidad: OpenTelemetry y logs estructurados | - |
| [0012](00-fundaciones/0012-incorporar-el-servidor-al-compose-con-dockerfile-completo.md) | Servidor en el compose con Dockerfile completo | - |
| [0013](00-fundaciones/0013-crear-pipeline-de-release-con-imagen-del-servidor-y-agente-pc.md) | Pipeline de release | 0012 |
| [0014](00-fundaciones/0014-crear-base-de-pruebas-e2e-con-playwright.md) | Base de E2E con Playwright | 0012 |
| [0015](00-fundaciones/0015-validar-la-variante-dind-de-la-ci-en-un-runner-real.md) | Validar la variante DinD de la CI | - |

## E1 Identidad (`01-identidad/`)

Especificación del módulo: [docs/modules/identity.md](../docs/modules/identity.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0016](01-identidad/0016-modelar-el-dominio-de-identidad.md) | Dominio de identidad | M | - |
| [0017](01-identidad/0017-persistir-identidad-en-postgresql-con-ef-core.md) | Persistencia en PostgreSQL con EF Core | M | 0016 |
| [0018](01-identidad/0018-hashear-contrasenas-con-argon2id-y-aplicar-la-politica.md) | Argon2id y política de contraseñas | S | 0016 |
| [0019](01-identidad/0019-exponer-los-ajustes-de-identidad-con-valores-por-defecto.md) | Ajustes de identidad | S | 0016 |
| [0020](01-identidad/0020-registrar-eventos-de-seguridad-con-iauditlog-minimo.md) | `IAuditLog` mínimo y eventos de seguridad | M | 0017 |
| [0021](01-identidad/0021-crear-el-superadmin-con-el-asistente-de-primer-arranque.md) | Asistente de primer arranque | S | 0017, 0018, 0019, 0020 |
| [0022](01-identidad/0022-configurar-openiddict-como-servidor-de-autorizacion.md) | OpenIddict como servidor de autorización | M | 0017, 0019 |
| [0023](01-identidad/0023-iniciar-sesion-en-la-pwa-con-authorization-code-y-pkce.md) | Login con Authorization Code + PKCE | M | 0018, 0020, 0021, 0022 |
| [0024](01-identidad/0024-gestionar-sesiones-con-refresh-rotatorio-y-cierre-de-sesion.md) | Sesiones, refresh rotatorio y reutilización | M | 0023 |
| [0025](01-identidad/0025-dar-de-alta-usuarios-con-invitacion-de-un-solo-uso.md) | Alta por invitación | M | 0023 |
| [0026](01-identidad/0026-aplicar-roles-globales-en-la-gestion-de-usuarios.md) | Roles globales en la gestión de usuarios | M | 0025 |
| [0027](01-identidad/0027-cambiar-y-restablecer-contrasenas-y-desbloquear-cuentas.md) | Cambio y restablecimiento de contraseña, desbloqueo | S | 0024, 0026 |
| [0028](01-identidad/0028-vincular-dispositivos-con-codigo-de-un-solo-uso.md) | Vinculación de Dispositivos | M | 0023, 0025 |
| [0029](01-identidad/0029-gestionar-y-revocar-dispositivos-vinculados.md) | Gestión y revocación de Dispositivos | S | 0024, 0028 |
| [0030](01-identidad/0030-emitir-y-validar-tokens-opacos-con-scopes.md) | Emisión y validación de Tokens | M | 0023, 0025 |
| [0031](01-identidad/0031-listar-y-revocar-tokens.md) | Listado y revocación de Tokens | S | 0026, 0030 |
| [0032](01-identidad/0032-registrar-manualmente-clientes-oauth.md) | Registro manual de clientes OAuth (revisar tras S2) | M | 0024, 0026, 0003, 0004 |
| [0033](01-identidad/0033-desactivar-y-reactivar-usuarios.md) | Desactivación y reactivación de usuarios | M | 0026, 0029, 0031 |
| [0034](01-identidad/0034-crear-la-suite-de-contrato-de-iidentityprovider.md) | Suite de contrato de `IIdentityProvider` (casos de clientes condicionados a 0032) | M | 0001, 0024, 0029 |
| [0035](01-identidad/0035-crear-el-armazon-de-autenticacion-de-la-pwa.md) | PWA: armazón de autenticación | M | 0014, 0021, 0023, 0024, 0025, 0027 |
| [0036](01-identidad/0036-crear-las-pantallas-de-administracion-de-usuarios.md) | PWA: administración de usuarios | M | 0027, 0033, 0035 |
| [0037](01-identidad/0037-crear-las-pantallas-de-dispositivos-y-tokens.md) | PWA: Dispositivos y Tokens | M | 0029, 0031, 0035 |
| [0038](01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md) | PWA: clientes OAuth y consentimiento | S | 0032, 0035 |
| [0039](01-identidad/0039-probar-y-endurecer-la-seguridad-de-identidad.md) | Pruebas de seguridad de identidad | M | 0011, 0027, 0029, 0031, 0032, 0033 |
| [0040](01-identidad/0040-recuperar-el-acceso-del-superadmin-con-un-comando-fuera-de-banda.md) | Recuperación del superadmin fuera de banda (**propuesta, pendiente de Q32**) | S | 0012, 0027 |
