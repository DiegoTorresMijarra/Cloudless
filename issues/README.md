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

Especificación del módulo: [docs/modules/identity.md](../docs/modules/identity.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias), salvo **0073**, que depende de **0060** (E2: crea `DeviceCloud.Jobs` y `IMaintenanceLock`, que usa su barrido diario de `LoginLockout`) y se implementa después de E2 (excepción de orden de épica, auditoría de coherencia del 2026-11-24).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0016](01-identidad/0016-modelar-el-dominio-de-identidad.md) | Dominio de identidad | M | - |
| [0017](01-identidad/0017-persistir-identidad-en-postgresql-con-ef-core.md) | Persistencia en PostgreSQL con EF Core | M | 0016 |
| [0018](01-identidad/0018-hashear-contrasenas-con-argon2id-y-aplicar-la-politica.md) | Argon2id y política de contraseñas NIST (Q15) | S | 0016 |
| [0019](01-identidad/0019-exponer-los-ajustes-de-identidad-con-valores-por-defecto.md) | Ajustes de identidad | S | 0016 |
| [0020](01-identidad/0020-registrar-eventos-de-seguridad-con-iauditlog-minimo.md) | `IAuditLog` mínimo y eventos de seguridad | M | 0017 |
| [0021](01-identidad/0021-crear-el-superadmin-con-el-asistente-de-primer-arranque.md) | Asistente de primer arranque con código de instalación (Q23) | S | 0017, 0018, 0019, 0020 |
| [0022](01-identidad/0022-configurar-openiddict-como-servidor-de-autorizacion.md) | OpenIddict como servidor de autorización, con el anillo de Data Protection cifrado con el certificado de la instalación (Q133) | M | 0017, 0019 |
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
| [0073](01-identidad/0073-bloquear-por-cuenta-y-direccion-de-origen-en-el-perfil-expuesto-a-internet.md) | Bloqueo por cuenta y dirección de origen, además de por cuenta, en el perfil Internet (Q32; proxies de confianza de Q35 en 0012) | M | 0012, 0019, 0023, 0027, 0036, 0060 |
| [0135](01-identidad/0135-forzar-la-revinculacion-de-un-dispositivo-desde-la-pwa.md) | Forzar `RelinkRequired` desde la PWA cuando el agente no llegó a conectarse (Q69) | M | 0029, 0034, 0037 |
| [0448](01-identidad/0448-generar-el-certificado-del-anillo-en-la-instalacion-y-comprobarlo-al-arrancar.md) | Certificado del anillo: generación en la instalación, secreto del compose, comprobación del anillo entero al arrancar y rotación (Q133, ADR-0046; número posterior a E11, ningún issue de E1 depende de él) | M | 0012, 0022, 0040 |

## E2 Almacenamiento (`02-almacenamiento/`)

Especificación del módulo: [docs/modules/storage.md](../docs/modules/storage.md). Orden sugerido de implementación: el de la tabla (respeta las dependencias). El adaptador S3 de producción (0047) espera al spike S1 (0002); hasta entonces E2 funciona con el adaptador FileSystem. El spike 0065 no depende de nada y puede adelantarse.

Los números 0070 y 0072 no se usan: eran la propuesta de borrado definitivo de usuarios, que queda fuera del MVP ([Q42](../docs/research/05-preguntas-resueltas.md#q42); se conservan en el historial de git del PR #3).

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
| [0451](03-autorizacion/0451-leer-una-sola-vez-los-ancestros-de-los-hermanos-al-autorizar-un-listado.md) | Ancestros de los hermanos leídos una sola vez al autorizar un listado (Q143). **Después de E5** | S | 0094, 0139, 0176 |

## E4 Ingesta y protocolo de backup (`04-ingesta-backup/`)

Especificación: [docs/modules/backup.md](../docs/modules/backup.md) (Jobs, Ejecuciones, plan y borrados), [docs/modules/ingest.md](../docs/modules/ingest.md) (tus, staging y alta de Versiones) y [docs/modules/protocolo-backup.md](../docs/modules/protocolo-backup.md) (contrato versionado con los agentes). E4 amplía Storage con la reserva de cuota y las consultas del protocolo (0100–0103, [storage.md §2.7](../docs/modules/storage.md#27-reservas-de-cuota-e4)). Orden sugerido de implementación: el de la tabla (respeta las dependencias). Fases para la implementación en local, con sus prerrequisitos de E1–E3 calculados por script, en [docs/prompts/implementacion-local-e4.md](../docs/prompts/implementacion-local-e4.md): **A** fundaciones y ampliación de Storage (0100–0108), **B** Jobs, Ejecuciones y plan (0109–0114), **C** subidas y cierre (0115–0119), **D** borrados, corte por Dispositivo, trabajos periódicos, límites y consultas (0120–0127), **E** verificación (0128–0131, 0133 y 0134; 0133 y 0134 salen de dividir 0130 en las revisiones del PR #9) y **F** revisión con el spike S3 (0132, tras 0006, que ejecuta el usuario). El agente PC y la app Android (`DeviceCloud.Client`, plugin Kotlin) son de E6 y E7; las pantallas, de E5.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0100](04-ingesta-backup/0100-modelar-y-persistir-las-reservas-de-cuota.md) | Reservas de cuota en Storage: modelo, tabla y admisión con lo reservado | M | 0045, 0056 |
| [0101](04-ingesta-backup/0101-reservar-cuota-y-consumir-la-reserva-al-crear-versiones.md) | Reservar cuota y consumir la reserva en `CommitVersion` (orden de bloqueos nivel 5 bis) | M | 0100 |
| [0102](04-ingesta-backup/0102-caducar-reservas-de-cuota-y-recalcular-lo-reservado.md) | Caducidad de reservas, recálculo de lo reservado y liberación al eliminar un Espacio | S | 0060, 0068, 0101 |
| [0103](04-ingesta-backup/0103-consultar-rutas-enlazar-con-prueba-de-posesion-y-acotar-la-papelera.md) | Consultas por ruta, `link` con prueba de posesión (Q71), papelera acotada y reglas de nombres | M | 0052, 0055, 0061 |
| [0104](04-ingesta-backup/0104-modelar-jobs-pautas-y-ejecuciones-en-el-dominio-de-backup.md) | Dominio de Backup: Jobs, pautas, orígenes, filtros y estados de la Ejecución | M | - |
| [0105](04-ingesta-backup/0105-modelar-subidas-y-staging-con-su-suite-de-contrato.md) | Dominio de Ingest y staging local con su suite de contrato | M | 0001 |
| [0106](04-ingesta-backup/0106-persistir-jobs-y-ejecuciones-en-postgresql.md) | Persistencia de Backup (esquema `backup`), ajustes y reglas de arquitectura | M | 0044, 0104 |
| [0107](04-ingesta-backup/0107-persistir-las-subidas-y-exponer-las-fachadas-de-ingest.md) | Persistencia de Ingest y fachadas `IIngestUploads` / `IIngestQueries` | M | 0044, 0105 |
| [0108](04-ingesta-backup/0108-definir-los-dtos-versionados-del-protocolo-y-negociar-la-version.md) | DTOs versionados del protocolo en `Shared/DeviceCloud.Contracts` y `426 protocol_unsupported` | S | 0028, 0106, 0107 |
| [0109](04-ingesta-backup/0109-gestionar-jobs-desde-una-sesion-interactiva.md) | Gestión de Jobs desde una sesión interactiva (Q72, Q73, Q74) | M | 0054, 0078, 0103, 0106 |
| [0110](04-ingesta-backup/0110-consultar-los-jobs-desde-el-agente.md) | Consulta de Jobs por el agente (Sesión `Device`, «ejecutar ahora») | S | 0108, 0109 |
| [0111](04-ingesta-backup/0111-abrir-reanudar-y-cancelar-ejecuciones.md) | Abrir, reanudar y cancelar Ejecuciones (una activa por Job, 10 al día) | M | 0110 |
| [0112](04-ingesta-backup/0112-clasificar-lotes-de-manifiesto-de-forma-idempotente.md) | Lotes de manifiesto idempotentes y clasificación `unchanged`/`link`/`upload` | M | 0103, 0107, 0111 |
| [0113](04-ingesta-backup/0113-cerrar-el-plan-y-reservar-la-cuota.md) | Cierre del plan y reserva de cuota (`507` si no cabe entero) | M | 0101, 0112 |
| [0114](04-ingesta-backup/0114-crear-las-versiones-de-link-y-activar-las-subidas.md) | Versiones de `link` por lotes y activación de las subidas | M | 0113 |
| [0115](04-ingesta-backup/0115-exponer-el-endpoint-tus-con-limites-y-cliente-de-pruebas.md) | Endpoint tus con límites, cliente tus de pruebas y suite de contrato del protocolo (Q77, Q79) | M | 0005, 0107, 0108 |
| [0116](04-ingesta-backup/0116-verificar-el-hash-y-crear-la-version-al-completar-la-subida.md) | Hash recalculado y alta de la Versión al completar cada subida (`460`) | M | 0101, 0115 |
| [0117](04-ingesta-backup/0117-consultar-el-estado-de-una-subida-y-reintentar-su-finalizacion.md) | Estado de una subida y reintento de su finalización | S | 0116 |
| [0118](04-ingesta-backup/0118-registrar-el-resultado-de-las-subidas-y-replanificar-tras-hash-mismatch.md) | Resultado de las subidas en la Ejecución y `replan` tras `hash_mismatch` | S | 0114, 0117 |
| [0119](04-ingesta-backup/0119-completar-la-ejecucion-con-su-informe-y-sus-eventos.md) | Completar la Ejecución con su informe y sus eventos (Q78) | M | 0118 |
| [0120](04-ingesta-backup/0120-propagar-los-borrados-del-plan-a-la-papelera.md) | Propagar los borrados del plan a la papelera | M | 0119 |
| [0121](04-ingesta-backup/0121-retener-los-borrados-masivos-hasta-la-confirmacion-del-usuario.md) | Borrados masivos pendientes de confirmación: más de 100, o más del 20 % de un origen con al menos 50 ficheros (Q75) | M | 0120 |
| [0122](04-ingesta-backup/0122-cortar-las-ejecuciones-de-dispositivos-revocados-o-inactivos.md) | Cortar las Ejecuciones de Dispositivos revocados, en `relink_required` o de usuarios desactivados | M | 0033, 0119 |
| [0123](04-ingesta-backup/0123-abandonar-ejecuciones-inactivas-y-reconciliar-las-reservas.md) | Abandono de Ejecuciones sin progreso o demasiado largas (Q82), reconciliación de reservas y purga de entradas | M | 0060, 0102, 0121, 0122 |
| [0124](04-ingesta-backup/0124-caducar-subidas-inactivas-y-limpiar-el-staging.md) | Caducidad de subidas inactivas y limpieza del staging | S | 0060, 0117 |
| [0125](04-ingesta-backup/0125-detectar-jobs-atrasados.md) | Jobs atrasados (`BackupJobOverdue`) | S | 0123 |
| [0126](04-ingesta-backup/0126-limitar-las-peticiones-del-protocolo-y-acotar-el-abuso.md) | Límite de peticiones del protocolo por Dispositivo y límites de abuso (Q76) | S | 0112, 0115 |
| [0127](04-ingesta-backup/0127-consultar-ejecuciones-e-informes-desde-la-pwa.md) | Ejecuciones, informes y estado de los Dispositivos desde la PWA; cancelación de cualquier Ejecución por el superadmin (Q74, Q82) | M | 0079, 0119 |
| [0128](04-ingesta-backup/0128-verificar-la-cobertura-de-auditoria-de-backup-e-ingest.md) | Cobertura y volumen de la auditoría de Backup e Ingest | S | 0090, 0121, 0122, 0123, 0127 |
| [0129](04-ingesta-backup/0129-probar-las-propiedades-de-la-reserva-de-cuota-frente-a-commits-caducidad-y-gc.md) | Propiedades de la reserva de cuota frente a commits, caducidad y GC | M | 0064, 0102 |
| [0130](04-ingesta-backup/0130-probar-los-intercalados-del-plan.md) | Intercalados de concurrencia del plan (C3, C4, C5, C16, N7) | M | 0114 |
| [0131](04-ingesta-backup/0131-probar-el-flujo-completo-de-backup-incremental-por-http.md) | Flujo completo de backup incremental por HTTP con un agente simulado | M | 0121, 0126 |
| [0132](04-ingesta-backup/0132-revisar-los-limites-de-tus-y-staging-con-el-resultado-de-s3.md) | Revisión de los límites de tus y staging con S3 (local, tras 0006) | S | 0006, 0126 |
| [0133](04-ingesta-backup/0133-probar-la-seguridad-y-los-limites-de-abuso-del-protocolo.md) | Seguridad y límites de abuso del protocolo (escapar del `DeviceRoot`, identificadores ajenos, staging, límites; Q76, Q82) | M | 0117, 0123, 0126 |
| [0134](04-ingesta-backup/0134-probar-los-intercalados-de-las-subidas-y-la-finalizacion.md) | Intercalados de concurrencia de las subidas y la finalización (C6–C9, C13, C14, I1, N13) | M | 0118, 0120, 0122, 0123, 0124 |

## E5 PWA (`05-pwa/`)

Especificación: [docs/modules/pwa.md](../docs/modules/pwa.md) (frontal), [docs/modules/settings.md](../docs/modules/settings.md) (ajustes de negocio) y las secciones «Ampliaciones de E5» de [storage.md §12](../docs/modules/storage.md#12-ampliaciones-de-e5), [ingest.md §12](../docs/modules/ingest.md#12-subida-interactiva-desde-la-pwa-e5), [backup.md §14](../docs/modules/backup.md#14-ampliaciones-de-e5), [identity.md §12](../docs/modules/identity.md#12-ampliaciones-de-e5) y [authorization.md §14](../docs/modules/authorization.md#14-ampliaciones-de-e5). ADRs nuevos: [0027](../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md), [0028](../docs/adr/0028-subida-interactiva-desde-la-pwa-por-tus.md) y [0029](../docs/adr/0029-ajustes-de-negocio-en-base-de-datos.md). Orden sugerido: el de la tabla. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e5.md](../docs/prompts/implementacion-local-e5.md): **A** ajustes (0136–0138), **B** servidor de Storage (0178 primero, después 0139–0145; 0178 se creó en la revisión del PR #12 y no se renumera), **C** subida interactiva, Backup e Identity (0146–0151), **D** base de la PWA y explorador (0152–0162), **E** administración, backup y cuenta en la PWA (0163–0172) y **F** verificación (0173–0177).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0136](05-pwa/0136-modelar-y-persistir-los-ajustes-de-negocio-con-siembra-desde-el-entorno.md) | Settings: modelo, persistencia, siembra desde el entorno y lectura en caliente (Q17, ADR-0029) | M | - |
| [0137](05-pwa/0137-consultar-y-editar-los-ajustes-de-negocio-desde-la-api.md) | API de ajustes: superadmin en `Pwa`, `If-Match`, reglas entre ajustes y auditoría con valor anterior y nuevo | M | 0025, 0136 |
| [0138](05-pwa/0138-leer-desde-settings-los-ajustes-de-negocio-de-los-modulos.md) | Los módulos leen sus ajustes de negocio de Settings (catálogo de Q91; sin la retención de la auditoría, D1) | M | 0019, 0043, 0050, 0106, 0107, 0137 |
| [0139](05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) | Listados filtrados, migas recortadas, cursores opacos y `404` en lecturas sin acceso (Q55, Q90) | M | 0052, 0057, 0061, 0066, 0094 |
| [0140](05-pwa/0140-buscar-nodos-por-nombre-con-indice-trigram.md) | Búsqueda por nombre con índice trigram y límites para la PWA | M | 0138, 0139 |
| [0141](05-pwa/0141-servir-el-contenido-de-usuario-de-forma-segura-con-tickets-de-descarga.md) | Contenido servido de forma segura y tickets de descarga cortos (Q88, D3) | M | 0024, 0057, 0066, 0139 |
| [0142](05-pwa/0142-descargar-carpetas-como-zip-en-streaming-con-limites.md) | ZIP de carpetas en streaming con límites | M | 0138, 0141 |
| [0143](05-pwa/0143-mover-nodos-entre-espacios-con-traspaso-de-cuota.md) | Mover entre Espacios con traspaso de cuota, `delete` en el origen y anti-blanqueo (Q38, Q86, Q87) | M | 0053, 0068, 0077, 0101 |
| [0144](05-pwa/0144-mantener-la-acl-coherente-al-mover-entre-espacios.md) | ACL coherente al mover entre Espacios (`NodeAcl.SpaceId`, limpieza) | S | 0091, 0143 |
| [0145](05-pwa/0145-resolver-conflictos-de-nombre-al-crear-versiones-y-consultar-rutas.md) | Conflictos de nombre al crear Versiones, `write` sobre el `File` existente (D5), `MakeCurrent` para las subidas interactivas (Q89) y consulta de rutas (D2) | M | 0103, 0114, 0116, 0139 |
| [0146](05-pwa/0146-registrar-subidas-interactivas-autorizadas-por-storage.md) | Registro de subidas interactivas autorizadas por Storage (ADR-0028) | M | 0100, 0107, 0138, 0145 |
| [0147](05-pwa/0147-recibir-subidas-interactivas-por-tus-y-finalizarlas.md) | tus y finalización de las subidas interactivas, siempre como Versión actual (Q89, Q93) | M | 0117, 0124, 0126, 0146 |
| [0148](05-pwa/0148-validar-el-formato-de-las-rutas-de-los-origenes-de-un-job.md) | Formato de las rutas de los orígenes por plataforma, rutas UNC rechazadas (Q100) y `404` en `targetFolderId` | S | 0109, 0139 |
| [0149](05-pwa/0149-consultar-las-ejecuciones-activas-con-reserva-de-cuota.md) | Ejecuciones activas que retienen cuota (Q84) | S | 0102, 0127 |
| [0150](05-pwa/0150-exponer-los-datos-del-panel-de-salud.md) | Datos del panel de salud: almacén, staging, mantenimiento y backups (Q92) | M | 0060, 0124, 0125, 0127 |
| [0151](05-pwa/0151-avisar-de-un-restablecimiento-de-contrasena-hecho-por-un-admin.md) | Aviso de restablecimiento por un admin y actividad de seguridad (Q62) | S | 0027, 0040 |
| [0152](05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md) | PWA: base de la interfaz (Tailwind, CDK, i18n, axe, *service worker*, CSP) | M | 0035 |
| [0153](05-pwa/0153-crear-la-navegacion-por-rol-y-el-aviso-sin-conexion.md) | PWA: navegación por rol y aviso sin conexión | S | 0152 |
| [0154](05-pwa/0154-explorar-espacios-y-carpetas-con-migas-recortadas.md) | PWA: explorador, migas recortadas, miniaturas y «Compartido conmigo» | M | 0066, 0087, 0139, 0153 |
| [0155](05-pwa/0155-crear-renombrar-mover-y-enviar-a-la-papelera-desde-el-explorador.md) | PWA: crear, renombrar, mover (también entre Espacios) y papelera | M | 0143, 0154 |
| [0156](05-pwa/0156-buscar-por-nombre-desde-el-explorador.md) | PWA: búsqueda por nombre | S | 0140, 0154 |
| [0157](05-pwa/0157-previsualizar-y-descargar-ficheros-y-carpetas-de-forma-segura.md) | PWA: vista previa y descargas seguras, ZIP | M | 0141, 0142, 0154 |
| [0158](05-pwa/0158-subir-ficheros-con-un-cliente-tus-y-una-cola-de-subidas.md) | PWA: cliente tus con `tus-js-client` (ADR-0030) y cola de subidas (Q85) | M | 0147, 0154 |
| [0159](05-pwa/0159-arrastrar-ficheros-y-carpetas-y-resolver-conflictos-de-nombre.md) | PWA: arrastrar ficheros y carpetas y conflictos de nombre | M | 0145, 0158 |
| [0160](05-pwa/0160-consultar-restaurar-y-borrar-versiones-desde-la-pwa.md) | PWA: Versiones | S | 0058, 0157 |
| [0161](05-pwa/0161-gestionar-la-papelera-desde-la-pwa.md) | PWA: papelera | S | 0062, 0154 |
| [0162](05-pwa/0162-compartir-y-explicar-permisos-desde-la-pwa.md) | PWA: compartir y explicación de permisos | M | 0084, 0085, 0086, 0087, 0154 |
| [0163](05-pwa/0163-administrar-espacios-desde-la-pwa.md) | PWA: administración de Espacios y reasignación | M | 0036, 0068, 0069, 0081, 0082, 0153 |
| [0164](05-pwa/0164-configurar-el-versionado-y-la-papelera-desde-la-pwa.md) | PWA: versionado y papelera por Espacio y por carpeta | S | 0059, 0154, 0163 |
| [0165](05-pwa/0165-gestionar-cuotas-y-ejecuciones-que-retienen-cuota.md) | PWA: cuotas y Ejecuciones que retienen cuota (Q84) | M | 0056, 0080, 0149, 0163 |
| [0166](05-pwa/0166-consultar-la-auditoria-desde-la-pwa.md) | PWA: visor de auditoría | S | 0036, 0090, 0153 |
| [0167](05-pwa/0167-editar-los-ajustes-de-negocio-desde-la-pwa.md) | PWA: ajustes de negocio con su origen | S | 0138, 0153 |
| [0168](05-pwa/0168-mostrar-el-panel-de-salud.md) | PWA: panel de salud | S | 0150, 0153 |
| [0169](05-pwa/0169-gestionar-los-jobs-de-un-dispositivo-desde-la-pwa.md) | PWA: Jobs de un Dispositivo con orígenes escritos a mano (sin rutas UNC, Q100) | M | 0037, 0127, 0148, 0155 |
| [0170](05-pwa/0170-consultar-ejecuciones-e-informes-desde-la-pwa.md) | PWA: Ejecuciones, informes y cancelación | S | 0127, 0169 |
| [0171](05-pwa/0171-confirmar-o-rechazar-borrados-masivos-desde-la-pwa.md) | PWA: confirmación de borrados masivos | S | 0121, 0170 |
| [0172](05-pwa/0172-mostrar-el-aviso-de-restablecimiento-y-la-actividad-de-seguridad.md) | PWA: aviso de restablecimiento y actividad de seguridad (Q62) | S | 0151, 0152 |
| [0173](05-pwa/0173-probar-los-intercalados-del-movimiento-entre-espacios.md) | Intercalados del movimiento entre Espacios | M | 0144, 0147 |
| [0174](05-pwa/0174-probar-los-intercalados-de-la-subida-interactiva.md) | Intercalados de la subida interactiva (I9–I16) y propiedad de cuota | M | 0129, 0134, 0143, 0147 |
| [0175](05-pwa/0175-probar-la-seguridad-del-contenido-servido-y-de-la-pwa.md) | Seguridad del contenido servido y de la PWA (XSS, cabeceras, tickets, fugas) | M | 0142, 0156, 0157, 0159, 0160, 0161, 0162, 0165, 0166, 0168, 0169 |
| [0176](05-pwa/0176-medir-el-rendimiento-de-listados-filtrados-busqueda-y-zip.md) | Rendimiento de listados filtrados, migas, búsqueda y ZIP | S | 0094, 0140, 0142 |
| [0177](05-pwa/0177-verificar-la-cobertura-de-auditoria-de-e5.md) | Cobertura de auditoría de E5 | S | 0090, 0137, 0142, 0144, 0147, 0151 |
| [0178](05-pwa/0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md) | `SpaceId` tras bloquear y revalidación del bloqueo de árbol (revisión del PR #12, B5). **Se implementa en la fase B, antes que 0143** | M | 0053, 0061, 0062, 0068, 0101 |

**«Pantallas (E5)» pendientes de E2–E4 y dónde se cubren**: 0050 y 0068 → 0163; 0056 → 0165; 0057 y 0058 → 0157 y 0160; 0059 → 0164; 0061 y 0062 → 0155 y 0161; 0066 → 0154 y 0157; 0084 y 0085 → 0162; 0086 → 0162; 0087 → 0154 y 0162; 0090 → 0166; 0109 → 0169; 0121 → 0171; 0127 → 0170 y 0168. Los issues de pantallas de E1 y E3 (0035–0038, 0095) siguen en sus épicas y solo cambian la tecnología de UI ([ADR-0027](../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)).

## E6 Agente PC (`06-agente-pc/`)

Especificación: [docs/modules/agente-pc.md](../docs/modules/agente-pc.md) (agente), [docs/modules/cliente-dotnet.md](../docs/modules/cliente-dotnet.md) (`DeviceCloud.Client`), [protocolo-backup.md §8](../docs/modules/protocolo-backup.md#8-ampliaciones-de-e6) y las secciones «Ampliaciones de E6» de [backup.md §15](../docs/modules/backup.md#15-ampliaciones-de-e6), [identity.md §13](../docs/modules/identity.md#13-ampliaciones-de-e6), [storage.md §13](../docs/modules/storage.md#13-ampliaciones-de-e6), [authorization.md §15](../docs/modules/authorization.md#15-ampliaciones-de-e6) (el algoritmo no cambia, pero las rutas REST de Nodos y ACL se cierran a las Sesiones `Device`, U1, y §15.1 fija el error por tipo de Sesión, D2) y [pwa.md §14](../docs/modules/pwa.md#14-ampliaciones-de-e6). ADRs nuevos: [0031](../docs/adr/0031-agente-pc-como-proceso-del-usuario.md) (agente como proceso del usuario; sustituye a ADR-0011) y [0032](../docs/adr/0032-restauracion-desde-el-agente-limitada-a-sus-deviceroot.md) (restauración limitada a los `DeviceRoot`). Orden sugerido: el de la tabla. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e6.md](../docs/prompts/implementacion-local-e6.md): **A** servidor (0179–0185 y 0217), **B** base del agente y `DeviceCloud.Client` (0186–0192), **C** adaptadores de plataforma (0193–0195), **D** motor de backup y proceso en segundo plano (0196–0202), **E** CLI, restauración, avisos de versión, condiciones y papelera de Linux y log a ficheros (0203–0206, 0218 y 0219), **F** instaladores, release, PWA y `unlink` (0207–0211 y 0220) y **G** verificación (0212–0216). Los issues 0217–0220 salen de la revisión del PR #14 (decisión del usuario U1 y división de 0193, 0201 y 0203, N13); llevan los números siguientes libres, sin renumerar, y se implementan en la fase indicada.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0179](06-agente-pc/0179-guardar-el-limite-de-ancho-de-banda-de-subida-de-cada-dispositivo.md) | Límite de ancho de banda de subida por Dispositivo y entrega al agente | S | 0106, 0110, 0127 |
| [0180](06-agente-pc/0180-registrar-la-version-del-agente-en-el-estado-del-dispositivo.md) | Versión del agente (cabecera `DeviceCloud-Agent`) y `426` anotado en el estado del Dispositivo | S | 0108, 0110, 0127, 0150 |
| [0181](06-agente-pc/0181-publicar-el-catalogo-de-versiones-y-los-paquetes-del-agente.md) | Catálogo de versiones y descarga de paquetes del agente; `updateAvailable` (Q97, Q99) | M | 0108, 0180 |
| [0182](06-agente-pc/0182-desvincular-el-dispositivo-desde-el-agente.md) | Desvincular desde el agente: `relink_required` o revocado (Q101) | S | 0029, 0108, 0135 |
| [0183](06-agente-pc/0183-exponer-las-lecturas-de-storage-para-la-restauracion-desde-el-agente.md) | Lecturas de Storage para la restauración (`IStorageRestoreReads`; Q103) | M | 0057, 0058, 0139 |
| [0184](06-agente-pc/0184-listar-los-deviceroot-su-contenido-y-sus-versiones-para-restaurar.md) | Restauración: `DeviceRoot`, listado y Versiones con comprobación explícita del `DeviceRoot` (ADR-0032) | M | 0108, 0110, 0183 |
| [0185](06-agente-pc/0185-descargar-el-contenido-de-una-version-para-restaurar.md) | Restauración: contenido con `Range`, límites y auditoría agregada | M | 0126, 0184 |
| [0186](06-agente-pc/0186-crear-la-estructura-de-proyectos-del-agente-y-sus-reglas-de-arquitectura.md) | Proyectos del agente sin servicio de Windows y reglas de arquitectura | S | 0108 |
| [0187](06-agente-pc/0187-crear-el-canal-http-del-cliente-dotnet.md) | `DeviceCloud.Client`: canal HTTP, Problem Details, `Retry-After` y presupuesto | M | 0186 |
| [0188](06-agente-pc/0188-gestionar-la-credencial-del-dispositivo-en-el-cliente.md) | `DeviceCloud.Client`: vinculación y refresco con gracia y persistencia antes de usar | M | 0028, 0034, 0182, 0187 |
| [0189](06-agente-pc/0189-implementar-el-cliente-del-protocolo-de-backup-y-restauracion.md) | `DeviceCloud.Client`: protocolo de backup, restauración y catálogo | M | 0119, 0179, 0181, 0185, 0187 |
| [0190](06-agente-pc/0190-implementar-el-cliente-tus-del-cliente-dotnet.md) | `DeviceCloud.Client`: cliente tus propio (Q95) | M | 0115, 0117, 0187 |
| [0191](06-agente-pc/0191-definir-los-puertos-de-plataforma-del-agente-con-sus-suites-de-contrato.md) | Puertos de plataforma con suites de contrato y fakes | M | 0186 |
| [0192](06-agente-pc/0192-guardar-el-estado-local-del-agente-en-sqlite-con-recuperacion.md) | Estado local en SQLite con `quick_check` y reconstrucción sin borrados | M | 0186 |
| [0193](06-agente-pc/0193-implementar-los-adaptadores-de-plataforma-de-linux.md) | Linux: sistema de ficheros (UUID del volumen, manejadores de carpeta), observador, credencial 0600 y entorno del proceso (dividido en la revisión del PR #14: arranque en 0208, condiciones y papelera en 0218) | M | 0191 |
| [0194](06-agente-pc/0194-implementar-el-sistema-de-ficheros-de-windows.md) | Sistema de ficheros de Windows (rutas largas, *junctions*, marcadores de la nube, bloqueos) | M | 0191 |
| [0195](06-agente-pc/0195-implementar-secretos-energia-red-y-proceso-en-windows.md) | Windows: DPAPI, energía, red medida, tarea programada (Q96), prioridad y papelera | M | 0191 |
| [0196](06-agente-pc/0196-escanear-los-origenes-con-filtros-prefiltro-y-hash.md) | Escaneo, filtros (`FileSystemGlobbing` con envoltorio, Q94), prefiltro y SHA-256 en streaming | M | 0191, 0192 |
| [0197](06-agente-pc/0197-detectar-borrados-con-salvaguardas-de-los-origenes.md) | Borrados con salvaguardas de origen no montado, cambiado o vacío (Q100) | M | 0196 |
| [0198](06-agente-pc/0198-enviar-el-plan-de-la-ejecucion-y-cerrarlo.md) | Plan por lotes idempotentes y cierre | M | 0188, 0189, 0197 |
| [0199](06-agente-pc/0199-subir-los-ficheros-y-completar-la-ejecucion.md) | Subidas, límite de ancho de banda, pausa por condiciones, `replan` y `complete` | M | 0145, 0190, 0198 |
| [0200](06-agente-pc/0200-aplicar-la-pauta-y-las-condiciones-de-los-jobs.md) | Pauta, condiciones y reloj | M | 0189, 0191, 0192 |
| [0201](06-agente-pc/0201-ejecutar-el-agente-en-segundo-plano-como-instancia-unica.md) | Proceso en segundo plano: instancia única, baja prioridad, cola de órdenes y logs | M | 0188, 0192, 0193, 0194, 0195, 0199, 0200 |
| [0202](06-agente-pc/0202-acelerar-el-escaneo-con-filesystemwatcher.md) | `FileSystemWatcher` como acelerador | S | 0201 |
| [0203](06-agente-pc/0203-crear-las-ordenes-link-status-unlink-y-run-now-del-cli.md) | CLI: base con `System.CommandLine` (Q94), `link` (código por la entrada estándar), `status`, `run-now`, `startup` y `version` (`unlink` pasa a 0220) | M | 0201 |
| [0204](06-agente-pc/0204-restaurar-ficheros-de-forma-segura-en-el-equipo.md) | Restauración segura en el equipo (Q102) | M | 0189, 0191, 0192, 0193 |
| [0205](06-agente-pc/0205-crear-la-orden-restore-del-cli.md) | CLI: `restore` | M | 0203, 0204 |
| [0206](06-agente-pc/0206-avisar-de-versiones-nuevas-y-de-protocolo-no-admitido.md) | Aviso de versión nueva y de `426`, sin autoactualización | S | 0181, 0201 |
| [0207](06-agente-pc/0207-crear-el-instalador-msi-por-usuario-para-windows.md) | MSI por usuario sin administrador (WiX, Q94) | M | 0195, 0203 |
| [0208](06-agente-pc/0208-crear-los-paquetes-deb-y-tar-gz-para-linux.md) | `.deb` y `tar.gz` con unidad `systemd --user` | M | 0193, 0203 |
| [0209](06-agente-pc/0209-publicar-los-paquetes-del-agente-en-la-release-y-en-la-imagen-del-servidor.md) | Paquetes en la release y en la imagen del servidor (Q98, Q99) | M | 0013, 0181, 0207, 0208 |
| [0210](06-agente-pc/0210-mostrar-la-version-del-agente-y-la-pagina-de-instalacion-en-la-pwa.md) | PWA: versión del agente e instalación | M | 0037, 0169, 0181 |
| [0211](06-agente-pc/0211-configurar-el-limite-de-subida-de-un-dispositivo-desde-la-pwa.md) | PWA: límite de subida del Dispositivo | S | 0169, 0179 |
| [0212](06-agente-pc/0212-probar-el-agente-de-extremo-a-extremo-en-linux.md) | E2E del agente en Linux contra el servidor en contenedor | M | 0012, 0202, 0205, 0206 |
| [0213](06-agente-pc/0213-probar-lo-especifico-de-windows-en-un-runner-de-windows.md) | Pruebas en el runner de Windows con un servidor falso | M | 0194, 0195, 0207 |
| [0214](06-agente-pc/0214-probar-la-recuperacion-del-agente-tras-fallos.md) | Recuperación tras cortes, caídas, dos instancias y reloj | M | 0199, 0201, 0203 |
| [0215](06-agente-pc/0215-probar-la-seguridad-del-agente.md) | Seguridad del agente (restauración hostil, credenciales, paquetes, DoS) | M | 0205, 0209, 0212 |
| [0216](06-agente-pc/0216-verificar-la-cobertura-de-auditoria-de-e6.md) | Cobertura de auditoría de E6 | S | 0090, 0179, 0181, 0182, 0185 |
| [0217](06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md) | API REST de Nodos y Storage cerrada a las Sesiones `Device` (decisión del usuario U1; fase A) | M | 0086, 0108, 0139, 0185 |
| [0218](06-agente-pc/0218-implementar-en-linux-las-condiciones-de-energia-y-red-y-la-papelera.md) | Linux: condiciones de energía y red y papelera (sale de 0193; fase E) | S | 0193, 0200, 0204 |
| [0219](06-agente-pc/0219-escribir-el-log-del-agente-en-ficheros-con-redaccion-de-secretos.md) | Log a ficheros rotados con redacción de secretos (sale de 0201; fase E) | S | 0201 |
| [0220](06-agente-pc/0220-crear-la-orden-unlink-del-cli-y-el-borrado-de-datos-de-los-instaladores.md) | CLI: `unlink` y borrado de datos de los instaladores (sale de 0203; fase F) | S | 0182, 0188, 0203, 0207, 0208 |

## E7 App Android (`07-app-android/`)

Especificación: [docs/modules/app-android.md](../docs/modules/app-android.md) (app, plugin `devicecloud-backup` y motor), [protocolo-backup.md §9](../docs/modules/protocolo-backup.md#9-ampliaciones-de-e7) y las secciones «Ampliaciones de E7» de [identity.md §14](../docs/modules/identity.md#14-ampliaciones-de-e7), [backup.md §16](../docs/modules/backup.md#16-ampliaciones-de-e7) y [pwa.md §15](../docs/modules/pwa.md#15-ampliaciones-de-e7); Authorization, Storage, Ingest y Settings no cambian. ADRs nuevos: [0033](../docs/adr/0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) (PWA empaquetada y credencial del Dispositivo en el plugin; complementa a ADR-0010, que pasa a `Aceptado`) y [0034](../docs/adr/0034-inicio-de-sesion-de-la-app-android-en-un-webview-aislado-sin-puente.md) (inicio de sesión en un WebView aislado y sin puente; sustituye a ADR-0033 en ese punto, decisión del usuario U1 de la revisión del PR #16). Orden sugerido: el de la tabla, salvo **0258 antes que 0257** (excepción de orden: 0258 se creó en la revisión con un número mayor). Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e7.md](../docs/prompts/implementacion-local-e7.md): **A** servidor (0221–0223), **B** base del proyecto Android y del motor, con la concesión única (0224–0232), **C** adaptadores de plataforma (0233–0236), **D** motor, pauta y mecánica del segundo plano (0237–0243), **E** concha, puente y pantallas (0244–0250), **F** actualización y publicación del APK (0251–0253), **G** verificación en el emulador (0254–0256) y **H** ajuste con S3 y móvil real (0258 y después 0257), la única que **espera a la medición S3** (0006); 0257 la ejecuta el usuario en su móvil.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0221](07-app-android/0221-admitir-la-app-android-en-la-version-del-agente-el-catalogo-y-las-incidencias.md) | La app Android en la versión del agente, el APK en el catálogo y `client_source_access_lost` | M | 0180, 0181 |
| [0222](07-app-android/0222-registrar-el-cliente-oauth-de-la-app-android.md) | Cliente OAuth `devicecloud-android` con la redirección capturada en la app (ADR-0034) y cuenta dueña al vincular | S | 0022, 0024, 0028 |
| [0223](07-app-android/0223-admitir-cors-para-el-origen-de-la-app-android.md) | CORS solo para el origen de la app, con `Authorization` o ticket de contenido (Q106) | S | 0022, 0115, 0141, 0147 |
| [0224](07-app-android/0224-crear-el-proyecto-android-con-capacitor-y-sus-reglas-de-dependencia.md) | Proyecto Android con Capacitor 8, módulos Gradle, lista de dependencias (Q105) y reglas | M | 0152 |
| [0225](07-app-android/0225-definir-los-dtos-del-protocolo-en-kotlin-con-muestras-compartidas.md) | DTOs del protocolo en Kotlin con muestras JSON generadas desde `DeviceCloud.Contracts` | M | 0108, 0179, 0181, 0221, 0224 |
| [0226](07-app-android/0226-crear-el-canal-http-del-motor.md) | Canal HTTP del motor: cabeceras, Problem Details, `Retry-After`, presupuesto y redacción | M | 0225 |
| [0227](07-app-android/0227-definir-los-puertos-de-plataforma-del-motor-con-sus-suites-de-contrato.md) | Puertos de plataforma con suites de contrato y dobles | M | 0224 |
| [0228](07-app-android/0228-guardar-la-credencial-del-dispositivo-cifrada-con-el-android-keystore.md) | Credencial cifrada con el Android Keystore, escritura atómica | M | 0227 |
| [0229](07-app-android/0229-vincular-refrescar-y-desvincular-el-dispositivo-desde-el-motor.md) | Vincular (con confirmación de la cuenta dueña), refrescar con gracia (persistir antes de usar) y desvincular | M | 0028, 0034, 0182, 0222, 0226, 0228 |
| [0230](07-app-android/0230-implementar-el-cliente-del-protocolo-de-backup-y-del-catalogo-en-kotlin.md) | Cliente del protocolo de backup y del catálogo en Kotlin | M | 0110, 0119, 0226 |
| [0231](07-app-android/0231-implementar-el-cliente-tus-del-motor.md) | Cliente tus propio sobre OkHttp con reanudación y límite de subida | M | 0115, 0117, 0226 |
| [0232](07-app-android/0232-guardar-el-estado-local-del-motor-en-sqlite-con-recuperacion.md) | Estado local en SQLite con `quick_check`, reconstrucción sin borrados y concesión de una sola Ejecución (`RunGate`, B4) | M | 0227 |
| [0233](07-app-android/0233-leer-origenes-saf-con-permisos-persistentes.md) | Orígenes SAF (árboles y documentos sueltos, U3) con permisos persistentes, solo proveedores locales, regla B2 | M | 0227 |
| [0234](07-app-android/0234-leer-camara-y-galeria-con-mediastore.md) | «Cámara y galería» con MediaStore: volúmenes, versión, acceso parcial y API 29 | M | 0227 |
| [0235](07-app-android/0235-leer-rutas-directas-con-el-acceso-a-todos-los-archivos.md) | Rutas directas (carpetas y ficheros sueltos, U3) con el acceso a todos los archivos o el modo heredado de la API 29 | M | 0227 |
| [0236](07-app-android/0236-implementar-condiciones-de-red-y-energia-notificaciones-y-entorno.md) | Condiciones de red y energía, exención de batería, canales de notificación y entorno | M | 0227 |
| [0237](07-app-android/0237-escanear-los-origenes-con-filtros-prefiltro-y-hash.md) | Escaneo, filtros propios, prefiltro y SHA-256 en streaming | M | 0227, 0232 |
| [0238](07-app-android/0238-detectar-borrados-con-las-salvaguardas-de-android.md) | Borrados con salvaguardas: SAF revocado, extraíble desmontado, MediaStore que reindexa | M | 0233, 0234, 0235, 0237 |
| [0239](07-app-android/0239-enviar-el-plan-cerrarlo-y-reconciliar-el-indice.md) | Plan por lotes, cierre, continuaciones y reconciliación semanal (U4) | M | 0229, 0230, 0238 |
| [0240](07-app-android/0240-subir-los-ficheros-y-completar-la-ejecucion.md) | Subidas, límite de subida, pausa por condiciones, `replan` y `complete` | M | 0145, 0231, 0239 |
| [0241](07-app-android/0241-aplicar-la-pauta-con-workmanager-y-las-condiciones-de-los-jobs.md) | Pauta con un tick de WorkManager y las condiciones de los Jobs | M | 0230, 0232, 0236 |
| [0242](07-app-android/0242-ejecutar-las-copias-en-segundo-plano-por-tramos-con-servicio-en-primer-plano-y-uidt.md) | Mecánica del segundo plano por tramos, `dataSync`, UIDT y `onTimeout`, con cifras provisionales (no espera a S3, B4) | M | 0236, 0240, 0241 |
| [0243](07-app-android/0243-impedir-dos-ejecuciones-a-la-vez-y-reanudar-tras-la-muerte-del-proceso.md) | Trabajos coordinados con la concesión única y reanudación tras la muerte del proceso | M | 0232, 0242 |
| [0244](07-app-android/0244-empaquetar-la-pwa-en-el-apk-con-csp-y-puente-limitado.md) | PWA empaquetada, CSP del servidor vinculado, puente y marco principal limitados, sin `iframe`, copias de seguridad excluidas (Q106, Q107) | M | 0153, 0223, 0224 |
| [0245](07-app-android/0245-iniciar-sesion-desde-la-app-en-un-webview-aislado.md) | Inicio de sesión en una Activity propia con un WebView aislado y sin puente (U1, ADR-0034) | M | 0035, 0222, 0244 |
| [0246](07-app-android/0246-exponer-el-motor-a-la-pwa-con-el-puente-y-confirmaciones-nativas.md) | Puente del plugin sin secretos y con confirmaciones nativas | M | 0229, 0241, 0242, 0244 |
| [0247](07-app-android/0247-vincular-revincular-y-desvincular-este-movil-desde-la-app.md) | Vinculación automática, revinculación y `unlink` desde la app | M | 0037, 0135, 0182, 0245, 0246 |
| [0248](07-app-android/0248-elegir-los-origenes-del-movil-desde-el-formulario-de-jobs.md) | Selector de orígenes del móvil (carpeta, fichero, Cámara y galería con `keep` propuesto, ruta) y permisos | M | 0148, 0169, 0233, 0234, 0235, 0246 |
| [0249](07-app-android/0249-mostrar-el-estado-de-las-copias-del-movil-y-ofrecer-la-exencion-de-bateria.md) | «Este móvil»: estado de las copias y exención de batería opcional | M | 0236, 0241, 0242, 0246 |
| [0250](07-app-android/0250-avisar-con-notificaciones-locales-de-fallos-borrados-masivos-y-revinculacion.md) | Notificaciones locales de fallos, borrados masivos y revinculación | M | 0170, 0171, 0236, 0241, 0246 |
| [0251](07-app-android/0251-comprobar-descargar-y-verificar-el-apk-antes-de-instalarlo.md) | Actualización del APK con comprobación del certificado antes del instalador | M | 0221, 0230, 0246 |
| [0252](07-app-android/0252-construir-firmar-y-publicar-el-apk-en-la-release-y-en-la-imagen.md) | APK firmado con la clave de Android y con minisign en la release y en la imagen | M | 0209, 0221, 0244 |
| [0253](07-app-android/0253-mostrar-el-apk-y-los-dispositivos-android-en-la-pwa.md) | PWA: tarjeta del APK, Dispositivos Android y `client_source_access_lost` | S | 0170, 0210, 0221, 0246 |
| [0254](07-app-android/0254-probar-la-app-de-extremo-a-extremo-en-un-emulador.md) | E2E en un emulador en la CI contra el servidor en contenedor | M | 0012, 0242, 0247, 0248, 0250, 0251, 0252 |
| [0255](07-app-android/0255-probar-la-recuperacion-de-la-app-tras-fallos-y-doze.md) | Recuperación tras la muerte del proceso, WorkManager y Doze | M | 0243, 0254 |
| [0256](07-app-android/0256-probar-la-seguridad-de-la-app-android.md) | Seguridad: puente, copias de seguridad, credencial, APK, perfiles y DoS | M | 0217, 0251, 0252, 0254 |
| [0257](07-app-android/0257-medir-en-el-movil-real-y-ajustar-las-propuestas-locales.md) | Lista de comprobación de S3 en el móvil real y ajuste de cifras (**local, usuario**; después de 0258) | S | 0006, 0255 |
| [0258](07-app-android/0258-ajustar-la-estrategia-y-las-cifras-del-segundo-plano-con-s3.md) | Ajuste de la estrategia y las cifras del segundo plano con la medición S3 (**espera a S3**; sale de dividir 0242 en la revisión del PR #16, B4; va antes que 0257) | S | 0006, 0242 |

## E8 MCP (`08-mcp/`)

Especificación: [docs/modules/mcp.md](../docs/modules/mcp.md) (adaptador MCP, catálogo de tools, MRTR, OAuth para MCP, límites, auditoría y seguridad), [docs/modules/approvals.md](../docs/modules/approvals.md) (módulo Approvals) y las secciones «Ampliaciones de E8» de [identity.md §15](../docs/modules/identity.md#15-ampliaciones-de-e8), [authorization.md §16](../docs/modules/authorization.md#16-ampliaciones-de-e8), [storage.md §14](../docs/modules/storage.md#14-ampliaciones-de-e8), [backup.md §17](../docs/modules/backup.md#17-ampliaciones-de-e8), [settings.md §13](../docs/modules/settings.md#13-ampliaciones-de-e8) y [pwa.md §16](../docs/modules/pwa.md#16-ampliaciones-de-e8); Ingest no cambia. [ADR-0009](../docs/adr/0009-servidor-mcp.md) pasa a `Aceptado` y lo complementan los ADRs nuevos [0035](../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md) (concesión de alcance por cliente OAuth y audiencia del recurso MCP, Q25) y [0036](../docs/adr/0036-aprobaciones-ejecutadas-con-el-principal-del-dueno-en-su-sesion-pwa.md) (aprobaciones ejecutadas con el principal del dueño en su Sesión `Pwa`, Q26). Lo que depende de **S2** (registro de clientes, MRTR real, versión del SDK, Tasks) es provisional y «a revisar con S2»: 0264, 0283 y 0299 dependen directamente de los spikes 0003 o 0004, 0259 y 0261 a través de 0032, y el resto de E8, salvo 0269, 0270, 0303 y 0311, de forma transitiva. [Q108](../docs/research/05-preguntas-resueltas.md#q108) ya está resuelta (`MetadataExtractor`), así que 0279 no espera a nada más que a sus dependencias. Las resoluciones de Q108–Q118 del 2026-11-11 (PR #19) añaden [ADR-0037](../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) (reautenticación para aprobar operaciones sensibles, Q117) y los issues **0303–0311** (0310 y 0311 salen de dividir 0308 y 0303 en la revisión independiente del PR #19): **0308** (clientes confidenciales, Q118) va en la fase A; **0305** (rechazo del superadmin, Q113) en la C tras 0274; **0303**, **0311**, **0304** (reautenticación, Q117) y **0307** (aprobaciones como tareas, Q114, **a revisar con S2**) en la G tras 0291; y **0306**, **0309** y **0310** (PWA y rotación) en la H. 0299 se ejecuta después de todos ellos (excepción de orden). Orden sugerido: el de la tabla, salvo los issues creados en la revisión independiente del PR #18 (decisiones del usuario U1–U6 del 2026-11-11 y hallazgos N1–N18), que tienen número mayor: **0300** (sale de dividir 0272: revalidar y ejecutar) va **justo después de 0272 y antes que 0273**, y lo necesitan 0284–0299 aunque no lo declaren (**excepción de orden documentada**, como 0178 en E5); **0302** (`move_node`) va en la fase F tras 0284; **0301** (Tokens de IA en la PWA) va en la fase H. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e8.md](../docs/prompts/implementacion-local-e8.md): **A** concesión y OAuth para MCP (0259–0263 y 0308), **B** adaptador MCP base (0264–0268), **C** Approvals (0269–0272, 0300, 0273–0274 y 0305), **D** tools de consulta (0275–0280), **E** operación directa (0281–0282), **F** confirmación y escritura (0283–0286 y 0302), **G** solo con aprobación, reautenticación y tareas (0287–0291, 0303, 0311, 0304 y 0307), **H** PWA (0292–0294, 0301, 0306, 0309 y 0310), **I** verificación (0295–0298) y **J** clientes reales (0299, **local, usuario**).

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0259](08-mcp/0259-modelar-la-concesion-de-cliente-y-cargar-su-alcance-en-la-sesion.md) | Concesión de cliente (Q25) y su alcance en cada Sesión `OAuthClient`; principal de una credencial de IA | M | 0024, 0030, 0032 |
| [0260](08-mcp/0260-pedir-el-alcance-en-el-consentimiento-de-los-clientes-de-terceros.md) | Consentimiento con selección de carpetas y acciones (también con `dc.api`, Q115) | M | 0088, 0259 |
| [0261](08-mcp/0261-anadir-el-scope-dc-mcp-con-indicadores-de-recurso-y-audiencia.md) | Scope `dc.mcp`, indicadores de recurso (RFC 8707) y audiencia del recurso MCP | M | 0022, 0032, 0259 |
| [0262](08-mcp/0262-aplicar-el-alcance-de-la-concesion-en-authorization.md) | Filtro de alcance de la concesión en Authorization (`OutOfClientGrant`) | S | 0078, 0092, 0259 |
| [0263](08-mcp/0263-gestionar-las-conexiones-de-ia-del-usuario.md) | API de conexiones de IA del usuario | M | 0260 |
| [0264](08-mcp/0264-crear-el-adaptador-mcp-sin-estado-con-su-catalogo-y-su-interruptor.md) | Adaptador MCP sin estado, catálogo anotado, `Mcp:Enabled` y reglas de arquitectura (**a revisar con S2**) | M | 0003, 0138 |
| [0265](08-mcp/0265-autenticar-las-llamadas-a-mcp-con-audiencia-y-metadatos-de-recurso.md) | Autenticación en `/mcp` (Tokens `dc_ai_` y audiencia MCP) y metadatos de recurso protegido | M | 0030, 0261, 0262, 0264 |
| [0266](08-mcp/0266-limitar-peticiones-concurrencia-y-coste-en-mcp.md) | Límites de peticiones, concurrencia y coste por Token o conexión | M | 0265 |
| [0267](08-mcp/0267-auditar-toda-llamada-mcp-con-el-contexto-de-auditoria.md) | Auditoría de toda llamada MCP y contexto de auditoría | M | 0089, 0265 |
| [0268](08-mcp/0268-dar-forma-comun-a-las-respuestas-de-las-tools.md) | Respuestas comunes: regla del `404`, nombres saneados y datos no confiables | M | 0139, 0265 |
| [0269](08-mcp/0269-modelar-el-dominio-de-las-solicitudes-de-aprobacion.md) | Dominio de las solicitudes de aprobación: estados, caducidad y huellas | S | - |
| [0270](08-mcp/0270-persistir-las-solicitudes-de-aprobacion.md) | Persistencia de Approvals con transiciones condicionales y deduplicación | M | 0269 |
| [0271](08-mcp/0271-solicitar-aprobaciones-con-operaciones-aprobables.md) | Solicitar aprobaciones: operaciones aprobables, límites y deduplicación | M | 0020, 0030, 0259, 0270 |
| [0272](08-mcp/0272-aprobar-y-rechazar-solicitudes-con-el-principal-del-dueno.md) | Aprobar y rechazar: solo el dueño en Sesión `Pwa`, transición condicional, `If-Match` y vista obsoleta (Q26; la ejecución está en 0300) | M | 0271 |
| [0273](08-mcp/0273-consultar-las-solicitudes-de-aprobacion.md) | Consultar las solicitudes: bandeja, contador y vista del superadmin | M | 0139, 0271 |
| [0274](08-mcp/0274-caducar-cancelar-y-reconciliar-las-solicitudes-de-aprobacion.md) | Caducidad, cancelación por credencial revocada, interrumpidas y purga | S | 0272 |
| [0275](08-mcp/0275-crear-las-tools-de-navegacion-del-arbol.md) | Tools de navegación: `list_roots`, `list_children`, `get_node`, `list_versions`, `storage_usage` | M | 0057, 0266, 0267, 0268 |
| [0276](08-mcp/0276-crear-la-tool-de-busqueda-por-nombre.md) | Tool `search_files` | S | 0140, 0275 |
| [0277](08-mcp/0277-crear-la-tool-read-text.md) | Tool `read_text` (texto por tramos de hasta 1 MiB con `offset` y `length`, Q116; dato no confiable) | M | 0141, 0275 |
| [0278](08-mcp/0278-crear-la-tool-get-metadata-sin-exif.md) | Tool `get_metadata` y puerto de EXIF con adaptador nulo | S | 0141, 0275 |
| [0279](08-mcp/0279-leer-el-exif-sin-ubicacion-en-get-metadata.md) | EXIF sin ubicación salvo petición explícita, con `MetadataExtractor` solo en `Storage.Infrastructure` (Q108) | M | 0099, 0278 |
| [0280](08-mcp/0280-crear-las-tools-de-consulta-de-backup.md) | Tools de consulta de backup para el dueño del Dispositivo | M | 0127, 0275 |
| [0281](08-mcp/0281-crear-las-tools-de-operacion-directa-sobre-el-arbol.md) | Tools `create_folder` y `restore_from_trash` (`move_node` pasa a 0302 y `restore_version` a 0285) | S | 0052, 0061, 0275 |
| [0282](08-mcp/0282-crear-la-tool-run-backup-job.md) | Tool `run_backup_job` («ejecutar ahora») | S | 0110, 0280 |
| [0283](08-mcp/0283-emitir-y-canjear-tokens-de-confirmacion-mrtr.md) | Tokens de confirmación MRTR firmados y de un solo uso (**a revisar con S2**) | M | 0004, 0268, 0270 |
| [0284](08-mcp/0284-confirmar-las-tools-destructivas-en-dos-capas.md) | Destructivas en dos capas: `delete_node`, `delete_version`, `purge_trash` | M | 0062, 0272, 0281, 0283 |
| [0285](08-mcp/0285-crear-la-tool-write-file.md) | Tools `write_file` (10 MiB, cuota, D5, conflictos, nunca en un `DeviceRoot`) y `restore_version`, con dos capas si se pierde historial (U2, U4) | M | 0058, 0145, 0284 |
| [0286](08-mcp/0286-consultar-y-cancelar-aprobaciones-desde-la-ia.md) | Tools `get_approval` y `cancel_approval` | S | 0273, 0274, 0275 |
| [0287](08-mcp/0287-pedir-cambios-de-acl-por-aprobacion.md) | `set_acl` por aprobación | M | 0084, 0272, 0275 |
| [0288](08-mcp/0288-pedir-la-emision-de-tokens-por-aprobacion.md) | `issue_token` por aprobación, sin secreto para la IA | M | 0088, 0272, 0275 |
| [0289](08-mcp/0289-pedir-la-gestion-de-usuarios-por-aprobacion.md) | `manage_user` por aprobación (Q111) | M | 0027, 0033, 0080, 0272, 0275 |
| [0290](08-mcp/0290-pedir-la-gestion-de-jobs-y-la-cancelacion-de-ejecuciones-por-aprobacion.md) | Jobs y cancelación de Ejecuciones por aprobación (Q109) | M | 0109, 0127, 0272, 0280 |
| [0291](08-mcp/0291-preparar-la-aprobacion-de-replica-y-blindar-el-catalogo-de-sensibles.md) | Hueco de `configure_replication` para E10/E11 y catálogo de sensibles blindado | S | 0287, 0288, 0289, 0290 |
| [0292](08-mcp/0292-crear-la-bandeja-de-aprobaciones-en-la-pwa.md) | PWA: bandeja de aprobaciones con contador | M | 0153, 0272, 0273 |
| [0293](08-mcp/0293-pedir-el-alcance-en-la-pantalla-de-consentimiento.md) | PWA: consentimiento con selección de alcance | M | 0038, 0155, 0260 |
| [0294](08-mcp/0294-gestionar-las-conexiones-de-ia-desde-la-pwa.md) | PWA: conexiones de IA | M | 0037, 0263, 0293 |
| [0295](08-mcp/0295-probar-el-contrato-mcp-con-el-cliente-del-sdk.md) | Contrato MCP con el cliente del SDK | M | 0012, 0276, 0277, 0278, 0282, 0285, 0286, 0291 |
| [0296](08-mcp/0296-probar-la-seguridad-de-mcp-y-aprobaciones.md) | Seguridad de MCP y aprobaciones | M | 0266, 0295 |
| [0297](08-mcp/0297-probar-de-extremo-a-extremo-consentimiento-y-bandeja.md) | E2E: consentimiento, bandeja y conexiones | M | 0014, 0292, 0293, 0294, 0295 |
| [0298](08-mcp/0298-cubrir-la-auditoria-de-e8.md) | Cobertura de auditoría de E8 | S | 0090, 0291, 0295 |
| [0299](08-mcp/0299-probar-con-dos-clientes-mcp-reales.md) | Dos clientes MCP reales y revisión de lo provisional de S2 (**local, usuario**) | S | 0004, 0295, 0297 |
| [0300](08-mcp/0300-revalidar-y-ejecutar-las-solicitudes-aprobadas-con-el-principal-del-dueno.md) | Revalidar (con `PrepareAsync` actual) y ejecutar con el principal del dueño, `ShownOnce` y contexto de auditoría (sale de dividir 0272; **justo después de 0272**) | M | 0262, 0267, 0272 |
| [0301](08-mcp/0301-elegir-la-aprobacion-fuera-de-banda-al-emitir-tokens-de-ia-en-la-pwa.md) | PWA: «exigir aprobación fuera de banda» al emitir Tokens de IA (U3) | S | 0037, 0259 |
| [0302](08-mcp/0302-mover-nodos-desde-la-ia-con-confirmacion-si-el-destino-es-mas-compartido.md) | Tool `move_node` con dos capas si el destino es más compartido (U5) | M | 0053, 0094, 0284, 0300 |
| [0303](08-mcp/0303-emitir-y-consumir-pruebas-de-reautenticacion-con-la-contrasena.md) | Pruebas de reautenticación con la contraseña y el bloqueo de E1 (Q117, ADR-0037) | M | 0011, 0023, 0024, 0027 |
| [0304](08-mcp/0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md) | Reautenticación obligatoria al aprobar `set_acl`, `issue_token`, `manage_user` y crear o editar Jobs (Q117, D1) | S | 0272, 0291, 0300, 0303 |
| [0305](08-mcp/0305-permitir-al-superadmin-rechazar-solicitudes-ajenas.md) | El superadmin rechaza solicitudes ajenas como freno de emergencia y el dueño lo ve (Q113) | S | 0272, 0273 |
| [0306](08-mcp/0306-pedir-la-contrasena-y-mostrar-los-rechazos-del-superadmin-en-la-bandeja.md) | PWA: contraseña al aprobar operaciones sensibles y rechazos del superadmin en la bandeja (Q113, Q117) | M | 0292, 0304, 0305 |
| [0307](08-mcp/0307-devolver-las-aprobaciones-como-tareas-mcp.md) | Aprobaciones como tareas para los clientes con la extensión Tasks (Q114, **a revisar con S2**) | M | 0003, 0004, 0284, 0286, 0291 |
| [0308](08-mcp/0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md) | Clientes OAuth confidenciales: secreto mostrado una vez, guardado como hash, PKCE, solo `authorization_code` con consentimiento (Q118) | M | 0011, 0032, 0261 |
| [0309](08-mcp/0309-dar-de-alta-clientes-confidenciales-en-la-pwa.md) | PWA: alta de clientes confidenciales con el secreto una vez (Q118) | S | 0038, 0308 |
| [0310](08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md) | Rotación sin solape del secreto de los confidenciales, con su botón en la PWA (Q118, D3; sale de 0308) | S | 0308, 0309 |
| [0311](08-mcp/0311-purgar-las-pruebas-de-reautenticacion-y-limitar-su-emision.md) | Purga diaria de las pruebas de reautenticación y partición propia de su límite de peticiones (Q117; sale de 0303) | S | 0060, 0303 |

## E9 Notificaciones (`09-notificaciones/`)

Especificación: [docs/modules/notifications.md](../docs/modules/notifications.md) (módulo Notifications: catálogo de tipos, avisos, centro de avisos, canales, cola de entregas, Web Push, webhooks, política de destinos salientes y canal Android) y las secciones «Ampliaciones de E9» de [identity.md §16](../docs/modules/identity.md#16-ampliaciones-de-e9), [storage.md §15](../docs/modules/storage.md#15-ampliaciones-de-e9), [ingest.md §13](../docs/modules/ingest.md#13-ampliaciones-de-e9), [backup.md §18](../docs/modules/backup.md#18-ampliaciones-de-e9), [approvals.md §14](../docs/modules/approvals.md#14-ampliaciones-de-e9), [settings.md §14](../docs/modules/settings.md#14-ampliaciones-de-e9), [pwa.md §17](../docs/modules/pwa.md#17-ampliaciones-de-e9) y [app-android.md §19](../docs/modules/app-android.md#19-ampliaciones-de-e9); Authorization solo anota la ampliación de la lista de rutas de la Sesión `Device` ([authorization.md §15](../docs/modules/authorization.md#15-ampliaciones-de-e6), ADR-0039) y su algoritmo no cambia. [ADR-0020](../docs/adr/0020-notificaciones.md) pasa a `Aceptado`, lo precisa [ADR-0038](../docs/adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md) (sin Telegram ni UnifiedPush, destinos salientes protegidos con lista permitida) y [ADR-0039](../docs/adr/0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md) (`Aceptado` en la revisión del PR #20, U3; resuelve Q120) fija la credencial del *feed* de Android. Preguntas abiertas Q119, Q121–Q125 con la propuesta conservadora aplicada de forma provisional; Q120 y Q126 resueltas por el usuario el 2026-11-14. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e9.md](../docs/prompts/implementacion-local-e9.md): **A** dominio, persistencia y política de destinos (0312–0315), **B** registro de avisos, centro de avisos y reconciliación (0316–0324, 0335, **0346** y **0347**), **C** canales y envío (0325–0333), **D** PWA (0336–0339), **E** Android (0334, 0340 y 0341) y **F** verificación (0342–0345 y **0348**). 0335 y 0334 tienen número menor que la fase en la que van, y 0346–0348 mayor; ninguna dependencia apunta a una fase posterior, salvo la **excepción de orden documentada 0322→0323** (0322, disco casi lleno, depende de 0323, fallos de mantenimiento, porque su escenario de fallo publica `StorageMaintenanceFailed`; se implementa 0323 antes que 0322). La revisión independiente del PR #20 (2026-11-14) añadió 0346 (reconciliación, decisión del usuario U1) y dividió 0316 (topes y resumen a **0347**) y 0342 (contenido, permisos y tormenta a **0348**) sin renumerar; ADR-0039 pasa a `Aceptado` (U3) y 0334 depende ahora de 0217 para ampliar su tabla de rutas.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0312](09-notificaciones/0312-modelar-el-dominio-de-notifications.md) | Dominio: catálogo de tipos, avisos, canales, entregas y preferencias | M | - |
| [0313](09-notificaciones/0313-persistir-notifications-en-postgresql.md) | Persistencia, cola con *lease*, deduplicación y reglas de arquitectura | M | 0312 |
| [0314](09-notificaciones/0314-modelar-la-politica-de-destinos-salientes-contra-ssrf.md) | Política de destinos salientes contra el SSRF | M | 0312 |
| [0315](09-notificaciones/0315-guardar-la-lista-permitida-de-destinos-privados-como-ajuste-de-negocio.md) | Lista permitida como ajuste de negocio (tipo nuevo en Settings) | S | 0137, 0138, 0314 |
| [0316](09-notificaciones/0316-registrar-avisos-con-plantillas-deduplicacion-y-limites.md) | Registrar avisos: plantillas saneadas, enlaces, deduplicación con `NoticeSource` y agregación (los topes pasan a 0347) | M | 0020, 0048, 0313 |
| [0317](09-notificaciones/0317-avisar-de-aprobaciones-pendientes-y-de-su-resultado.md) | Avisos de aprobaciones pendientes y de su resultado | S | 0274, 0305, 0316 |
| [0318](09-notificaciones/0318-avisar-de-backups-fallidos-completados-atrasados-y-borrados-masivos.md) | Avisos de backup: fallidas o con errores, completadas, atrasados y borrados masivos | M | 0121, 0125, 0316 |
| [0319](09-notificaciones/0319-publicar-en-identity-la-revinculacion-necesaria-y-el-restablecimiento-de-contrasena.md) | Identity publica `DeviceRelinkRequired` y `PasswordResetIssued` | S | 0024, 0027, 0040, 0135, 0182 |
| [0320](09-notificaciones/0320-avisar-de-revinculacion-y-restablecimiento-y-reaccionar-a-usuarios-y-dispositivos.md) | Avisos de revinculación y restablecimiento; desactivación, cambio de rol y revocación | M | 0033, 0316, 0319 |
| [0321](09-notificaciones/0321-avisar-de-la-cuota-al-80-y-al-100.md) | Avisos de cuota al 80 % y al 100 % | S | 0056, 0316 |
| [0322](09-notificaciones/0322-detectar-el-disco-del-almacen-y-del-staging-casi-lleno.md) | Disco del almacén y del staging casi lleno, con histéresis | M | 0150, 0323 |
| [0323](09-notificaciones/0323-publicar-los-fallos-de-los-trabajos-de-mantenimiento.md) | Eventos de mantenimiento fallido en Storage, Ingest y Backup | S | 0060, 0123, 0124 |
| [0324](09-notificaciones/0324-avisar-al-superadmin-de-los-eventos-del-sistema.md) | Avisos del sistema para los superadmins, sin datos ajenos | M | 0318, 0322, 0323 |
| [0325](09-notificaciones/0325-gestionar-canales-y-preferencias-de-avisos.md) | API de canales y preferencias, solo Sesión `Pwa` y solo los propios | M | 0316 |
| [0326](09-notificaciones/0326-despachar-la-cola-de-entregas-con-reintentos-y-desactivacion.md) | Despachador: *lease*, reintentos, caducidad y desactivación del canal | M | 0319, 0325 |
| [0327](09-notificaciones/0327-crear-la-suite-de-contrato-de-inotificationchannel.md) | Suite de contrato de `INotificationChannel` con receptor y servicio push falsos | M | 0001, 0326 |
| [0328](09-notificaciones/0328-proteger-las-conexiones-salientes-con-la-ip-validada.md) | Conexiones salientes a la IP validada, sin redirecciones ni proxy | M | 0011, 0315, 0327 |
| [0329](09-notificaciones/0329-dar-de-alta-webhooks-con-secreto-hmac-mostrado-una-vez.md) | Alta de webhooks, secreto HMAC una vez y rotación con solape | M | 0314, 0325 |
| [0330](09-notificaciones/0330-enviar-webhooks-ntfy-y-json-firmado.md) | Envío de webhooks ntfy y JSON firmado | M | 0328, 0329 |
| [0331](09-notificaciones/0331-generar-y-rotar-las-claves-vapid.md) | Claves VAPID: generación, protección y rotación | S | 0022, 0137, 0313 |
| [0332](09-notificaciones/0332-registrar-suscripciones-web-push-ligadas-a-la-sesion.md) | Suscripciones Web Push con *endpoint* validado y ligadas a la Sesión | M | 0141, 0314, 0325, 0331 |
| [0333](09-notificaciones/0333-enviar-web-push-cifrado-con-vapid.md) | Envío de Web Push cifrado con VAPID con `Lib.Net.Http.WebPush` (Q119) | M | 0099, 0328, 0332 |
| [0334](09-notificaciones/0334-crear-el-canal-android-y-su-feed-con-la-sesion-del-dispositivo.md) | Canal Android y su *feed* con la Sesión `Device`, que amplía las rutas de U1 de E6 (ADR-0039, U3) | M | 0108, 0217, 0326 |
| [0335](09-notificaciones/0335-consultar-el-centro-de-avisos-desde-la-api.md) | API del centro de avisos y retención de 30 días | S | 0316 |
| [0336](09-notificaciones/0336-crear-el-centro-de-avisos-en-la-pwa.md) | PWA: centro de avisos con contador | M | 0153, 0335 |
| [0337](09-notificaciones/0337-activar-web-push-en-el-navegador.md) | PWA: Web Push en el navegador con `SwPush` | M | 0152, 0332, 0336 |
| [0338](09-notificaciones/0338-configurar-preferencias-y-canales-en-la-pwa.md) | PWA: preferencias y canales, secreto del webhook una vez | M | 0329, 0336 |
| [0339](09-notificaciones/0339-mostrar-los-avisos-del-sistema-y-la-lista-permitida-al-superadmin.md) | PWA: estadísticas, rotación VAPID y lista permitida del superadmin | S | 0167, 0315, 0331, 0338 |
| [0340](09-notificaciones/0340-consultar-los-avisos-del-servidor-desde-el-plugin.md) | Plugin: consulta del *feed* y notificaciones «Avisos del servidor» | M | 0241, 0246, 0250, 0334 |
| [0341](09-notificaciones/0341-activar-los-avisos-en-este-movil-desde-la-pwa-del-apk.md) | PWA del APK: «Avisos en este móvil» | S | 0249, 0338, 0340 |
| [0342](09-notificaciones/0342-probar-la-seguridad-de-los-avisos.md) | Seguridad de los destinos salientes: SSRF, conexiones no reutilizadas y *endpoints* push falsos (lo demás pasa a 0348) | M | 0330, 0333 |
| [0343](09-notificaciones/0343-probar-de-extremo-a-extremo-los-avisos-en-la-pwa.md) | E2E de los avisos en la PWA | M | 0014, 0337, 0338, 0339 |
| [0344](09-notificaciones/0344-cubrir-la-auditoria-de-e9.md) | Cobertura de auditoría de E9 | S | 0090, 0315, 0329, 0331, 0332, 0334 |
| [0345](09-notificaciones/0345-probar-los-avisos-del-servidor-en-el-emulador.md) | Avisos del servidor en el emulador | S | 0254, 0341 |
| [0346](09-notificaciones/0346-reconciliar-los-avisos-con-el-estado-vigente-de-los-modulos.md) | Reconciliación periódica de los avisos con el estado vigente de Approvals, Backup e Identity (U1; **fase B**) | M | 0317, 0318, 0320, 0324 |
| [0347](09-notificaciones/0347-limitar-los-avisos-por-usuario-y-enviar-el-resumen.md) | Tope de avisos por usuario y hora y resumen de los retenidos (sale de 0316, N12; **fase B**) | S | 0316 |
| [0348](09-notificaciones/0348-probar-la-inyeccion-las-fugas-los-permisos-y-la-tormenta-de-avisos.md) | Seguridad del contenido: inyección, fugas, permisos de toda la API y tormenta (sale de 0342, N12; **fase F**) | M | 0324, 0330, 0333, 0334, 0335, 0346, 0347 |

## E10 Export a disco externo (`10-export-disco/`)

Especificación: [docs/modules/replication.md](../docs/modules/replication.md) (módulo Replication: Destinos de export, perfiles, formato del disco v1, inventario en una instantánea, copia incremental, papelera del disco, volcado sin secretos, verificación, reconstrucción, protocolo del agente, MCP, avisos, riesgos y tests) y las secciones «Ampliaciones de E10» de [storage.md §16](../docs/modules/storage.md#16-ampliaciones-de-e10), [identity.md §17](../docs/modules/identity.md#17-ampliaciones-de-e10), [authorization.md §17](../docs/modules/authorization.md#17-ampliaciones-de-e10), [ingest.md §14](../docs/modules/ingest.md#14-ampliaciones-de-e10), [backup.md §19](../docs/modules/backup.md#19-ampliaciones-de-e10), [notifications.md §17](../docs/modules/notifications.md#17-ampliaciones-de-e10), [approvals.md §15](../docs/modules/approvals.md#15-ampliaciones-de-e10), [mcp.md §14](../docs/modules/mcp.md#14-ampliaciones-de-e10), [settings.md §15](../docs/modules/settings.md#15-ampliaciones-de-e10), [pwa.md §18](../docs/modules/pwa.md#18-ampliaciones-de-e10), [agente-pc.md §20](../docs/modules/agente-pc.md#20-ampliaciones-de-e10), [cliente-dotnet.md §8](../docs/modules/cliente-dotnet.md#8-ampliaciones-de-e10) y [protocolo-backup.md §10](../docs/modules/protocolo-backup.md#10-ampliaciones-de-e10). [ADR-0019](../docs/adr/0019-export-disco-externo.md) pasa a `Aceptado` y lo complementan los ADRs nuevos [0040](../docs/adr/0040-puerto-minimo-de-destinos-de-export-y-replica.md) (puerto mínimo de Destinos, complementa a ADR-0015), [0041](../docs/adr/0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md) (export en el PC con la Sesión del Dispositivo; amplía las rutas de U1 de E6, con nota de cambio en 0217) y [0042](../docs/adr/0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (volcado sin secretos y reconstrucción, Q28). Q127 y Q128 las resolvió el usuario en la revisión del PR #22: las contraseñas no viajan en el volcado (U1) y MCP sigue las reglas de E8, con Destinos del servidor de alcance parcial para las credenciales de un superadmin (U2); además, mientras el contenedor no dé el UUID del disco, los Destinos del servidor usan la identidad de reserva y no tienen disparo «al conectar» (U3). La revisión dividió 0372 en 0372 y **0398** sin renumerar; 0373 se ejecuta después de 0398 (excepción de orden), y **0396** (cobertura de auditoría) depende también de 0398, que audita cada paso de reinicio (segunda excepción de orden, auditoría de coherencia del 2026-11-24). Lo que depende del spike **S4**: 0360 (detección en el servidor; sus tests usan el mecanismo de 0007, que se ejecuta en la nube, y su identidad de disco se revisa con 0008) y, a través de ella, el resto de las fases C–H; solo **0397** (validación en el portátil real) espera al spike local 0008. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e10.md](../docs/prompts/implementacion-local-e10.md): **A** dominio, puerto y formato del disco (0349–0355), **B** ampliaciones de Storage, Authorization e Identity y catálogo de secretos (0356–0359), **C** export en el servidor (0360–0369), **D** reconstrucción (0370–0373 y **0398**), **E** export en el PC (0374–0383), **F** MCP, aprobaciones, avisos y salud (0384–0388), **G** PWA (0389–0391) y **H** verificación (0392–0397). Ninguna dependencia apunta a una fase posterior.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0349](10-export-disco/0349-modelar-el-dominio-de-replication.md) | Dominio: Destinos de export, perfiles, vínculos, Ejecuciones de export y marcador | M | - |
| [0350](10-export-disco/0350-persistir-replication-en-postgresql.md) | Persistencia del esquema `replication` y reglas de arquitectura | M | 0349 |
| [0351](10-export-disco/0351-definir-el-puerto-ireplicationtarget-y-su-suite-de-contrato.md) | Puerto `IReplicationTarget` con sesión por Ejecución y su suite de contrato (ADR-0040) | M | 0001, 0349 |
| [0352](10-export-disco/0352-crear-la-biblioteca-del-formato-de-disco-v1.md) | Biblioteca compartida del formato de disco v1: marcador y manifiesto versionado | M | 0099 |
| [0353](10-export-disco/0353-codificar-nombres-y-rutas-para-el-sistema-de-ficheros-del-disco.md) | Codificación reversible de nombres y rutas (Windows, NFC, mayúsculas, longitudes) | M | 0352 |
| [0354](10-export-disco/0354-escribir-en-el-disco-de-forma-atomica-con-papelera-y-bloqueo.md) | Escritura atómica sin seguir enlaces, papelera del disco, purga y bloqueo | M | 0353 |
| [0355](10-export-disco/0355-implementar-el-adaptador-localdisk-del-servidor.md) | Adaptador `LocalDisk` del servidor con la suite de contrato | M | 0351, 0354 |
| [0356](10-export-disco/0356-exponer-en-storage-las-lecturas-del-export.md) | Storage: lecturas del export (instantánea, inventario, contenido por hash) | M | 0045, 0139, 0183 |
| [0357](10-export-disco/0357-evaluar-permisos-como-el-usuario-sin-bases-privilegiadas.md) | Authorization: `read` e `history` como el usuario sin bases privilegiadas | S | 0077, 0094 |
| [0358](10-export-disco/0358-ampliar-la-reautenticacion-con-el-proposito-export-dump.md) | Identity: reautenticación con el propósito `export_dump` | S | 0303 |
| [0359](10-export-disco/0359-catalogar-las-tablas-con-secretos-y-excluirlas-del-volcado.md) | Catálogo por columna de tablas con secretos excluidas del volcado (también las contraseñas, U1) y tests de columnas y claves foráneas (Q28) | M | 0022, 0089, 0106, 0107, 0136, 0270, 0313, 0350 |
| [0360](10-export-disco/0360-detectar-discos-en-el-punto-de-montaje-del-servidor.md) | Detección de discos en el punto de montaje del servidor sin escapar de él (**S4**) | M | 0007, 0355 |
| [0361](10-export-disco/0361-registrar-editar-y-dar-de-baja-destinos-del-servidor.md) | Destinos del servidor: alta, edición y baja, aviso en claro, contraseña para el volcado y discos registrados en otro sitio | M | 0138, 0350, 0357, 0358, 0360 |
| [0362](10-export-disco/0362-construir-el-inventario-de-una-ejecucion-de-export-en-una-instantanea.md) | Inventario de la Ejecución de export en una instantánea | M | 0356, 0361 |
| [0363](10-export-disco/0363-volcar-la-base-de-datos-de-forma-coherente-con-pg-dump.md) | Volcado coherente con `pg_dump`, exclusiones y versión de la herramienta | M | 0012, 0359, 0362 |
| [0364](10-export-disco/0364-exportar-el-arbol-legible-y-las-versiones-de-forma-incremental.md) | Copia incremental del árbol legible y de las Versiones; papelera del disco | M | 0355, 0362 |
| [0365](10-export-disco/0365-confirmar-la-ejecucion-con-manifiesto-volcado-y-kit-de-recuperacion.md) | Confirmación: metadatos, volcado coherente y kit de recuperación | M | 0363, 0364 |
| [0366](10-export-disco/0366-lanzar-exports-del-servidor-manuales-al-conectar-y-programados.md) | Disparos del servidor: manual con perfil sobrescrito, al conectar y programado | M | 0365 |
| [0367](10-export-disco/0367-limitar-el-export-para-que-no-degrade-los-backups.md) | Prioridad y límites para no degradar los backups | S | 0366 |
| [0368](10-export-disco/0368-parar-limpio-ante-disco-lleno-o-desconectado-y-reanudar.md) | Disco lleno, desconexión, caída y reanudación idempotente | M | 0366 |
| [0369](10-export-disco/0369-verificar-el-export-y-publicar-el-informe.md) | Verificación por muestreo (1 %, mínimo 100) o completa e informe | M | 0366 |
| [0370](10-export-disco/0370-restaurar-la-base-de-datos-con-restore-from-export.md) | Comando `restore-from-export` reanudable: progreso, comprobaciones y `pg_restore` | M | 0365 |
| [0371](10-export-disco/0371-importar-los-blobs-del-export-y-reconciliar-los-que-falten.md) | Importar los Blobs del disco y reconciliar los que falten | M | 0370 |
| [0372](10-export-disco/0372-definir-los-pasos-de-reinicio-y-reiniciar-identity-y-approvals.md) | Contrato de los pasos de reinicio y pasos de Identity y Approvals (sale de dividir el 0372 original) | M | 0040, 0371 |
| [0373](10-export-disco/0373-probar-de-extremo-a-extremo-la-reconstruccion-del-servidor.md) | E2E de la reconstrucción del servidor (con Dispositivo vinculado, contraseñas por Invitación y reanudación) y procedimiento documentado. **Se ejecuta después de 0398** (excepción de orden) | M | 0012, 0369, 0372 |
| [0374](10-export-disco/0374-abrir-a-la-sesion-device-los-destinos-y-volumenes-del-export.md) | Sesión `Device`: Destinos, volúmenes y marcador (ADR-0041; amplía la tabla de rutas de 0217) | M | 0217, 0350 |
| [0375](10-export-disco/0375-registrar-destinos-en-un-pc-desde-la-pwa.md) | Destinos en un PC registrados por su dueño con lectura como el usuario | M | 0357, 0361, 0374 |
| [0376](10-export-disco/0376-abrir-ejecuciones-de-export-del-pc-con-inventario-filtrado.md) | Ejecuciones del PC con inventario filtrado por `read` y `history` | M | 0362, 0375 |
| [0377](10-export-disco/0377-servir-el-contenido-del-export-al-agente-con-reautorizacion.md) | Contenido para el agente con reautorización, limitador único de la instancia, límites y auditoría agregada | M | 0367, 0376 |
| [0378](10-export-disco/0378-anadir-el-cliente-de-export-a-devicecloud-client.md) | `DeviceCloud.Client`: `IExportClient` | S | 0189, 0377 |
| [0379](10-export-disco/0379-detectar-volumenes-y-marcadores-en-el-agente.md) | Agente: volúmenes, marcadores e informe al servidor | M | 0193, 0194, 0352, 0378 |
| [0380](10-export-disco/0380-implementar-en-el-agente-el-acceso-seguro-al-disco.md) | Agente: acceso seguro al disco en Windows y Linux con las suites de contrato | M | 0354, 0379 |
| [0381](10-export-disco/0381-ejecutar-el-export-en-el-agente.md) | Agente: motor de export incremental, papelera, verificación y fallos | M | 0380 |
| [0382](10-export-disco/0382-disparar-el-export-del-pc-y-anadir-las-ordenes-export-del-cli.md) | Agente: disparos y órdenes `export` del CLI | M | 0203, 0381 |
| [0383](10-export-disco/0383-reaccionar-a-dispositivos-revocados-y-perdida-de-lectura.md) | Dispositivos revocados, usuarios desactivados, raíces purgadas y pérdida de lectura | S | 0376, 0382 |
| [0384](10-export-disco/0384-crear-las-tools-mcp-de-consulta-y-lanzamiento-del-export.md) | Tools MCP de consulta y `run_export` con las reglas de E8 (Q128, U2) | M | 0264, 0268, 0366, 0376 |
| [0385](10-export-disco/0385-configurar-destinos-del-pc-por-aprobacion-con-configure-replication.md) | `configure_replication` por aprobación con contraseña, para Destinos `LocalDisk` de PCs y del servidor de alcance parcial (los vínculos S3 los añade 0436) | M | 0291, 0300, 0304, 0361, 0375, 0384 |
| [0386](10-export-disco/0386-publicar-los-eventos-de-replication-atraso-y-disco-casi-lleno.md) | Eventos de Replication, export atrasado y disco casi lleno | M | 0366, 0376 |
| [0387](10-export-disco/0387-avisar-de-exports-fallidos-atrasados-y-discos-casi-llenos.md) | Avisos `export.*` (el éxito, solo en el centro de avisos) | M | 0316, 0346, 0386 |
| [0388](10-export-disco/0388-anadir-el-export-al-panel-de-salud.md) | Panel de salud: API del export | S | 0150, 0386 |
| [0389](10-export-disco/0389-crear-las-pantallas-de-destinos-de-export-en-la-pwa.md) | PWA: Destinos de export con aviso en claro y contraseña para el volcado | M | 0153, 0306, 0361, 0375 |
| [0390](10-export-disco/0390-mostrar-ejecuciones-e-informes-de-export-en-la-pwa.md) | PWA: Ejecuciones, informes y perfil sobrescrito | M | 0369, 0389 |
| [0391](10-export-disco/0391-mostrar-el-export-en-el-panel-de-salud-y-los-avisos-de-la-pwa.md) | PWA: panel de salud y avisos nuevos | S | 0168, 0338, 0387, 0388 |
| [0392](10-export-disco/0392-probar-la-seguridad-del-export.md) | Seguridad del export: marcadores, rutas, Sesión `Device`, lectura y secretos | M | 0368, 0377, 0383 |
| [0393](10-export-disco/0393-probar-nombres-y-rutas-en-windows-y-sistemas-de-ficheros-reales.md) | Nombres y rutas en Windows y sistemas de ficheros reales | M | 0213, 0380 |
| [0394](10-export-disco/0394-probar-de-extremo-a-extremo-el-export-en-el-pc.md) | E2E del export en el PC con el agente real | M | 0212, 0382 |
| [0395](10-export-disco/0395-probar-de-extremo-a-extremo-el-export-en-la-pwa.md) | E2E del export en la PWA | M | 0014, 0390 |
| [0396](10-export-disco/0396-cubrir-la-auditoria-de-e10.md) | Cobertura de auditoría de E10 | S | 0090, 0372, 0377, 0385, 0398 |
| [0397](10-export-disco/0397-validar-el-export-en-el-portatil-real-con-un-disco-usb.md) | Disco USB real en el servidor y en un PC, y reconstrucción real (**local, usuario**, tras S4) | S | 0008, 0373, 0394 |
| [0398](10-export-disco/0398-reiniciar-backup-ingest-notifications-replication-y-storage-tras-restaurar.md) | Pasos de reinicio de Backup, Ingest, Notifications, Replication (Destinos `Disabled(server_restored)`) y Storage (sale de dividir 0372, revisión del PR #22; **fase D**, antes de 0373) | M | 0372 |

## E11 Réplica (`11-replica/`)

Especificación: [docs/modules/replication-s3.md](../docs/modules/replication-s3.md) (réplica cifrada a S3: Destinos de réplica con clave maestra y kit, vínculos con pauta, formato remoto v1, estado de réplica en el servidor, arrendamiento, papelera remota y Object Lock, retención en el GC, disparos, fallos y costes, reconciliación y relevo, restauración de Nodos y reconstrucción desde la réplica, destinos salientes, MCP, avisos, panel de salud, perfiles de proveedores, riesgos y tests) y las secciones «Ampliaciones de E11» de [storage.md §17](../docs/modules/storage.md#17-ampliaciones-de-e11), [identity.md §18](../docs/modules/identity.md#18-ampliaciones-de-e11), [notifications.md §18](../docs/modules/notifications.md#18-ampliaciones-de-e11), [mcp.md §15](../docs/modules/mcp.md#15-ampliaciones-de-e11), [approvals.md §16](../docs/modules/approvals.md#16-ampliaciones-de-e11), [pwa.md §19](../docs/modules/pwa.md#19-ampliaciones-de-e11), [settings.md §16](../docs/modules/settings.md#16-ampliaciones-de-e11) y [backup.md §20](../docs/modules/backup.md#20-ampliaciones-de-e11). [ADR-0014](../docs/adr/0014-cifrado.md) y [ADR-0015](../docs/adr/0015-replica-nube-externa.md) quedan **sustituidos parcialmente** (revisión del PR #23, U4) por los ADRs nuevos [0043](../docs/adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado y clave maestra; propósito de reautenticación `replica_key`), [0044](../docs/adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (réplica S3, estado en el servidor, papelera remota, retención en el GC, destinos salientes) y [0045](../docs/adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) (restauración y relevo). Q129–Q132 las resolvió el usuario en la revisión del PR #23 (U1–U6, con Q132 cambiando lo aplicado: restaura quien tenga `restore` + `read`); **Q133** (proteger el anillo de Data Protection en reposo) la resolvió el usuario después (2026-11-23, [ADR-0046](../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)): el anillo se cifra con un certificado de la instalación (0022 y 0448 de E1), y E11 añade 0449 (certificado perdido) y 0450 (robo de la base de datos y exclusión del certificado), con 0405 y 0443 ajustados. La revisión dividió el alta de Destinos, la conexión, la PWA de restauración y las pruebas de seguridad, y añadió la ampliación del evento de purga y el filtro de las superficies de E10; por eso se **renumeró** el tramo 0413–0447 para que todas las dependencias sigan apuntando a números menores. Lo que depende del spike **S1**: solo **0411** (suite de contrato contra el motor que elija 0002) y 0445, que la reutiliza, esperan a 0002; el resto usa 0001 (proyecto `tests/Contracts`) como E10. Del spike **S4**, E11 solo necesita 0007 a través de la detección de discos de E10 (0360); nada espera a 0008. Fases para la implementación en local, con sus prerrequisitos calculados por script, en [docs/prompts/implementacion-local-e11.md](../docs/prompts/implementacion-local-e11.md): **A** dominio, persistencia, puerto y destinos salientes (0399–0402), **B** cifrado y custodia de la clave (0403–0406), **C** adaptador S3 (0407–0411), **D** Destinos, vínculos y motor de réplica (0412–0423), **E** reconciliación, relevo y baja (0424–0427), **F** restauración (0428–0431), **G** eventos, avisos, salud y MCP (0432–0436), **H** PWA (0437–0442) e **I** verificación (0443–0447), más **J** certificado del anillo (0449–0450, añadida al resolver Q133; necesita además 0448 de E1). Ninguna dependencia apunta a una fase posterior ni a un número mayor; no hay excepciones de orden.

| # | Issue | Tamaño | Depende de |
|---|---|---|---|
| [0399](11-replica/0399-modelar-el-dominio-de-la-replica-s3.md) | Dominio: Destino S3, vínculos con pauta, Ejecución de réplica y retenciones | M | 0349 |
| [0400](11-replica/0400-persistir-el-estado-de-replica-y-la-configuracion-s3.md) | Persistencia del estado de réplica, la configuración S3, los secretos y el arrendamiento | M | 0350, 0399 |
| [0401](11-replica/0401-ampliar-el-puerto-con-el-lector-de-replica-y-su-suite-de-contrato.md) | Puerto: `IReplicaReader` (`Readback`) y suite de contrato para Destinos remotos | M | 0351, 0399 |
| [0402](11-replica/0402-extraer-la-politica-de-destinos-salientes-a-una-biblioteca-comun.md) | Política de destinos salientes en una biblioteca común y lista permitida de la réplica | M | 0315, 0328 |
| [0403](11-replica/0403-cifrar-con-aes-256-gcm-por-trozos-y-nombres-hmac.md) | `IContentCipher`: AES-256-GCM por trozos, claves derivadas y nombres HMAC | M | 0399 |
| [0404](11-replica/0404-ampliar-la-reautenticacion-con-el-proposito-replica-key.md) | Identity: reautenticación con el propósito `replica_key` | S | 0358 |
| [0405](11-replica/0405-generar-la-clave-maestra-y-entregar-el-kit-una-sola-vez.md) | Clave maestra protegida y kit de recuperación entregado una vez con confirmación (QR, Q129) | M | 0400, 0403, 0404 |
| [0406](11-replica/0406-excluir-del-volcado-los-secretos-de-la-replica.md) | Secretos de la réplica fuera del volcado y columnas clasificadas | S | 0359, 0400 |
| [0407](11-replica/0407-implementar-el-adaptador-s3-generico.md) | Adaptador S3 genérico: perfiles, conexión protegida, CAS cifrado y lectura | M | 0401, 0402, 0403 |
| [0408](11-replica/0408-subir-en-multiparte-reanudable-con-reintentos-y-espera.md) | Multiparte reanudable, reintentos y espera ante 429/503 | M | 0407 |
| [0409](11-replica/0409-aplicar-object-lock-con-retencion-renovada.md) | Object Lock con retención igual a la papelera remota y renovación | M | 0407 |
| [0410](11-replica/0410-probar-la-conexion-y-documentar-los-perfiles-de-proveedores.md) | Test de conexión (ciclo de vida, escrituras condicionales) y guía de perfiles de proveedores (sin probar) | M | 0409 |
| [0411](11-replica/0411-ejecutar-la-suite-de-contrato-contra-el-motor-local-de-s1.md) | Suite de contrato contra el motor local que elija S1 (**S1**, espera a 0002) | M | 0002, 0408, 0410 |
| [0412](11-replica/0412-dar-de-alta-destinos-s3-con-el-kit-y-el-test-de-conexion.md) | Destinos S3: alta con test de conexión, kit en la respuesta y marcador al confirmar; rutas de E10 solo para `LocalDisk` | M | 0138, 0361, 0405, 0410 |
| [0413](11-replica/0413-editar-destinos-s3-conexion-credenciales-object-lock-y-habilitar.md) | Destinos S3: edición, credenciales y Object Lock con `replica_key`, deshabilitar y habilitar (sale de dividir 0412, revisión del PR #23) | M | 0412 |
| [0414](11-replica/0414-gestionar-vinculos-de-replica-con-pauta-modo-y-volcado.md) | Vínculos por Espacio o carpeta con modo, pauta y volcado | M | 0412 |
| [0415](11-replica/0415-ampliar-fileversionpurged-con-antepasados-nombre-y-version-actual.md) | Storage: `FileVersionPurged` con antepasados, nombre y `WasCurrent` en todos sus puntos (revisión del PR #23) | M | 0055, 0058, 0060, 0062, 0068 |
| [0416](11-replica/0416-subir-el-inventario-del-vinculo-al-cas-cifrado-de-forma-incremental.md) | Motor: subida incremental al CAS cifrado con arrendamiento y sin `LIST` | M | 0362, 0367, 0407, 0414 |
| [0417](11-replica/0417-escribir-el-manifiesto-cifrado-y-confirmar-la-ejecucion.md) | Manifiesto cifrado, confirmación con relevo atómico, proveedor por detrás e instantáneas | M | 0416 |
| [0418](11-replica/0418-marcar-y-purgar-la-papelera-remota.md) | Papelera remota: marcar, purgar y respetar el volcado y Object Lock | M | 0409, 0417 |
| [0419](11-replica/0419-subir-el-volcado-cifrado-en-los-vinculos-de-servidor-completo.md) | Volcado cifrado a un temporal del staging y subido después | M | 0363, 0406, 0417 |
| [0420](11-replica/0420-retener-en-el-gc-los-blobs-purgados-antes-de-replicarse.md) | Retención en el GC por vínculo (`IBlobHoldProvider`), 14 días, topes y modo seguro | M | 0063, 0413, 0415, 0418 |
| [0421](11-replica/0421-disparar-la-replica-por-pauta-ventana-y-ancho-de-banda.md) | Disparos: pauta, espera tras fallos, «ejecutar ahora», ventana, ancho de banda y atraso | M | 0367, 0417 |
| [0422](11-replica/0422-parar-limpio-ante-fallos-del-proveedor-y-reanudar.md) | Fallos del proveedor, credenciales rechazadas, secretos ilegibles, arrendamiento perdido y reanudación | M | 0408, 0421 |
| [0423](11-replica/0423-verificar-la-replica-por-muestreo-o-completa.md) | Verificación por muestreo, porción rotatoria o completa | M | 0421 |
| [0424](11-replica/0424-reconciliar-el-estado-de-replica-con-el-proveedor.md) | Reconciliación del estado de réplica con el proveedor | M | 0418, 0422 |
| [0425](11-replica/0425-conectar-una-replica-existente-en-solo-lectura-o-con-relevo.md) | Conectar una réplica existente en solo lectura o con relevo atómico | M | 0405, 0424 |
| [0426](11-replica/0426-reiniciar-los-destinos-s3-tras-restaurar-y-reconectarlos.md) | Reiniciar los Destinos S3 tras restaurar y reconectarlos (sale de dividir 0425, revisión del PR #23) | M | 0398, 0425 |
| [0427](11-replica/0427-deshabilitar-y-dar-de-baja-destinos-s3-conservando-o-borrando-lo-remoto.md) | Dar de baja conservando o borrando lo remoto | M | 0420, 0426 |
| [0428](11-replica/0428-encontrar-y-explorar-copias-en-la-replica.md) | Encontrar y explorar copias en la réplica con los permisos de quien restaura (U3) | M | 0094, 0417, 0424 |
| [0429](11-replica/0429-restaurar-nodos-sueltos-desde-la-replica-a-un-espacio.md) | Restaurar Nodos sueltos con `restore` + `read`, siempre desde la réplica (U3) | M | 0055, 0428 |
| [0430](11-replica/0430-reconstruir-el-servidor-desde-la-replica-con-restore-from-replica.md) | `restore-from-replica` reanudable con el kit y lectura por versión | M | 0371, 0398, 0419, 0426 |
| [0431](11-replica/0431-probar-de-extremo-a-extremo-la-reconstruccion-desde-la-replica.md) | E2E de la reconstrucción desde la réplica, simulacro y guía | M | 0373, 0425, 0429, 0430 |
| [0432](11-replica/0432-publicar-los-eventos-de-la-replica-y-anadirla-al-panel-de-salud.md) | Eventos, consultas y panel de salud de la réplica | M | 0386, 0388, 0420, 0422 |
| [0433](11-replica/0433-avisar-de-replicas-fallidas-atrasadas-credenciales-rechazadas-y-blobs-liberados.md) | Avisos `replica.*` y GC en modo seguro | M | 0324, 0387, 0432 |
| [0434](11-replica/0434-limitar-las-superficies-del-export-a-los-destinos-localdisk.md) | Tools del export y parte de E10 de `configure_replication` solo para Destinos `LocalDisk` (revisión del PR #23) | S | 0384, 0385, 0412 |
| [0435](11-replica/0435-crear-las-tools-mcp-de-consulta-y-lanzamiento-de-la-replica.md) | Tools MCP `list_replicas` y `run_replica` con las reglas de E10 | M | 0421, 0434 |
| [0436](11-replica/0436-configurar-vinculos-de-replica-por-aprobacion-con-configure-replication.md) | `configure_replication` para vínculos de Destinos S3 | M | 0385, 0414, 0435 |
| [0437](11-replica/0437-crear-la-ui-generica-de-destinos-y-el-alta-s3-con-test-de-conexion.md) | PWA: UI genérica de Destinos, alta S3 con test de conexión y Object Lock | M | 0389, 0413 |
| [0438](11-replica/0438-mostrar-el-kit-de-recuperacion-y-confirmarlo-en-la-pwa.md) | PWA: kit de recuperación una vez, confirmación y «Comprobar mi kit» | M | 0437 |
| [0439](11-replica/0439-gestionar-vinculos-y-ejecuciones-de-replica-en-la-pwa.md) | PWA: vínculos, pauta, «Replicar ahora» e informes | M | 0390, 0421, 0438 |
| [0440](11-replica/0440-restaurar-desde-la-replica-en-la-pwa.md) | PWA: restaurar desde la réplica, para el superadmin y los usuarios con permisos | M | 0429, 0439 |
| [0441](11-replica/0441-conectar-reconectar-y-dar-de-baja-replicas-en-la-pwa.md) | PWA: conectar en solo lectura o con relevo, reconectar y dar de baja (sale de dividir 0440, revisión del PR #23) | M | 0339, 0427, 0439 |
| [0442](11-replica/0442-mostrar-la-replica-en-el-panel-de-salud-y-los-avisos-de-la-pwa.md) | PWA: panel de salud y avisos de la réplica | S | 0391, 0433, 0439 |
| [0443](11-replica/0443-probar-secretos-y-destinos-salientes-de-la-replica.md) | Seguridad: secretos y SSRF del endpoint | M | 0406, 0427, 0430 |
| [0444](11-replica/0444-probar-objetos-manipulados-relevo-y-permisos-de-la-replica.md) | Seguridad: objetos manipulados, carrera del relevo y matriz de permisos (sale de dividir 0443, revisión del PR #23) | M | 0425, 0429, 0434, 0436 |
| [0445](11-replica/0445-probar-costes-y-limites-del-proveedor-con-fallos-inyectados.md) | Costes en peticiones y límites del proveedor con fallos inyectados | M | 0411, 0423, 0424 |
| [0446](11-replica/0446-probar-de-extremo-a-extremo-la-replica-en-la-pwa.md) | E2E de la réplica en la PWA | M | 0014, 0440, 0441, 0442 |
| [0447](11-replica/0447-cubrir-la-auditoria-de-e11.md) | Cobertura de auditoría de E11 | S | 0396, 0436, 0440, 0441 |
| [0449](11-replica/0449-regenerar-las-claves-tras-perder-el-certificado-del-anillo.md) | Certificado del anillo perdido: `keyring reset --lost-certificate` con el catálogo y los pasos de reinicio, y reconexión de los Destinos con su kit (Q133, ADR-0046) | M | 0359, 0398, 0426, 0448 |
| [0450](11-replica/0450-probar-el-robo-de-la-base-de-datos-y-que-el-certificado-no-se-exporta.md) | Seguridad: robo de la base de datos o del volumen sin el certificado, y certificado ausente del volcado, del export y de la réplica (Q133, ADR-0046) | M | 0331, 0419, 0443, 0448 |
