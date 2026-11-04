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
10. **E9 Notificaciones**: Web Push, notificaciones locales Android, webhooks (ntfy, Telegram, genérico).
11. **E10 Export a disco externo** (servidor y PC): alcance (servidor, espacios, selección), con o sin versiones, disparo por disco y procedimiento de recuperación probado.
12. **E11 Réplica**: puerto, UI de configuración y adaptador S3 (desarrollado, sin pruebas reales en el MVP).

Fuera del MVP: Drive, OneDrive, importadores Takeout/Apple, rclone, E2E por carpeta, miniaturas de vídeo y documentos, correo.

## Preguntas abiertas
| # | Pregunta | Dónde impacta |
|---|---|---|
| ~~Q1~~ | **Resuelta**: instalación directa (APK), sin Play. Acceso a todos los archivos disponible | ADR-0010 |
| ~~Q2~~ | **Resuelta**: grupos de usuarios en el MVP; la ACE individual sobrescribe a la de grupo | ADR-0007 |
| ~~Q3~~ | **Resuelta**: cuotas por espacio y por usuario (tamaño lógico; aviso al 80 %, bloqueo al 100 %) | Storage |
| ~~Q4~~ | **Resuelta**: disparo configurable por disco; alcance (servidor, espacios o selección) y versiones configurables en cada export | ADR-0019 |
| ~~Q5~~ | **Resuelta**: solo miniaturas de imágenes en el MVP (validar soporte HEIC) | Storage, PWA |
| ~~Q6~~ | **Resuelta**: Web Push + notificaciones locales Android + webhooks (ntfy, Telegram); sin correo | ADR-0020 |
| ~~Q7~~ | **Resuelta**: por defecto 10 versiones o 90 días (lo que se cumpla antes) y papelera de 30 días; editable por espacio | Storage |
| Q8 | **Abierta (Fase 0)**: ¿qué debe contener `DeviceCloud.<Modulo>.Contracts`? Hoy son proyectos vacíos. Propuesta por defecto: DTOs de entrada/salida de los casos de uso, interfaces de fachada pública del módulo (las únicas que otro módulo puede inyectar) y eventos de dominio publicados. Sin entidades, sin puertos de salida, sin referencias a otras capas del mismo módulo. Las reglas de arquitectura ya permiten que un módulo referencie solo el `Contracts` de otro | ADR-0002, docs/modules/ |
| Q9 | **Abierta (Fase 0)**: relación entre `DeviceCloud.<Modulo>.Contracts` (contratos entre módulos) y `DeviceCloud.Contracts` en `Shared` (protocolo con clientes: manifiestos, tus, REST). Propuesta: son distintos; `Shared` no puede referenciar código de servidor | ADR-0002, ADR-0011 |
| Q10 | **Abierta (Fase 0)**: ADR-0002 lista 10 módulos (sin Notifications) y la arquitectura §2 lista 11 (con Notifications y "Admin/Settings"). Se han creado los 11, con Settings como `DeviceCloud.Settings.*`. Confirmar o ajustar el ADR con uno nuevo | ADR-0002, ADR-0020 |
| Q11 | **Abierta (Fase 0)**: adaptadores no creados todavía por quedar fuera del MVP: `Replication.GoogleDrive`, `Replication.OneDrive`, `Import.AppleExport`. Se crearán con su épica | ADR-0015, ADR-0016 |
| Q12 | **Abierta (Fase 0)**: el compose es un único `deploy/docker-compose.yml` con perfiles `seaweedfs` y `rustfs` (la arquitectura §2 sugería un fichero por motor), con servicios `blobstore-seaweedfs` / `blobstore-rustfs` y el alias de red común `blobstore`. Confirmar; además, ¿se añade Caddy/Traefik como perfil `proxy` para el modo internet (ADR-0018)? | ADR-0005, ADR-0018 |
| Q13 | **Abierta (Fase 0)**: los tests de arquitectura detectan violaciones por tipos (ArchUnitNET) y por referencias de proyecto (csproj). Con los ensamblados vacíos, la segunda comprobación es la que tiene efecto hoy. ¿Se exige además prohibir paquetes NuGet concretos por capa (p. ej. EF Core en Domain/Application) a nivel de csproj? | ADR-0002, ADR-0017 |
