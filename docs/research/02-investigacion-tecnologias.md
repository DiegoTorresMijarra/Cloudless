# 02 — Investigación de tecnologías

Hallazgos de la sesión del 2026-11-04. Cada apartado termina con una recomendación y el ADR que la recoge. Las afirmaciones sobre el estado de proyectos externos están fechadas: el especificador debe revalidarlas si pasa tiempo antes de implementar.

---

## 1. Almacenamiento compatible con S3

### Estado de MinIO
MinIO pasó la edición community a modo mantenimiento en diciembre de 2025 y archivó el repositorio el 25 de abril de 2026 (solo lectura, sin releases ni binarios oficiales). La edición gratuita actual (AIStor Free) es propietaria. **Descartado** para un proyecto nuevo.

### Comparativa

| Criterio | SeaweedFS | RustFS | Garage | Ceph RGW |
|---|---|---|---|---|
| Licencia | Apache 2.0 | Apache 2.0 | AGPL | LGPL |
| Madurez | Alta, muchos años en producción | 1.0 GA en septiembre de 2026, proyecto joven | Estable | Muy alta |
| Versionado S3 | Sí (versiones, delete markers, Object Lock) | Sí | **No** | Sí |
| Lifecycle de versiones no actuales | Sí, vía worker (implementado en 2026) | Sí, con bugs recientes en nodo único | No | Sí |
| SSE (cifrado en servidor) | SSE-S3, SSE-C, SSE-KMS | Sí (formato no portable entre motores) | No | Sí |
| Consola web | Admin UI | Sí | No | Dashboard |
| Peso para un portátil | Medio (master/volume/filer, o modo todo-en-uno) | Bajo (un binario) | Bajo | **Alto** |

### Hallazgos relevantes
- **Garage** documenta explícitamente que no soporta versionado; hay un PR en borrador sin integrar. Descartado como motor por defecto, aunque **con la decisión de versionado en el dominio (ADR-0004) volvería a ser viable** como adaptador alternativo.
- **RustFS**: su documentación de versionado indica requisitos de erasure coding y al menos cuatro discos, aunque hay despliegues en disco único funcionando. En octubre de 2026 se reportó que, en nodo único y disco único, el lifecycle seguía expirando versiones no actuales tras borrar la regla y reiniciar (corregido en un PR posterior). Señal de juventud precisamente en versionado y lifecycle.
- **SeaweedFS** cubre versionado completo, Object Lock y SSE, y su lifecycle con `NoncurrentVersionExpiration` se añadió en 2026 mediante un worker.
- **Ceph** es desproporcionado para un portátil.

### Implicación de la decisión de versionado (ADR-0004)
Al llevar el versionado al dominio con CAS, el motor S3 solo necesita **PUT, GET, HEAD, DELETE y multipart**. Esto:
- elimina la dependencia de la parte más inmadura de RustFS (versionado/lifecycle);
- permite que cualquier motor S3 (o incluso el sistema de ficheros) sea un adaptador;
- reduce la decisión SeaweedFS vs RustFS a operabilidad, rendimiento y consumo de recursos.

**Recomendación:** puerto `IBlobStore`; spike comparativo SeaweedFS vs RustFS con la misma suite de contrato (ver handoff). → [ADR-0005](../adr/0005-motor-s3-puerto-blobstore.md)

---

## 2. Versionado: motor vs dominio

| | A. Delegado al motor S3 | B. En el dominio (CAS) — **elegida** |
|---|---|---|
| Fuente de verdad de versiones | `versionId` del motor | Tablas `FileVersion` en PostgreSQL |
| Clave del objeto | Ruta legible | `blobs/{sha256[0:2]}/{sha256}` |
| Deduplicación | No | Sí, entre dispositivos y usuarios |
| Incremental | Hay que comparar contra el motor | "¿Existe el hash X?" → consulta a BD |
| Retención/papelera | Reglas de lifecycle por bucket | Lógica de la app + GC de blobs |
| Portabilidad a Drive/OneDrive | Se pierden las versiones | Las versiones son metadatos propios: se exportan igual |
| Dependencia del motor | Alta | Mínima |
| Coste | Menos código | Implementar retención, papelera y GC |

→ [ADR-0004](../adr/0004-versionado-en-dominio-cas.md)

---

## 3. Identidad y autenticación

| Opción | Ventajas | Inconvenientes |
|---|---|---|
| **OpenIddict** (embebido) | Librería .NET, sin contenedor extra; OAuth 2.1/OIDC completo; soporta .NET 10 | Hay que construir pantallas de login/consentimiento; mantener parches de seguridad (p. ej. aviso de seguridad corregido en 7.7) |
| Keycloak | Muy completo, UI de administración | Java, pesado para un portátil, otro contenedor |
| Authentik | UI moderna, flujos configurables | Otro contenedor y su BD |

Requisitos derivados:
- Tres tipos de principal: **usuario** (login interactivo en la PWA), **dispositivo** (credencial de larga duración para agentes, renovable y revocable) y **token/API key** (scripts e IA, con scopes).
- El servidor MCP actúa como **resource server OAuth**. La especificación MCP 2026-07-28 endurece la autorización y **depreca el Dynamic Client Registration**: los clientes MCP deberán registrarse previamente o mediante metadatos de cliente. Hay que validar esto en el spike de MCP.

**Recomendación:** puerto `IIdentityProvider`; adaptador por defecto OpenIddict embebido; Keycloak/Authentik como adaptador futuro vía OIDC estándar. → [ADR-0008](../adr/0008-identidad-puerto-openiddict.md)

---

## 4. Autorización (árbol + ACL)

Opciones evaluadas:
- **ACL propia en PostgreSQL** con herencia + override por nodo, resuelta con consulta recursiva o *closure table* de ancestros.
- **OpenFGA / estilo Zanzibar**: muy potente, pero otro servicio que operar; excesivo para una familia.
- **Políticas IAM del motor S3**: no expresan el árbol lógico (con CAS el motor ni siquiera conoce las rutas).

**Recomendación:** motor de autorización propio en el dominio, con un modelo sencillo y testeable (ver arquitectura §4). Puerto `IAuthorizationService` para poder cambiar a OpenFGA si un día hiciera falta. → [ADR-0007](../adr/0007-modelo-autorizacion-arbol-acl.md)

---

## 5. MCP en .NET

- **SDK oficial C#**: paquetes `ModelContextProtocol.Core`, `ModelContextProtocol` y `ModelContextProtocol.AspNetCore` (este último para Streamable HTTP). La v2 está alineada con la spec 2026-07-28 e incluye una extensión opcional de Tasks para herramientas de larga duración.
- La integración ASP.NET Core permite usar `[Authorize]` en tools, prompts y resources; `MapMcp()` va después de `UseAuthentication()`/`UseAuthorization()`. El modo con estado de Streamable HTTP queda marcado como obsoleto, solo para clientes antiguos.
- **Spec 2026-07-28**: núcleo sin estado (sin handshake `initialize` ni sesiones); la elicitación iniciada por el servidor se sustituye por **Multi Round-Trip Requests (MRTR)**: el servidor devuelve un resultado `input_required` y el cliente reintenta con la respuesta. Las cabeceras `Mcp-Method` y `Mcp-Name` permiten autorizar/enrutar en el gateway. Se deprecan Roots, Sampling, Logging, el transporte HTTP+SSE y el Dynamic Client Registration.
- **Anotaciones de herramientas** (`readOnlyHint`, `destructiveHint`, `idempotentHint`): los clientes las usan para pedir confirmación.

### Confirmación humana de acciones destructivas
No basta con `destructiveHint` (depende del cliente). Diseño propuesto, en dos capas:
1. **MRTR**: la tool destructiva devuelve `input_required` con una solicitud de confirmación; el cliente la muestra al humano y reintenta.
2. **Aprobación fuera de banda** (para clientes que no soporten MRTR o para agentes desatendidos): la tool crea una *solicitud de aprobación* pendiente, visible en la PWA (y notificable). La operación solo se ejecuta tras aprobarla un humano con permisos. El token de confirmación es de un solo uso, firmado y ligado a los parámetros exactos.

Además, los nombres de ficheros mostrados en la confirmación se tratan como datos no confiables (escapados y truncados) para evitar inyecciones de prompt.

**Recomendación:** MCP como **adaptador de entrada** que llama a los mismos casos de uso que la API REST, con el mismo motor de autorización. → [ADR-0009](../adr/0009-servidor-mcp.md)

---

## 6. Agente Android (Capacitor + Kotlin)

### Acceso a ficheros
- Capacitor 8 apunta a Android 16 (API 36); desde el 31 de agosto de 2026 Google Play exige ese target. El almacenamiento acotado (*scoped storage*) es obligatorio.
- **SAF** (`ACTION_OPEN_DOCUMENT_TREE` + `takePersistableUriPermission`): el usuario elige carpetas y la app conserva el acceso. Encaja con "seleccionar carpetas a subir". Los permisos persistidos tienen un número limitado por app y el usuario puede revocarlos.
- **`MANAGE_EXTERNAL_STORAGE`**: Google Play lo permite para apps de backup y restauración que necesiten acceder automáticamente a varios directorios, sujeto a revisión manual. Útil si se quiere "todo el almacenamiento".
- **Fotos y vídeos**: `READ_MEDIA_IMAGES/VIDEO` está restringido por política de Play a apps cuyo propósito principal lo requiera. Alternativa: MediaStore + SAF.
- Si la app **no se publica en Play** (sideload/uso familiar), las restricciones de política no aplican, aunque las del sistema sí.

**Propuesta:** SAF como mecanismo por defecto; `MANAGE_EXTERNAL_STORAGE` como opción avanzada; MediaStore para la cámara.

### Ejecución en segundo plano
- WorkManager: trabajos periódicos con **mínimo de 15 minutos**; no son temporizadores exactos (el sistema decide según batería, red y uso).
- Un worker normal tiene unos 10 minutos. Para subidas largas se pasa a **servicio en primer plano** con tipo `dataSync` (obligatorio declararlo desde Android 14).
- **Android 15+**: los servicios `dataSync` pueden ejecutarse como máximo **6 horas cada 24 h**; al agotarse se lanza `onTimeout` y no se pueden reiniciar desde segundo plano.
- Alternativa a evaluar: **User-Initiated Data Transfer jobs** (Android 14+) para la primera copia grande lanzada manualmente.
- Plugins existentes (`@capgo/capacitor-background-task`, `@capawesome/capacitor-background-task`) sirven para tareas periódicas cortas, **no** para un motor de backup. → hay que escribir un **plugin Kotlin propio**.

### Arquitectura del agente
El motor de backup (escaneo, índice SQLite, hashing, subida tus) vive **en Kotlin**, no en el WebView: así funciona con la app cerrada. Angular solo configura jobs y muestra estado a través del puente del plugin.

→ [ADR-0010](../adr/0010-agente-android-capacitor.md)

---

## 7. Agente PC (.NET Worker Service)
- `Microsoft.Extensions.Hosting` con `UseWindowsService()` / `UseSystemd()`: un mismo binario para servicio de Windows y unidad systemd.
- Detección de cambios: `FileSystemWatcher` como acelerador + **escaneo programado** como fuente de verdad (FSW pierde eventos en desbordamientos, discos de red y tras reinicios).
- Reutiliza la librería compartida del cliente .NET (protocolo, manifiestos, cliente tus).
- Empaquetado: MSI/winget en Windows; `.deb`/`.rpm` o binario + unidad systemd en Linux.
- Configuración desde la PWA: el agente consulta su configuración al servidor (pull), no expone puertos.

→ [ADR-0011](../adr/0011-agente-pc-worker-service.md) (sustituido por [ADR-0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), 2026-11-24)

---

## 8. Subidas resumibles
- Una subida con un único `PUT` es frágil en móvil para ficheros grandes.
- **tus** es un protocolo abierto de subidas resumibles; `tusdotnet` lo implementa en .NET y hay clientes para Android (`tus-android-client`/`tus-java-client`), JS y .NET.
- Patrón recomendado: tus en el servidor → al completar, el servidor **verifica el SHA-256** y escribe el blob en el motor (o usa multipart S3 por debajo). El cliente nunca habla directamente con el motor S3, lo que mantiene el motor oculto y la autorización centralizada.
- Alternativa descartada para el MVP: URLs presignadas de S3 multipart (expone el motor y complica la verificación de hash).

→ [ADR-0012](../adr/0012-protocolo-subida-tus.md)

---

## 9. Nubes externas

### Google
- **Google Fotos API**: desde el 31 de marzo de 2025 la Library API solo da acceso a contenido creado por la propia app; para leer la biblioteca hay que usar el **Picker API** (selección manual del usuario). Inviable como backup automático de Google Fotos.
- **Data Portability API**: disponible para usuarios del EEE, Reino Unido y Suiza, pero según la investigación disponible **no expone Google Fotos**. A revalidar en un spike.
- **Takeout**: vía oficial para la biblioteca completa. Exporta ZIPs (hasta 50 GB) con los metadatos en JSON separados de cada foto (y a veces en ZIPs distintos). Permite **exportaciones programadas** de Google Fotos.
- **Google Drive API**: acceso completo. Viable como destino de réplica y como origen/destino de import/export.

**Propuesta:** importador de Takeout que procesa los ZIPs (subidos por el usuario o dejados en una carpeta vigilada), une cada foto con su JSON y restaura fechas/ubicación. Adaptador Drive para réplica e import/export.

### Apple
- No hay API pública oficial de iCloud Drive/Fotos para terceros.
- **rclone** tiene un backend `iclouddrive` que cubre iCloud Drive y, como servicio `photos`, iCloud Fotos en solo lectura; requiere usuario/contraseña de Apple + 2FA (no acepta contraseñas de aplicación) y desactivar la Protección Avanzada de Datos. Frágil y con implicaciones de seguridad (credenciales de Apple en el servidor).
- **Vías elegidas:** (1) importar la exportación de privacy.apple.com y (2) el agente de Windows lee la carpeta local de iCloud para Windows como un origen más. rclone/iCloud queda como adaptador **experimental** fuera del MVP.

### OneDrive
- **Microsoft Graph** cubre subida (sesiones resumibles), descarga y delta. Viable para réplica e import/export.

### rclone como adaptador genérico
Ejecutar rclone como *sidecar* (`rclone rcd`, API remota) daría acceso a más de 70 backends con un único adaptador. Inconvenientes: otro binario, gestión de credenciales en su configuración y semántica distinta (sync de ficheros, no versiones). **Propuesta:** adaptadores nativos para S3, Drive y OneDrive; un `RcloneReplicationTarget` opcional para el resto.

→ [ADR-0015](../adr/0015-replica-nube-externa.md), [ADR-0016](../adr/0016-import-export-nubes.md)

---

## 10. Testing
- **Testcontainers for .NET**: PostgreSQL, SeaweedFS/RustFS, OpenIddict (en el propio host), fakes de nubes.
- **DinD en CI** (GitHub Actions con servicio Docker o runner con socket) para la suite de integración.
- **Tests de contrato por puerto**: una suite abstracta por puerto (`BlobStoreContractTests`, `ReplicationTargetContractTests`…) que todos los adaptadores deben pasar. Así el spike SeaweedFS vs RustFS se hace con la misma batería.
- **E2E**: Playwright contra la PWA servida por el backend en contenedores.
- **Android**: tests unitarios Kotlin del motor + instrumentados contra un servidor en contenedor.
- **Fakes de nubes**: emuladores locales de S3 (el propio motor), y servidores fake HTTP para Drive/Graph basados en contratos grabados.

→ [ADR-0017](../adr/0017-estrategia-testing.md)

---

## Fuentes

- [MinIO's community edition is archived. What still runs in 2026 — Storm Developments](https://stormdevelopments.ca/blog/minio-s-community-edition-is-archived-what-still-runs-in-2026/)
- [MinIO Alternatives 2026 — Tech Insider](https://tech-insider.org/minio-alternatives-2026/)
- [Garage — S3 compatibility status](https://git.deuxfleurs.fr/Deuxfleurs/garage/raw/commit/3ce7698fe08f37b585b6a18fd0cc04cb15bb6267/doc/book/reference-manual/s3-compatibility.md)
- [Garage — Issue #166: Support S3 versioning](https://git.deuxfleurs.fr/Deuxfleurs/garage/issues/166)
- [RustFS — Bucket and Object Versioning](https://docs.rustfs.com/features/versioning)
- [RustFS 1.0 reaches GA — Linuxiac](https://linuxiac.com/rustfs-1-0-s3-compatible-object-storage-reaches-ga/)
- [RustFS issue #8620 — Lifecycle keeps expiring noncurrent versions after rule deleted](https://github.com/rustfs/rustfs/issues/8620)
- [SeaweedFS — S3 API FAQ](https://gitea.mediatoday.ru/viaprog/seaweedfs/wiki/S3-API-FAQ)
- [SeaweedFS — Amazon S3 API](https://gitea.mediatoday.ru/viaprog/seaweedfs/wiki/Amazon-S3-API)
- [SeaweedFS — S3 Lifecycle vs Volume TTL](https://gitea.mediatoday.ru/viaprog/seaweedfs/wiki/S3-Lifecycle-vs-Volume-TTL)
- [Announcing v2.0 of the official MCP C# SDK — .NET Blog](https://devblogs.microsoft.com/dotnet/announcing-v20-of-the-official-mcp-csharp-sdk/)
- [HttpMcpServerBuilderExtensions — MCP C# SDK docs](https://csharp.sdk.modelcontextprotocol.io/v2/api/Microsoft.Extensions.DependencyInjection.HttpMcpServerBuilderExtensions.html)
- [The 2026-07-28 Specification — MCP Blog](https://blog.modelcontextprotocol.io/posts/2026-07-28/)
- [MCP 2026-07-28 Key Changes](https://modelcontextprotocol.io/specification/2026-07-28/changelog)
- [MCP went stateless — WorkOS](https://workos.com/blog/mcp-stateless-spec-2026-07-28)
- [OpenIddict 7.7.0 release notes](https://github.com/openiddict/openiddict-core/releases/tag/7.7.0)
- [Migrate to OpenIddict 7.0](https://documentation.openiddict.com/guides/migration/60-to-70)
- [Android scoped storage in Capacitor apps — Capawesome](https://capawesome.io/docs/blog/android-scoped-storage-in-capacitor-apps/)
- [Android scoped storage in Capacitor apps — Capgo](https://capgo.app/blog/android-scoped-storage-in-capacitor-apps/)
- [Use of All files access (MANAGE_EXTERNAL_STORAGE) — Google Play Console Help](https://support.google.com/googleplay/android-developer/answer/10467955)
- [Foreground service timeouts — Android Developers](https://developer.android.com/develop/background-work/services/fg-service-timeout)
- [@capgo/capacitor-background-task](https://www.pkgstats.com/pkg:@capgo/capacitor-background-task)
- [tusdotnet.Stores.S3 — NuGet](https://www-1.nuget.org/packages/tusdotnet.Stores.S3)
- [Updates to the Google Photos APIs — Google for Developers](https://developers.google.com/photos/support/updates)
- [Google Photos Picker API launch and Library API updates — Google Developers Blog](https://developers.googleblog.com/google-photos-picker-api-launch-and-library-api-updates/)
- [Ownpace PR #1313 — Data Portability API scope and Google Photos](https://github.com/Robbes/Ownpace/pull/1313)
- [How to download your Google data — Google Account Help](https://support.google.com/accounts/answer/3024190?hl=en)
- [rclone — iCloud Drive](https://rclone.org/iclouddrive/)
