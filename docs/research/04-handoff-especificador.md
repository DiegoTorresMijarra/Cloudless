# 04 — Handoff al agente especificador

## Qué tienes que producir
1. **Estructura del repositorio y solución** según [arquitectura §2](03-arquitectura-propuesta.md#2-módulos-monolito-modular).
2. **Documentación técnica** por módulo: responsabilidades, puertos, casos de uso, contratos de API.
3. **Backlog de issues** en markdown agnóstico (`issues/NNNN-titulo.md`) con: épica, descripción, criterios de aceptación (Gherkin cuando aplique), ADRs relacionados, dependencias y tamaño estimado (S/M/L).
4. No reabras decisiones `Aceptado`/`Propuesto` sin anotarlo como pregunta abierta en el issue.

## Fuentes de verdad
- Requisitos y decisiones del usuario: [00-contexto-y-requisitos.md](00-contexto-y-requisitos.md).
- Vocabulario: [01-glosario.md](01-glosario.md). Úsalo en código e issues.
- Decisiones: [`../adr/`](../adr/).

## Spikes previos (primeros issues)
| Spike | Objetivo | Resultado esperado |
|---|---|---|
| **S1 — Motor S3** | SeaweedFS vs RustFS con la suite de contrato de `IBlobStore` y los criterios de [ADR-0005](../adr/0005-motor-s3-puerto-blobstore.md) | Tabla comparativa y ADR-0005 → `Aceptado` |
| **S2 — MCP** | Servidor MCP mínimo con SDK v2, OAuth con OpenIddict, una tool destructiva con MRTR y con aprobación fuera de banda; probar con 2 clientes MCP reales | Confirmar flujo de registro de clientes sin DCR y soporte real de MRTR |
| **S3 — Android** | Plugin Capacitor Kotlin: SAF + WorkManager + tus subiendo 5 GB con cortes de red; medir con límites de FGS de Android 15+ | Viabilidad y parámetros (tamaño de lote, restricciones) |
| **S4 — Disco externo en Docker** | Detección en caliente de un disco USB en el contenedor (propagación `rslave`) en el portátil real | Procedimiento de despliegue documentado |
| **S5 — Takeout** | Importar un Takeout real de Google Fotos (multi-ZIP) emparejando JSON y fotos | Algoritmo de emparejamiento y casos límite |

## Épicas sugeridas y orden (MVP)
1. **E0 Fundaciones**: solución, CI con DinD, tests de arquitectura, docker compose, observabilidad.
2. **E1 Identidad**: OpenIddict, usuarios, roles, login PWA, vinculación de dispositivos, tokens con scopes.
3. **E2 Almacenamiento**: espacios, árbol, `IBlobStore`, versiones, papelera, retención (por defecto 10 versiones/90 días, papelera 30 días), GC, cuotas por espacio y por usuario, miniaturas de imágenes.
4. **E3 Autorización**: grupos de usuarios, ACL heredable (usuario y grupo), admin delegado, auditoría.
5. **E4 Ingesta y protocolo de backup**: manifiestos, tus, verificación de hash.
6. **E5 PWA**: explorador, versiones, papelera, administración por rol, jobs.
7. **E6 Agente PC**: Worker Service, jobs, instaladores.
8. **E7 App Android**: Capacitor + plugin Kotlin, APK firmado y actualización desde el servidor.
9. **E8 MCP**: tools, scopes, MRTR, aprobaciones.
10. **E9 Notificaciones**: Web Push, notificaciones locales Android, webhooks (ntfy, Telegram, genérico). Especificada el 2026-11-11 **sin Telegram** ([ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md)).
11. **E10 Export a disco externo** (servidor y PC): alcance (servidor, espacios, selección), con o sin versiones, disparo por disco y procedimiento de recuperación probado.
12. **E11 Réplica**: puerto, UI de configuración y adaptador S3 (desarrollado, sin pruebas reales en el MVP). Especificada el 2026-11-23 con cifrado obligatorio y kit de recuperación ([ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) a [ADR-0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md)).

Fuera del MVP: Drive, OneDrive, importadores Takeout/Apple, rclone, E2E por carpeta, miniaturas de vídeo y documentos, correo y **borrado definitivo de usuarios** (decisión del usuario en Q42: en el MVP los usuarios solo se desactivan; puede retomarse más adelante partiendo de la propuesta descartada de los issues 0070 y 0072, que se conserva en el historial de git del PR #3).

## Preguntas abiertas
Solo las preguntas **no resueltas**. Las resueltas se mueven a [05-preguntas-resueltas.md](05-preguntas-resueltas.md), donde se consultan por id (`05-preguntas-resueltas.md#qNN`). Cada fila empieza por `<a id="qNN"></a>` para poder enlazarla por id.

| # | Pregunta | Dónde impacta |
|---|---|---|
| <a id="q134"></a>Q134 | **Abierta** (2026-11-24, decisiones del usuario D7 y D8 de la [auditoría de coherencia](../coherencia/2026-11-24-proyecto.md#tabla-de-decisiones)). **Ampliación del catálogo MCP.** [00-contexto](00-contexto-y-requisitos.md#mcp--ia) pide que la IA pueda hacer «todo lo que un usuario (user/admin/superadmin) pueda hacer»; el catálogo de E8 ([mcp.md](../modules/mcp.md), 29 tools) es más estrecho. Decisión del usuario: **se amplía el catálogo** (D7), en una **épica nueva, E12 «Ampliación del catálogo MCP»**, posterior a E11 y **fuera del MVP** (D8). Candidatas: `empty_trash`, política de versionado, cuotas, Espacios, grupos, descargas y revocar Tokens. **E8 no cambia** y se implementa tal como está. Queda abierta hasta especificar E12: qué operaciones entran, cuáles son destructivas (MRTR o aprobación) y cuáles sensibles (solo aprobación, [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)), y sus límites | E12 (nueva, [roadmap](../roadmap.md)), [mcp.md](../modules/mcp.md), [approvals.md](../modules/approvals.md), [00-contexto](00-contexto-y-requisitos.md#mcp--ia) (nota del 2026-11-24) |
| <a id="q144"></a>Q144 | **Abierta** (2026-12-24, hallazgo de la prueba de propiedades de E6). **Un fichero con fecha más antigua no pasa a ser la Versión actual en un backup.** La Versión actual es la de `SourceMTime` mayor ([storage.md §2.4](../modules/storage.md)); el backup mantiene esa regla (Q89). Si en el equipo se sustituye un fichero por otro **más antiguo** (renombrar uno antiguo encima, o descomprimir una copia vieja), el contenido nuevo se guarda como Versión, pero la PWA y la restauración siguen tomando como actual el anterior. No se pierde nada, pero el resultado sorprende. Opciones: (a) dejarlo así; (b) que el agente avise en la Ejecución; (c) que en un origen de un solo Dispositivo mande lo que hay en el equipo. **Propuesta: (a) en E6**, y decidir (c) aparte, porque cambia una regla de E2 | E2 ([storage.md](../modules/storage.md)), E4 (Ingest), E6 ([agente-pc.md](../modules/agente-pc.md)), E7 |
| <a id="q145"></a>Q145 | **Abierta** (2026-12-24, revisión final de E6). **Una restauración interrumpida no caduca.** Si muere el proceso que pidió un `restore`, el agente la termina al volver a arrancar ([agente-pc.md §9](../modules/agente-pc.md)), aunque hayan pasado semanas. Con `--in-place --overwrite` aparta a la papelera los ficheros editados desde entonces: no se pierden, pero sorprende. Opciones: (a) dejarlo así; (b) cancelarla, con aviso, si tiene más de 24 h. **Propuesta: (b)** | E6 ([agente-pc.md](../modules/agente-pc.md)) |
| <a id="q146"></a>Q146 | **Abierta** (2026-12-24, issue 0181). **El «límite general de la API» no existe.** [backup.md §15.3](../modules/backup.md) dice que consultar el catálogo del agente cuenta en ese límite, pero el servidor solo tiene límites por operación. La consulta exige sesión y es barata. Opciones: (a) quitar la frase; (b) crear un límite general por sesión, para toda la API. **Propuesta: (a)** y valorar (b) en la épica de seguridad | E6 ([backup.md](../modules/backup.md)), E10 |
| <a id="q150"></a>Q150 | **Abierta** (2026-12-30, revisión de 0032). **Recordar el consentimiento de un cliente que vuelve a `http://127.0.0.1` o `http://localhost`.** El issue 0032 e [identity.md §6.4 y §15.2](../modules/identity.md) dicen que la aprobación se recuerda por usuario y cliente. En *loopback* con cualquier puerto, el servidor no puede saber qué programa del equipo recibe el código, y [RFC 8252 §8.6](https://www.rfc-editor.org/rfc/rfc8252#section-8.6) desaconseja aprobar esas peticiones sin preguntar. Opciones: (a) preguntar siempre en *loopback* y recordar solo con `https`; (b) recordar siempre y documentar el riesgo. **Decisión provisional del agente, ya implementada: (a)**. Cuesta un clic en cada autorización nueva y no afecta a la renovación de los tokens. Con (a), 0260 tiene que aplicar la misma regla a la concesión recordada | E1 ([identity.md](../modules/identity.md)), E8 (0260, 0293) |
| <a id="q151"></a>Q151 | **Abierta** (2026-12-30, revisión de 0300). **Quedan casos de uso que pierden la auditoría y los eventos si la petición se corta justo tras guardar.** Guardan el cambio y después auditan y publican con el token de cancelación de la petición. E8 corrige los que ejecutan las aprobaciones (papelera, Versiones, mover, Jobs y cancelar una Ejecución). Quedan, encontrados con una búsqueda no exhaustiva: en Storage, crear una carpeta, crear, actualizar y cambiar de dueño un Espacio, y reconciliar los Espacios personales; en Backup, abrir y completar una Ejecución, replanificar, enviar lotes del manifiesto, cerrar el plan, y confirmar, rechazar o caducar borrados pendientes. Opciones: (a) un issue aparte que los corrija y añada una regla o un test común; (b) corregir cada uno cuando se toque. **Propuesta: (a)**, empezando por los borrados pendientes y los Espacios | E2 ([storage.md](../modules/storage.md)), E4 y E6 ([backup.md](../modules/backup.md)) |
| <a id="q153"></a>Q153 | **Abierta** (2026-12-30, revisión de 0289). **Cambiar el nombre visible de un usuario no deja auditoría.** `UpdateUserProfile` (E1) guarda el cambio sin auditarlo ni publicar un evento, y el catálogo de [identity.md §8](../modules/identity.md) no tiene una acción para ello. Con 0289 una IA puede pedir ese cambio: la solicitud, quién la aprobó y su resultado sí quedan auditados por Approvals, pero no hay una entrada de Identity sobre el usuario cambiado, y un cambio hecho a mano por un admin no deja ninguna. Opciones: (a) una acción nueva `identity.user.profile_updated`, con quién la hizo y sin el nombre anterior ni el nuevo; (b) dejarlo sin auditar. Decisión provisional en E8: (b), sin cambios en E1. **Propuesta: (a)**, en un issue aparte | E1 ([identity.md](../modules/identity.md)), E8 (0289) |

Siguiente pregunta libre: **Q154**.
