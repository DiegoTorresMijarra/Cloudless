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
| <a id="q143"></a>Q143 | **Abierta** (2026-12-23, medición de 0176; reabre la condición de [Q56](05-preguntas-resueltas.md#q56)). (1) `ListChildren` de 500 hijos por ACL queda al límite: p95 154 y 140 ms frente a 150. De una petición de 94 ms, 60 son la lectura de los ancestros de los 500 hijos, que se hace dos veces (antes y después de leer las ACLs, a propósito, para detectar movimientos). Propuesta: leer el camino de la carpeta padre una vez y anteponer cada hijo, conservando la recomprobación; sin caché global. (2) La búsqueda cumple el tiempo (p95 ≤ 211 ms frente a 300), pero con 110 000 Nodos PostgreSQL elige un recorrido secuencial (15 ms) y no `ix_nodes_name_trgm` (5 ms si se fuerza), así que el criterio «el plan usa el índice» de 0176 no se cumple. Propuesta: exigir que el índice sea utilizable, no que se elija a ese volumen | ADR-0007, E5 (0140, 0176) |

Siguiente pregunta libre: **Q144**.
