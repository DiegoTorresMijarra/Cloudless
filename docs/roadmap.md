# Hoja de ruta

Orden de trabajo del MVP en **épicas**, según [04-handoff-especificador.md](research/04-handoff-especificador.md#épicas-sugeridas-y-orden-mvp). La única excepción de nombre es la **Fase 0**, que ya existe (esqueleto, CI, tests de arquitectura y backlog de spikes y E0).

Reglas:
- **Una épica por sesión y por PR.** No se especifica la siguiente épica hasta que el usuario aprueba el PR de la actual.
- Cada épica tiene su documento de módulo en `docs/modules/` y sus issues en `issues/<NN-epica>/`.
- Los spikes (S1–S5) van antes que las épicas que bloquean. S3 y S4 los ejecuta el usuario en local.

## Estado

| Épica | Contenido | Estado | Issues |
|---|---|---|---|
| Fase 0 | Esqueleto de la solución, tests de arquitectura, CI, compose, backlog de spikes y E0 | Hecha (PR #1) | [spikes y E0](../issues/README.md) |
| **E0** Fundaciones | Solución, CI con DinD, tests de arquitectura, compose, observabilidad | Hecha salvo 0011–0015 y 0099 (paquetes NuGet por capa, Q13) | [00-fundaciones](../issues/README.md#e0-fundaciones-00-fundaciones) |
| **E1** Identidad | Usuarios, roles globales, login PWA (Authorization Code + PKCE), invitaciones, vinculación de Dispositivos, tokens con scopes, clientes OAuth, auditoría mínima | Especificada (PR #2); implementación pendiente | [01-identidad](../issues/README.md#e1-identidad-01-identidad) · [módulo](modules/identity.md) |
| **E2** Almacenamiento | Espacios, árbol de Nodos, `IBlobStore`, Versiones, papelera, retención, GC, cuotas, miniaturas de imágenes; reasignación de los Espacios de usuarios desactivados (sin borrado definitivo de usuarios en el MVP, [Q42](research/04-handoff-especificador.md#preguntas-abiertas)) | Especificada (PR #3); implementación pendiente | [02-almacenamiento](../issues/README.md#e2-almacenamiento-02-almacenamiento) · [módulo](modules/storage.md) |
| **E3** Autorización | Grupos, ACL heredable con marca «sin herencia», admin delegado (`AdminAssignment`), explicación de permisos, auditoría completa (agregación, retención y consulta); sustituye la autorización provisional de E2 | Especificada (PR #5); implementación pendiente, en local ([prompt](prompts/implementacion-local-e3.md)) | [03-autorizacion](../issues/README.md#e3-autorización-03-autorizacion) · [módulo](modules/authorization.md) |
| **E4** Ingesta y protocolo de backup | Jobs con pauta que ejecuta el agente, Ejecuciones, plan por lotes con cierre y **reserva de cuota** (ampliación de Storage), Versiones de `link` con prueba de posesión, tus con verificación del hash, borrados propagados con confirmación de los masivos, corte por Dispositivo, trabajos periódicos y protocolo versionado en `Shared/DeviceCloud.Contracts` | Especificada (PR #9); implementación pendiente, en local ([prompt](prompts/implementacion-local-e4.md)) | [04-ingesta-backup](../issues/README.md#e4-ingesta-y-protocolo-de-backup-04-ingesta-backup) · [backup](modules/backup.md) · [ingest](modules/ingest.md) · [protocolo](modules/protocolo-backup.md) |
| **E5** PWA | Explorador, Versiones, papelera, administración por rol, Jobs; mover Nodos entre Espacios (Q38); edición de ajustes desde la PWA (Q17); filtrado de listados y migas por `read` (Q55); aviso al usuario cuando un admin le restablece la contraseña (Q62); consulta de las Ejecuciones activas con reserva de cuota por Espacio y por usuario, solo superadmin, junto con la pantalla de cuotas (Q84) | Pendiente | - |
| **E6** Agente PC | Worker Service, Jobs, instaladores; el agente descarta la respuesta de un refresh cancelado por timeout y reintenta con el mismo refresh dentro de la gracia (identity.md §6.5) | Pendiente | - |
| **E7** App Android | Capacitor + plugin Kotlin, APK firmado y actualización desde el servidor; misma regla que E6 para los refresh cancelados por timeout | Pendiente | - |
| **E8** MCP | Tools, scopes, MRTR, aprobaciones; tools sensibles solo tras aprobación humana fuera de banda ([ADR-0024](adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)); formato de los scopes para clientes MCP con el resultado de S2 (Q25) | Pendiente | - |
| **E9** Notificaciones | Web Push, notificaciones locales Android, webhooks | Pendiente | - |
| **E10** Export a disco externo | Puerto `IReplicationTarget`, `ReplicationBinding` y `ReplicaState` mínimos (Q29); destino `LocalDisk` en servidor y PC, alcance y versiones configurables, recuperación probada; si el dump de BD excluye o cifra las claves de OpenIddict y el anillo de Data Protection (Q28) | Pendiente | - |
| **E11** Réplica | Adaptador S3 (desarrollado, sin pruebas reales en el MVP) y UI genérica de configuración sobre el puerto de E10 (Q29) | Pendiente | - |

Tras especificar E3, el usuario resolvió Q34 (revincular reutiliza el mismo `Device`), Q43 (auditoría por Versión), Q44 (`DeviceRoot` en la raíz del Espacio personal, movible dentro del Espacio) y Q49 (la Sesión `Device` no ejerce acciones sensibles). Se aplicaron sobre E1 (0028, 0029, 0037, 0039), E2 (0049, 0053, 0054, 0071) y E3 (0078, 0089) sin numerar issues nuevos ni cambiar las fases de E3 ([preguntas abiertas](research/04-handoff-especificador.md#preguntas-abiertas)).

Antes de especificar E4, el usuario resolvió las preguntas abiertas de E1–E3 (PR #8): ADR-0004 y ADR-0021 pasan a `Aceptado` y se añaden [ADR-0022](adr/0022-once-modulos-con-notifications-y-settings.md) (once módulos), [ADR-0023](adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) (precisiones de E3 a la autorización) y [ADR-0024](adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) (tools MCP sensibles solo con aprobación humana). El cambio con más efecto es **Q53**: la asignación de un usuario a un admin le da acceso dinámico a los Espacios de ese usuario (issues 0077, 0079, 0081, 0082 y 0090). Se añade un único issue nuevo, [0099](../issues/00-fundaciones/0099-prohibir-paquetes-nuget-por-capa-en-los-tests-de-arquitectura.md) (E0); 0073 deja de estar bloqueado y pasa a depender de 0012. Durante la revisión del PR #8 el usuario resolvió también Q66–Q68 y corrigió el alcance del admin (solo Sesión `Pwa`, sin cambios de propietario hacia usuarios asignados); Q69 y Q70 quedaron abiertas hasta el PR #10.

E4 se especificó con las decisiones del usuario del 2026-11-04 (plan completo con reserva de cuota, pauta ejecutada por el agente, Jobs solo desde sesión interactiva, borrados masivos con confirmación, límites propuestos a revisar con S3; registro en [epica-04.md](prompts/epica-04.md)). Amplía Storage (0100–0103) sin cambiar ninguna decisión de E2 y deja `IDeviceReachContributor` (E3) sin implementaciones. Abre las preguntas Q71–Q82 (Q72, Q76, Q78 y Q82 con propuestas conservadoras aplicadas de forma provisional tras la revisión del PR #9); la más relevante es **Q71** (`link` solo con prueba de posesión, para que un Dispositivo no obtenga contenido de otro usuario conociendo su hash).

Antes de especificar E5, el usuario resolvió Q69–Q82 (2026-11-06, PR #10). Se añaden [ADR-0025](adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md) (el control total del superadmin solo vale en Sesiones `Pwa`, Q70; cambia 0075, 0077, 0078 y 0092) y [ADR-0026](adr/0026-link-solo-con-prueba-de-posesion.md) (`link` solo con prueba de posesión, Q71) y un issue nuevo en E1, [0135](../issues/01-identidad/0135-forzar-la-revinculacion-de-un-dispositivo-desde-la-pwa.md) (forzar `RelinkRequired` desde la PWA, Q69). En E4 cambian el umbral de borrado masivo (Q75: el porcentaje solo se aplica a orígenes con al menos 50 ficheros) y la cancelación de Ejecuciones (Q82: el superadmin puede cancelar cualquiera, 0127 pasa a M); el resto confirma las propuestas aplicadas. Las fases de implementación de E3 y E4 no cambian. Q83 y Q84 se abrieron en ese PR y se resolvieron en el PR #11 sin cambios en la especificación: los borrados masivos pendientes solo los ve el propietario del Dispositivo (Q83) y la consulta de las Ejecuciones que retienen cuota pasa al alcance de E5 (Q84).

Fuera del MVP (sin épica asignada): Drive, OneDrive, importadores Takeout y Apple (S5 prepara el de Takeout), rclone, E2E por carpeta, miniaturas de vídeo y documentos, correo, borrado definitivo de usuarios (Q42).

## Dependencias entre épicas

| Épica | Depende de | Motivo |
|---|---|---|
| E0 | Fase 0 | Completa la base (observabilidad, servidor en compose, release, E2E, DinD) |
| E1 | E0 (0011 para las pruebas de seguridad 0039, 0012 para `ForwardedHeaders` en 0039 y 0073, 0014 para los E2E de la PWA) · S2 (0003, 0004) para el registro de clientes OAuth (0032) y lo que lo requiere (0038, casos de clientes de 0034, 0039) | Primer módulo con persistencia; el mecanismo de registro de clientes MCP lo puede cambiar S2 |
| E2 | E1 (eventos y consultas: 0026, 0028, 0033; revinculación sobre el mismo `Device`: 0029, Q34; principales: 0022, 0030; auditoría: 0020) · **S1** (0001 para `IBlobStore` y FileSystem; 0002 solo para el adaptador S3 de producción, issue 0047) | Propietario de Espacio y autor de Versión son principales de E1; el adaptador S3 de producción necesita el motor decidido. El resto del dominio (árbol, Versiones, retención, GC) funciona con el adaptador FileSystem |
| E3 | **E2** (por `NodeClosure` y el árbol de Nodos) · E1 · E0 (0012, 0014 solo para las pantallas de 0095) · S1 (0001: crea el proyecto `tests/Contracts`, que necesita la suite de contrato de 0092, y lo requieren los issues que usan el resto de E2) | La ACL se evalúa sobre el árbol; los principales y los scopes de token vienen de E1; sustituye la autorización provisional de E2 detrás de `IAuthorizationService` ([Q37](research/04-handoff-especificador.md#preguntas-abiertas)). Prerrequisitos por fases en [implementacion-local-e3.md](prompts/implementacion-local-e3.md) |
| E4 | E2 · E3 · E1 · **S3** (0005 para la versión de `tusdotnet` de 0115; 0006 solo para la revisión de límites de 0132) · S1 (0001: proyecto `tests/Contracts` para la suite del staging, 0105) | Crear Versiones y Blobs y reservar cuota (E2, ampliado en 0100–0103), autorizar con la ACL definitiva (E3), credencial y estado del Dispositivo (E1). Los límites de tus y staging son propuestas locales configurables que se revisan con la medición en Android (0132); el resto de E4 no espera a 0006. Prerrequisitos por fases en [implementacion-local-e4.md](prompts/implementacion-local-e4.md) |
| E5 | E2 · E3 · E4 | Explorador y Versiones (E2), administración por rol (E3), Jobs (E4). Reutiliza el armazón de autenticación de la PWA de E1 |
| E6 | E4 · E1 · E5 | Protocolo de backup, vinculación del Dispositivo, configuración de Jobs desde la PWA |
| E7 | E4 · E1 · E5 · **S3** (0006) | Igual que E6 más la viabilidad medida en Android real |
| E8 | **S2** (0003, 0004) · E1 · E3 · E2 | Mecanismo de registro de clientes y MRTR; tokens y scopes; autorización por Nodo; tools sobre el árbol |
| E9 | E1 · E4 · E8 (avisos de aprobaciones) · E7 (notificación local) | Los canales se pueden construir antes; los eventos llegan de E4 y E8 |
| E10 | E2 · E6 (export en el PC) · **S4** (0007, 0008) | Árbol y Versiones; el agente PC hace el export en su disco; detección del disco en Docker. Define el puerto `IReplicationTarget` mínimo y el adaptador `LocalDisk` (Q29, resuelta) |
| E11 | E2 · E10 (puerto `IReplicationTarget`) · S1 | Reutiliza el puerto y el estado de réplica; el adaptador S3 comparte conocimiento con el motor elegido |

```
Fase 0 ─▶ E0 ─▶ E1 ─▶ E2 ─▶ E3 ─▶ E4 ─▶ E5 ─▶ E6 ─▶ E7
                       ▲     │            │            │
               S1 ─────┘     └──▶ E8 ◀── S2           ▼
                                   └──────────────▶ E9
               S3 ─────────────────▶ E4, E7
               S4 ─────────────────▶ E10 ─▶ E11
```

## Qué spike bloquea qué

| Spike | Issues | Bloquea | Qué decide |
|---|---|---|---|
| S1 Motor S3 | [0001](../issues/00-spikes/0001-crear-suite-contrato-iblobstore-y-harness-comparativo.md), [0002](../issues/00-spikes/0002-ejecutar-comparativa-seaweedfs-rustfs-y-decidir-motor.md) | E2 (0001: puerto y FileSystem para 0046; 0002: adaptador S3 de producción, issue 0047), E11, issue 0012 (imagen del blobstore) | Motor por defecto y ADR-0005 → Aceptado |
| S2 MCP | [0003](../issues/00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md), [0004](../issues/00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md) | E8; en E1, el registro de clientes OAuth (0032) y lo que lo requiere (0038, casos de clientes de 0034, 0039) | Mecanismo de registro de clientes sin DCR y soporte real de MRTR |
| S3 Android | [0005](../issues/00-spikes/0005-preparar-entorno-de-medida-s3-android-en-la-nube.md), [0006](../issues/00-spikes/0006-medir-subida-de-5-gb-con-cortes-en-android-real.md) (local) | E4 (0005: versión de `tusdotnet` para 0115; 0006: revisión de los límites de tus y staging, 0132), E7 | Tamaño de lote, restricciones, uso de UIDT |
| S4 Disco externo | [0007](../issues/00-spikes/0007-validar-propagacion-rslave-con-hot-plug-simulado-en-la-nube.md), [0008](../issues/00-spikes/0008-verificar-deteccion-de-disco-usb-en-docker-en-el-portatil-real.md) (local) | E10, issue 0012 (montaje `/media`) | Procedimiento de despliegue con `rslave` |
| S5 Takeout | [0009](../issues/00-spikes/0009-disenar-emparejamiento-takeout-con-fixtures-sinteticos.md), [0010](../issues/00-spikes/0010-validar-emparejamiento-con-un-takeout-real-de-google-fotos.md) (local) | Ninguna épica del MVP (importador en MVP+1) | Algoritmo de emparejamiento |
