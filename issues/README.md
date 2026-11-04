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
