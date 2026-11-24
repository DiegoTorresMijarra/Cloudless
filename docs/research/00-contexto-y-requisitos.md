# 00 — Contexto y requisitos

## Visión

Aplicación que actúa como "nube del dispositivo": los móviles y PCs de la familia hacen copias de seguridad incrementales y programadas contra un servidor doméstico (almacén local), desde el que se puede navegar, descargar y restaurar versiones. Opcionalmente, el servidor replica a una nube externa. Todo es gestionable por IA vía MCP.

Flujo de datos (enfoque híbrido):

```
Móviles / PCs ──backup──▶ Servidor casero (almacén local, fuente de verdad) ──réplica opcional──▶ Nube externa (S3, Drive, OneDrive…)
        ▲                          │
        └──navegar/descargar───────┘
```

## Requisitos iniciales (del usuario)

1. Arquitectura hexagonal; aplicación modular e independiente de los entornos de ejecución.
2. Desktop compatible con Linux y Windows.
3. Lenguaje .NET (inicialmente con Blazor; **sustituido por Angular PWA en el frontal**, ver decisiones).
4. MCP first, preparado para ser gestionado por IA.
5. Sistema de carpetas y dispositivos en árbol con permisos por dispositivo, usuario y token/API key.
6. No picar todo de cero: usar almacenamiento tipo MinIO compatible con S3 (MinIO community ya no está mantenido).
7. Copia de seguridad programable en el móvil, seleccionando carpetas, rutas o archivos concretos.
8. Copia incremental: no se suben archivos ya subidos salvo que cambie su hash.
9. Versionado de objetos.
10. Enfoque híbrido: dispositivos → servidor → nube externa opcional (de ahí el hexagonal).
11. Super admin con control total: archivos, configuración, espacios, usuarios.
12. Tests completos, con Docker-in-Docker para integraciones.
13. Importar/exportar y compatibilidad con Apple, Google y OneDrive.
14. Opción para gestionar las copias de Google (aclarado: importar/exportar vía Google Fotos/Takeout).
15. **(Añadido durante la sesión)** Exportar a otra unidad conectada al PC o al propio servidor (p. ej. un disco duro externo) para conservar los archivos si el servidor muere. → [ADR-0019](../adr/0019-export-disco-externo.md)

## Decisiones de la entrevista

### Topología
| Tema | Decisión |
|---|---|
| Servidor | Portátil NAS casero, desplegado en Docker |
| App desktop | Cliente de backup + administración |
| Flujo | Backup unidireccional dispositivo → servidor; navegar y descargar desde cualquier dispositivo. No hay sync bidireccional |
| Acceso externo | Configurable: solo LAN, VPN (Tailscale/WireGuard) o internet con dominio + proxy inverso |

### Stack
| Tema | Decisión |
|---|---|
| Backend | .NET 10 (LTS), arquitectura hexagonal. **Blazor queda fuera** |
| Frontal | PWA Angular. Panel de administración visible **por rol** desde cualquier dispositivo |
| Backup móvil | Capacitor (misma app Angular empaquetada) + plugin nativo Kotlin con WorkManager |
| Distribución Android | Instalación directa (APK firmado), sin Google Play |
| Backup PC | Agente headless .NET Worker Service (servicio Windows / systemd), configurado desde la PWA |

> **Nota (2026-11-24)**: el agente PC ya no es un servicio del sistema: en la entrevista de E6 el usuario decidió que sea un **proceso del usuario** (tarea programada oculta en Windows, `systemd --user` en Linux), con CLI y sin UI ni puerto local ([ADR-0031](../adr/0031-agente-pc-como-proceso-del-usuario.md), que sustituye a ADR-0011). Sigue configurándose desde la PWA.

### Usuarios y permisos
| Tema | Decisión |
|---|---|
| Escala | Familiar (pocos usuarios), una instancia |
| Grupos | Grupos de usuarios (p. ej. "Familia") asignables en las ACL, en el MVP |
| Cuotas | Por espacio y por usuario |
| Roles | **superadmin**: todo, incluida configuración global, nubes y archivos de todos. **admin**: gestiona los usuarios y espacios que tiene asignados. **user** |
| Herencia | Los permisos se heredan a subcarpetas y se pueden sobrescribir |
| Acciones | Leer/listar/descargar · Escribir/subir/modificar · Borrar/restaurar versiones · Compartir/administrar nodo · Mover/renombrar · Ver historial de versiones · Gestionar jobs de backup · Generar tokens/API keys |
| Autenticación | Detrás de un puerto hexagonal: IdP embebido por defecto, externo enchufable |

> **Nota (2026-11-04)**: la política de contraseñas acordada en la entrevista de E1 (mínimo 8 caracteres con mayúsculas, minúsculas, números y símbolos) la sustituyó el usuario por una política según NIST SP 800-63B: ver [Q15](04-handoff-especificador.md#preguntas-abiertas) y [identity.md §2.3](../modules/identity.md#23-reglas-de-dominio). El bloqueo tras 5 fallos no cambia.

> **Nota (2026-11-24)**: el control total del **superadmin** («todo… y archivos de todos») y el del admin sobre lo que tiene asignado solo valen en una Sesión `Pwa`. Sus Tokens, sus Sesiones `OAuthClient` y sus Dispositivos se evalúan con la propiedad, la ACL y sus scopes ([ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md), [Q70](04-handoff-especificador.md#preguntas-abiertas)).

### Almacenamiento
| Tema | Decisión |
|---|---|
| Cifrado | En reposo en el servidor + cifrado opcional en la réplica externa. E2E por carpeta como evolución futura (tras puerto) |
| Incremental | A nivel de archivo: prefiltro por tamaño + fecha de modificación → hash |
| Versionado | **En el dominio**, sobre almacenamiento direccionado por contenido (CAS). El motor S3 no gestiona versiones |
| Motor S3 | Decidir entre **SeaweedFS** y **RustFS** con un spike/PoC |
| "Bucket" | **Espacio lógico** (raíz del árbol): unidad de cuota, retención, réplica y permisos. Físicamente comparte almacén |
| Retención de versiones | Configurable por espacio. Por defecto: 10 versiones o 90 días (lo que se cumpla antes) |
| Borrados | Papelera con caducidad configurable. Por defecto: 30 días |
| Miniaturas | Solo imágenes en el MVP |
| Notificaciones | Web Push (PWA), notificaciones locales en Android, webhooks (ntfy, Telegram…). Sin correo |
| Export a disco externo | En el PC o en el servidor. Disparo configurable por disco (manual, al conectar, programado). Alcance: servidor completo, espacios o selección de carpetas/ficheros; con o sin versiones |
| Borrado en origen | Configurable por job (propagar como borrado a la papelera, o conservar) |

> **Nota (2026-11-23)**: el cifrado de la réplica externa deja de ser opcional: en la entrevista de E11 el usuario decidió que el cifrado es **obligatorio** en toda réplica a la nube, con una clave maestra aleatoria por Destino y un kit de recuperación entregado una sola vez ([ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), que sustituye parcialmente a ADR-0014). El export a disco externo sigue en claro por defecto.

> **Nota (2026-11-24)**: los webhooks de avisos son ntfy y JSON firmado con HMAC, **sin Telegram**: en E9 el usuario lo dejó fuera ([ADR-0038](../adr/0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), que precisa ADR-0020 y lo sustituye solo en Telegram y UnifiedPush). Web Push y las notificaciones locales de Android no cambian.

### Nubes externas
| Tema | Decisión |
|---|---|
| MVP | **No se usa nube externa.** Sí debe existir en el panel de administración la configuración de réplica por adaptador |
| Réplica S3 | Se desarrolla pero no se prueba en el MVP |
| Réplica | Programada, por espacio/carpeta |
| Google | Importar/exportar; Google Fotos vía Takeout |
| Apple | Importar desde la exportación de Apple y leer la carpeta local de iCloud (ambas vías) |
| Rol | Réplica como rol continuo; import/export como operaciones puntuales de migración |

### MCP / IA
| Tema | Decisión |
|---|---|
| Alcance | Todo lo que un usuario (user/admin/superadmin) pueda hacer, limitado por los scopes del token |
| Control | Tokens con scope + confirmación humana en acciones destructivas |
| Transporte | HTTP (Streamable) remoto |

> **Nota (2026-11-04)**: las acciones sensibles (`share`, `admin`, `token.issue`) y las tools de administración no las ejecuta la IA directamente; pasan por aprobación humana fuera de banda ([Q26](04-handoff-especificador.md#preguntas-abiertas), [ADR-0024](../adr/0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md)).

> **Nota (2026-11-24)**: el catálogo de tools de E8 ([mcp.md](../modules/mcp.md)) todavía no cubre todo lo que un usuario puede hacer. El usuario decidió ampliarlo en una épica nueva, **E12 «Ampliación del catálogo MCP»**, posterior a E11 y fuera del MVP; E8 se implementa tal como está ([Q134](04-handoff-especificador.md#preguntas-abiertas), abierta; [roadmap](../roadmap.md)).

### Testing y entregables
| Tema | Decisión |
|---|---|
| Tests | Integración completa por capas y por adaptadores de cada módulo: Testcontainers (.NET), CI con Docker-in-Docker, E2E Playwright sobre la PWA, emuladores/fakes de nubes |
| Formato | Markdown en repo + ADRs MADR; issues en markdown agnóstico |
| Alcance de esta sesión | Investigación + recomendaciones + ADRs propuestos |
