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
| [0012](00-fundaciones/0012-incorporar-el-servidor-al-compose-con-dockerfile-completo.md) | Servidor en el compose con Dockerfile completo, perfil `proxy` con Caddy y `ForwardedHeaders` de confianza (Q12, Q35) | - |
| [0013](00-fundaciones/0013-crear-pipeline-de-release-con-imagen-del-servidor-y-agente-pc.md) | Pipeline de release | 0012 |
| [0014](00-fundaciones/0014-crear-base-de-pruebas-e2e-con-playwright.md) | Base de E2E con Playwright | 0012 |
| [0015](00-fundaciones/0015-validar-la-variante-dind-de-la-ci-en-un-runner-real.md) | Validar la variante DinD de la CI | - |
| [0099](00-fundaciones/0099-prohibir-paquetes-nuget-por-capa-en-los-tests-de-arquitectura.md) | Paquetes NuGet prohibidos por capa en los tests de arquitectura (Q13) | - |

## E1 Identidad (`01-identidad/`)

Especificación del módulo: [docs/modules/identity.md](../docs/modules/identity.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0016](01-identidad/0016-modelar-el-dominio-de-identidad.md) | Dominio de identidad | M | - |
| [0017](01-identidad/0017-persistir-identidad-en-postgresql-con-ef-core.md) | Persistencia en PostgreSQL con EF Core | M | 0016 |
| [0018](01-identidad/0018-hashear-contrasenas-con-argon2id-y-aplicar-la-politica.md) | Argon2id y política de contraseñas NIST (Q15) | S | 0016 |
| [0019](01-identidad/0019-exponer-los-ajustes-de-identidad-con-valores-por-defecto.md) | Ajustes de identidad | S | 0016 |
| [0020](01-identidad/0020-registrar-eventos-de-seguridad-con-iauditlog-minimo.md) | `IAuditLog` mínimo y eventos de seguridad | M | 0017 |
| [0021](01-identidad/0021-crear-el-superadmin-con-el-asistente-de-primer-arranque.md) | Asistente de primer arranque con código de instalación (Q23) | S | 0017, 0018, 0019, 0020 |
| [0022](01-identidad/0022-configurar-openiddict-como-servidor-de-autorizacion.md) | OpenIddict como servidor de autorización | M | 0017, 0019 |
| [0023](01-identidad/0023-iniciar-sesion-en-la-pwa-con-authorization-code-y-pkce.md) | Login con Authorization Code + PKCE | M | 0018, 0020, 0021, 0022 |
| [0024](01-identidad/0024-gestionar-sesiones-con-refresh-rotatorio-y-cierre-de-sesion.md) | Sesiones, refresh rotatorio y reutilización | M | 0023 |
| [0025](01-identidad/0025-dar-de-alta-usuarios-con-invitacion-de-un-solo-uso.md) | Alta por invitación | M | 0023 |
| [0026](01-identidad/0026-aplicar-roles-globales-en-la-gestion-de-usuarios.md) | Roles globales en la gestión de usuarios | M | 0025 |
| [0027](01-identidad/0027-cambiar-y-restablecer-contrasenas-y-desbloquear-cuentas.md) | Cambio y restablecimiento de contraseña, desbloqueo | S | 0024, 0026 |
| [0028](01-identidad/0028-vincular-dispositivos-con-codigo-de-un-solo-uso.md) | Vinculación de Dispositivos | M | 0023, 0025 |
| [0029](01-identidad/0029-gestionar-y-revocar-dispositivos-vinculados.md) | Gestión, revocación y revinculación de Dispositivos sobre el mismo `Device` (Q34) | M | 0024, 0028 |
| [0030](01-identidad/0030-emitir-y-validar-tokens-opacos-con-scopes.md) | Emisión y validación de Tokens | M | 0023, 0025 |
| [0031](01-identidad/0031-listar-y-revocar-tokens.md) | Listado y revocación de Tokens | S | 0026, 0030 |
| [0032](01-identidad/0032-registrar-manualmente-clientes-oauth.md) | Registro manual de clientes OAuth (revisar tras S2) | M | 0024, 0026, 0003, 0004 |
| [0033](01-identidad/0033-desactivar-y-reactivar-usuarios.md) | Desactivación y reactivación de usuarios | M | 0026, 0029, 0031 |
| [0034](01-identidad/0034-crear-la-suite-de-contrato-de-iidentityprovider.md) | Suite de contrato de `IIdentityProvider` (casos de clientes condicionados a 0032) y credencial de Dispositivo: gracia, cadena única y Sesión vigente (Q33, movido desde 0029) | M | 0001, 0024, 0029 |
| [0035](01-identidad/0035-crear-el-armazon-de-autenticacion-de-la-pwa.md) | PWA: armazón de autenticación | M | 0014, 0021, 0023, 0024, 0025, 0027 |
| [0036](01-identidad/0036-crear-las-pantallas-de-administracion-de-usuarios.md) | PWA: administración de usuarios | M | 0027, 0033, 0035 |
| [0037](01-identidad/0037-crear-las-pantallas-de-dispositivos-y-tokens.md) | PWA: Dispositivos y Tokens | M | 0029, 0031, 0035 |
| [0038](01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md) | PWA: clientes OAuth y consentimiento | S | 0032, 0035 |
| [0039](01-identidad/0039-probar-y-endurecer-la-seguridad-de-identidad.md) | Pruebas de seguridad de identidad | M | 0011, 0012, 0027, 0029, 0031, 0032, 0033 |
| [0040](01-identidad/0040-recuperar-el-acceso-del-superadmin-con-un-comando-fuera-de-banda.md) | Recuperación del superadmin fuera de banda (Q32) | S | 0012, 0027 |
| [0073](01-identidad/0073-bloquear-por-cuenta-y-direccion-de-origen-en-el-perfil-expuesto-a-internet.md) | Bloqueo por cuenta y dirección de origen, además de por cuenta, en el perfil Internet (Q32; proxies de confianza de Q35 en 0012) | M | 0012, 0019, 0023, 0027, 0036 |

## E2 Almacenamiento (`02-almacenamiento/`)

Especificación del módulo: [docs/modules/storage.md](../docs/modules/storage.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias). El adaptador S3 de producción (0047) espera al spike S1 (0002); hasta entonces E2 funciona con el adaptador FileSystem. El spike 0065 no depende de nada y puede adelantarse.

Los números 0070 y 0072 no se usan: eran la propuesta de borrado definitivo de usuarios, que queda fuera del MVP ([Q42](../docs/research/04-handoff-especificador.md#preguntas-abiertas); se conservan en el historial de git del PR #3).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0041](02-almacenamiento/0041-modelar-el-dominio-del-arbol-de-espacios-y-nodos.md) | Dominio del árbol: Espacios, Nodos y nombres normalizados | M | - |
| [0042](02-almacenamiento/0042-modelar-versiones-politica-de-versionado-y-cuotas-en-el-dominio.md) | Dominio de Versiones, política de versionado, retención y cuotas | M | 0041 |
| [0043](02-almacenamiento/0043-exponer-los-ajustes-de-storage-con-valores-por-defecto.md) | Ajustes de Storage | S | 0042 |
| [0044](02-almacenamiento/0044-persistir-espacios-y-nodos-con-nodeclosure-en-postgresql.md) | Persistencia de Espacios y Nodos con `NodeClosure` | M | 0017, 0041 |
| [0045](02-almacenamiento/0045-persistir-versiones-blobs-overrides-y-contadores-de-uso.md) | Persistencia de Versiones, Blobs, overrides y contadores | M | 0042, 0044 |
| [0046](02-almacenamiento/0046-endurecer-el-adaptador-filesystem-y-ampliar-la-suite-de-contrato-de-iblobstore.md) | Adaptador FileSystem endurecido y suite de contrato ampliada | M | 0001, 0043 |
| [0047](02-almacenamiento/0047-completar-el-adaptador-s3-de-produccion-con-el-motor-elegido.md) | Adaptador S3 de producción (**tras S1**) | M | 0002, 0046 |
| [0048](02-almacenamiento/0048-conectar-storage-con-identity-mediante-consultas-y-eventos.md) | Consultas y eventos entre Identity y Storage (`UserCreated`) | M | 0026, 0028, 0033 |
| [0049](02-almacenamiento/0049-autorizar-acciones-sobre-nodos-con-una-politica-provisional.md) | Autorización provisional sobre Nodos (`IAuthorizationService`) | M | 0020, 0022, 0030, 0044, 0048 |
| [0050](02-almacenamiento/0050-crear-y-administrar-espacios.md) | Crear y administrar Espacios | M | 0043, 0045, 0049 |
| [0051](02-almacenamiento/0051-crear-el-espacio-personal-de-cada-usuario.md) | Espacio personal automático | S | 0050 |
| [0052](02-almacenamiento/0052-crear-carpetas-listar-y-consultar-nodos.md) | Crear carpetas, listar y consultar Nodos | M | 0050 |
| [0053](02-almacenamiento/0053-mover-y-renombrar-nodos-de-forma-atomica.md) | Mover y renombrar Nodos | M | 0052 |
| [0054](02-almacenamiento/0054-crear-el-deviceroot-de-cada-dispositivo.md) | `DeviceRoot` automático en la raíz del Espacio personal, movible dentro del Espacio (Q44) | S | 0029, 0051, 0052 |
| [0055](02-almacenamiento/0055-almacenar-blobs-y-crear-versiones-con-resolucion-de-conflictos.md) | Blobs y Versiones con conflictos entre Dispositivos | M | 0046, 0052, 0054 |
| [0056](02-almacenamiento/0056-aplicar-cuotas-por-espacio-y-por-usuario.md) | Cuotas por Espacio y por usuario | M | 0055 |
| [0057](02-almacenamiento/0057-descargar-contenido-y-consultar-el-historial-de-versiones.md) | Descarga con rangos e historial de Versiones | M | 0055 |
| [0058](02-almacenamiento/0058-restaurar-y-borrar-versiones-anteriores.md) | Restaurar y borrar Versiones anteriores | S | 0056, 0057 |
| [0059](02-almacenamiento/0059-configurar-la-politica-de-versionado-por-espacio-y-por-carpeta.md) | Política de versionado por Espacio y por carpeta | M | 0055 |
| [0060](02-almacenamiento/0060-programar-los-trabajos-de-mantenimiento-y-aplicar-la-retencion.md) | Trabajos de mantenimiento y retención | M | 0051, 0054, 0056, 0059 |
| [0061](02-almacenamiento/0061-enviar-nodos-a-la-papelera-y-restaurarlos.md) | Papelera y restauración | M | 0053, 0055 |
| [0062](02-almacenamiento/0062-vaciar-la-papelera-y-purgar-los-nodos-caducados.md) | Vaciado y caducidad de la papelera | M | 0060, 0061 |
| [0063](02-almacenamiento/0063-recolectar-blobs-huerfanos-con-mark-and-sweep.md) | GC de Blobs (mark and sweep) | M | 0060, 0062 |
| [0064](02-almacenamiento/0064-probar-las-propiedades-del-gc-con-subidas-concurrentes.md) | Test de propiedades del GC con concurrencia | M | 0058, 0062, 0063 |
| [0065](02-almacenamiento/0065-validar-la-decodificacion-heic-y-elegir-la-biblioteca-de-imagenes.md) | Spike: HEIC y biblioteca de imágenes | S | - |
| [0066](02-almacenamiento/0066-generar-miniaturas-de-imagenes-en-segundo-plano.md) | Miniaturas de imágenes en segundo plano | M | 0057, 0064, 0065 |
| [0067](02-almacenamiento/0067-reaccionar-a-la-desactivacion-y-reactivacion-de-usuarios.md) | Reacción a la desactivación y reactivación de usuarios | S | 0050, 0051 |
| [0068](02-almacenamiento/0068-eliminar-un-espacio-con-todo-su-contenido.md) | Eliminar un Espacio con su contenido | M | 0051, 0062 |
| [0069](02-almacenamiento/0069-reasignar-los-espacios-de-un-usuario-desactivado.md) | Reasignar los Espacios de un usuario desactivado | S | 0051, 0056, 0057, 0067 |
| [0071](02-almacenamiento/0071-verificar-la-cobertura-de-auditoria-de-storage.md) | Cobertura de auditoría de Storage | S | 0054, 0058, 0066, 0068, 0069 |

## E3 Autorización (`03-autorizacion/`)

Especificación del módulo: [docs/modules/authorization.md](../docs/modules/authorization.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias). Ningún issue de E1 ni de E2 está implementado todavía. El núcleo de E3 (fase A: 0074–0080, 0083, 0084 y 0087–0089) necesita antes de E1 0016–0031 y 0033, y de E2 0041–0045, 0048–0052 y 0054 (árbol, `NodeClosure`, `IStorageQueries` y la política provisional de 0049); la fase B (0085, 0086 y 0097) necesita además 0053; la fase C (0081, 0082, 0090–0094, 0096 y 0098), el resto de E2 hasta 0069 (sin 0047, 0058 ni 0063–0066) y el spike 0001 (proyecto `tests/Contracts`, que usan 0092 y 0094); la fase D (0095), la PWA de E1 (0035, 0036) y E0 0012 y 0014. El detalle y un orden por fases están en [docs/prompts/implementacion-local-e3.md](../docs/prompts/implementacion-local-e3.md). Las pantallas del diálogo de compartir, la explicación de permisos y el visor de auditoría son de E5.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0074](03-autorizacion/0074-modelar-el-dominio-de-acl-grupos-y-asignaciones-de-admin.md) | Dominio de la ACL, grupos y asignaciones de admin | M | 0049 |
| [0075](03-autorizacion/0075-resolver-permisos-efectivos-en-el-dominio-con-tabla-de-verdad.md) | Resolución de permisos en el dominio (tablas de verdad y oráculo) | M | 0074 |
| [0076](03-autorizacion/0076-persistir-grupos-acl-y-asignaciones-en-postgresql.md) | Persistencia de grupos, ACL y asignaciones | M | 0017, 0074 |
| [0077](03-autorizacion/0077-sustituir-la-politica-provisional-por-la-resolucion-con-acl-heredable.md) | Sustituir la política provisional de 0049 por la ACL heredable (cierra el riesgo de Q37) | M | 0049, 0052, 0075, 0076 |
| [0078](03-autorizacion/0078-aplicar-los-limites-de-tokens-dispositivos-y-clientes-oauth.md) | Límites de Tokens, Dispositivos y clientes OAuth (Q26, Q49) | M | 0054, 0077 |
| [0079](03-autorizacion/0079-gestionar-las-asignaciones-de-admin.md) | Asignaciones de admin y `IAdministrationScope`, con los Espacios de los usuarios asignados (Q53) | M | 0048, 0050, 0076 |
| [0080](03-autorizacion/0080-restringir-la-gestion-de-usuarios-del-admin-a-sus-asignados.md) | Gestión de usuarios del admin limitada a sus asignados (cierra Q19) | M | 0027, 0029, 0031, 0033, 0079 |
| [0081](03-autorizacion/0081-restringir-la-administracion-global-de-espacios-al-admin-asignado.md) | Administración global de Espacios limitada al admin asignado | M | 0056, 0068, 0069, 0079 |
| [0082](03-autorizacion/0082-cambiar-el-propietario-de-un-espacio-con-las-reglas-de-e3.md) | Cambio de propietario de un Espacio con las reglas de E3 | M | 0077, 0081 |
| [0083](03-autorizacion/0083-gestionar-grupos-de-usuarios-planos.md) | Grupos de usuarios planos | M | 0079 |
| [0084](03-autorizacion/0084-consultar-y-modificar-la-acl-de-un-nodo-con-share-limitado.md) | API de ACL con `share` limitado | M | 0052, 0077, 0083 |
| [0085](03-autorizacion/0085-cortar-la-herencia-de-una-carpeta.md) | Marca «sin herencia» | S | 0053, 0084 |
| [0086](03-autorizacion/0086-explicar-los-permisos-efectivos-sobre-un-nodo.md) | Explicar los permisos efectivos | M | 0078, 0085 |
| [0087](03-autorizacion/0087-listar-el-directorio-de-principales-y-lo-compartido-conmigo.md) | Directorio de principales y «compartido conmigo» | S | 0084 |
| [0088](03-autorizacion/0088-validar-los-scopes-de-los-tokens-en-la-emision.md) | Validación de scopes de Tokens en la emisión (cierra Q24) | S | 0030, 0078 |
| [0089](03-autorizacion/0089-ampliar-la-auditoria-con-columnas-y-agregacion-de-repetidas.md) | Auditoría: columnas y agregación de repetidas | M | 0020, 0052 |
| [0090](03-autorizacion/0090-consultar-la-auditoria-con-alcance-por-rol.md) | Consulta de la auditoría por rol | M | 0079, 0089 |
| [0091](03-autorizacion/0091-limpiar-acl-y-asignaciones-de-nodos-espacios-y-roles-que-desaparecen.md) | Limpieza de ACL y asignaciones | S | 0062, 0068, 0079, 0085 |
| [0092](03-autorizacion/0092-probar-el-contrato-de-iauthorizationservice-y-sus-propiedades.md) | Contrato de `IAuthorizationService` y propiedades (necesita el proyecto `tests/Contracts` de 0001) | M | 0001, 0078, 0085, 0086 |
| [0093](03-autorizacion/0093-probar-los-intercalados-de-concurrencia-de-la-autorizacion.md) | Intercalados de concurrencia | M | 0082, 0083, 0085 |
| [0094](03-autorizacion/0094-medir-el-rendimiento-de-la-resolucion-en-arboles-grandes.md) | Rendimiento en árboles grandes y autorización en lote | M | 0078, 0085, 0086, 0092 |
| [0095](03-autorizacion/0095-crear-las-pantallas-de-grupos-y-asignaciones-de-admin.md) | PWA: grupos y asignaciones de admin | M | 0036, 0079, 0083 |
| [0096](03-autorizacion/0096-verificar-la-cobertura-de-auditoria-y-el-cierre-del-riesgo-de-e2.md) | Cobertura de auditoría y cierre del riesgo de E2 | S | 0080, 0081, 0082, 0084, 0085, 0086, 0087, 0088, 0090, 0091 |
| [0097](03-autorizacion/0097-controlar-la-concurrencia-de-la-edicion-de-la-acl.md) | Concurrencia de la edición de la ACL (`ETag`, doble lectura, orden de bloqueo) | S | 0053, 0083, 0084 |
| [0098](03-autorizacion/0098-aplicar-la-retencion-configurable-de-la-auditoria.md) | Retención configurable de la auditoría | S | 0060, 0089 |
