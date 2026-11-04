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
| Q14 | **Abierta (Fase 0, contradicción)**: la [arquitectura §5.6](03-arquitectura-propuesta.md#56-export-a-disco-externo-recuperación-ante-fallo-del-servidor) dice que `.devicecloud-target.json` se escribe "en su raíz" (la del disco) y [ADR-0019](../adr/0019-export-disco-externo.md) lo sitúa dentro de `DeviceCloud-Export/`. Se aplicó el ADR, que va antes en el orden de fuentes. Propuesta: confirmar y corregir el texto de la arquitectura | ADR-0019, E10 |
| Q15 | **Abierta (E1)**: la política de contraseñas decidida (mínimo 8 caracteres con mayúsculas, minúsculas, números y símbolos; bloqueo fijo tras 5 fallos) es más débil que las recomendaciones actuales de NIST SP 800-63B (longitud mínima mayor, sin reglas de composición, comprobación contra contraseñas comunes o filtradas). Si el servidor se expone a Internet (perfil 3 de ADR-0018) sin segundo factor, conviene revisarla. Propuesta por defecto: mantener la decisión en E1 y revisarla antes de la primera exposición a Internet o al añadir segundo factor | E1 (0016, 0018), ADR-0018 |
| Q16 | **Abierta (E1)**: E1 implementa el registro **manual** de clientes OAuth (públicos, PKCE, consentimiento) solo por el `superadmin`, sin DCR. El spike S2 (0003, 0004) puede concluir que los clientes MCP reales necesitan otro mecanismo (p. ej. Client ID Metadata Documents). Propuesta: revisar el issue 0032 con la conclusión de S2 antes de implementarlo; confirmar también si un `admin` debe poder registrar clientes | ADR-0008, ADR-0009, E1 (0032, 0038), E8 |
| Q17 | **Abierta (E1)**: el módulo Settings (`ISettingsRepository`) no tiene épica en el handoff y E1 necesita ajustes configurables (duraciones de tokens y sesiones, bloqueo). Propuesta: Identity los lee con su puerto `IIdentitySettings` desde configuración (variables de entorno) y la edición desde la PWA se especifica junto a la administración de E5 | Settings, E1 (0019), E5 |
| Q18 | **Abierta (E1)**: la [arquitectura §2](03-arquitectura-propuesta.md#2-módulos-monolito-modular) asigna "dispositivos" tanto a Identity como a Backup. Propuesta: Identity es dueño del Dispositivo como principal (vinculación, credencial, revocación); Backup guarda los Jobs y Ejecuciones referenciando `DeviceId`; el `DeviceRoot` es un Nodo de Storage creado al recibir `DeviceLinked` (E2/E4) | Identity, Backup, Storage |
| Q19 | **Abierta (E1)**: sin `AdminAssignment` (E3), ¿qué gestiona un `admin` en E1? Propuesta: todos los usuarios con rol `user` (alta, invitación, restablecimiento, desbloqueo, desactivación, sus Dispositivos y Tokens), sin cambiar roles ni tocar admins ni superadmins; E3 lo restringe a los usuarios asignados sin cambiar los contratos REST | ADR-0007, E1 (0016, 0026), E3 |
| Q20 | **Abierta (E1)**: ¿puede haber más de un `superadmin`? Propuesta: sí, solo un superadmin puede promover a otro, y siempre debe quedar al menos uno activo (nadie puede degradarse ni desactivarse a sí mismo) | ADR-0007, E1 (0026, 0033) |
| Q21 | **Abierta (E1)**: .NET 10 no incluye Argon2id; hace falta una dependencia NuGet no recogida en los ADRs. Propuesta: `Konscious.Security.Cryptography.Argon2` (MIT, mantenida), con parámetros m = 64 MiB, t = 3, p = 1 configurables | ADR-0003, E1 (0018) |
| Q22 | **Abierta (E1)**: la PWA necesita una biblioteca cliente OIDC (Authorization Code + PKCE, refresh rotatorio) no recogida en los ADRs. Propuesta: `angular-auth-oidc-client` (certificada por OpenID Foundation); alternativa: implementación propia mínima | ADR-0003, E1 (0035) |
| Q23 | **Abierta (E1)**: con el asistente de primer arranque, cualquiera que alcance el servidor antes que el usuario puede crear el superadmin. Propuesta: en E1 no se añade nada más que documentarlo (completar el asistente en la LAN antes de exponer); opción: código de instalación de un solo uso impreso en los logs del contenedor y exigido por el asistente | ADR-0018, E1 (0021) |
| Q24 | **Abierta (E1)**: los scopes de un Token apuntan a Nodos que no existen hasta E2 y la acción `token.issue` sobre esos Nodos se evalúa en E3. Propuesta: en E1 cualquier usuario con sesión interactiva emite Tokens para sí mismo y solo se valida el formato de `scopeNodeIds`; E3 añade la comprobación de `token.issue` por Nodo en la emisión (los permisos efectivos ya son la intersección con el usuario en cada uso) | ADR-0007, E1 (0030), E2, E3 |
| Q25 | **Abierta (E1)**: ¿cómo se expresan los scopes de Nodos y acciones en los tokens OAuth de clientes MCP? E1 solo define los scopes `openid`, `profile`, `offline_access` y `dc.api` (permisos del usuario). Propuesta: decidir en E8 con el resultado de S2 (scopes por acción tipo `dc.read` y restricción por Nodo elegida en el consentimiento, o exigir un Token opaco) | ADR-0008, ADR-0009, E8 |
| Q26 | **Abierta (E1, discrepancia)**: ADR-0009 incluye en el catálogo MCP las tools `manage_user`, `set_acl` e `issue_token`, pero el usuario ha decidido que los Tokens nunca incluyen `share`, `admin` ni `token.issue`, y en E1 los Tokens no pueden usar los endpoints de gestión de identidad. Propuesta: en E8, esas tools solo están disponibles para clientes OAuth con sesión delegada de un usuario (nunca para Tokens opacos) y siempre con confirmación humana; si no, retirarlas del catálogo con un ADR nuevo | ADR-0009, E1 (0030), E8 |
| Q27 | **Abierta (E1)**: no existe mecanismo común de eventos de dominio en proceso (ni proyecto compartido para su abstracción). Propuesta: en E1 cada evento se define en `Identity.Contracts` y se publica tras el commit con el puerto `IIdentityEventPublisher` (sin consumidores externos todavía); el mecanismo común (y un posible outbox) se decide en E2, cuando aparezca el primer consumidor entre módulos | ADR-0002, E1, E2 |
| Q28 | **Abierta (E1)**: las claves de firma y cifrado de OpenIddict y el anillo de Data Protection se generan en el primer arranque y se guardan en PostgreSQL. Eso hace que el dump de BD del export DR (ADR-0019) contenga claves capaces de firmar tokens. Propuesta: aceptarlo en E1 y decidir en E10 si el dump excluye o cifra esas tablas | ADR-0008, ADR-0014, ADR-0019, E10 |
| Q29 | **Abierta (E1, orden de épicas)**: ADR-0019 define el export a disco como un destino `LocalDisk` del puerto `IReplicationTarget` de ADR-0015, pero E10 (export) va antes que E11 (réplica). Propuesta: E10 define el puerto `IReplicationTarget`, `ReplicationBinding` y `ReplicaState` mínimos y el adaptador `LocalDisk`; E11 añade el adaptador S3 y la UI genérica | ADR-0015, ADR-0019, E10, E11 |
| Q30 | **Abierta (E1)**: el login con Authorization Code usa una cookie de autorización, por lo que la PWA y la API deben compartir origen. El issue 0014 sirve la PWA con nginx de forma provisional. Propuesta: desde E1 el Host sirve la salida de `ng build` (mismo origen, CSP propia); el contenedor nginx de 0014 queda solo como alternativa de pruebas | ADR-0003, ADR-0018, E0 (0014), E1 (0035) |
| Q31 | **Abierta (E1)**: E1 usa términos que no están en el [glosario](01-glosario.md): Sesión, Familia de refresh tokens, Invitación, Código de vinculación y Cliente OAuth (definidos en [docs/modules/identity.md](../modules/identity.md#términos-del-módulo)). Propuesta: añadirlos al glosario en la sección de identidad | Glosario |
