# Prompt de arranque — Implementación local de E1 Identidad

Prompt para la sesión de **implementación** de la épica E1 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E1 ([epica-01.md](epica-01.md)), con las resoluciones posteriores de los PR #4, #8, #10 y #24. Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E1 Identidad** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/01-identidad/` (0016–0040, más **0073**, **0135** y **0448**, añadidos al resolver Q32, Q69 y Q133) siguiendo `docs/modules/identity.md` §1–§11 y §19. Eso incluye:
- el dominio de identidad, su persistencia en el esquema `identity`, Argon2id con la política NIST y los ajustes desde la configuración;
- la auditoría mínima con `IAuditLog` en el módulo Audit;
- el asistente de primer arranque con código de instalación;
- OpenIddict como servidor de autorización, con el anillo de Data Protection **cifrado con el certificado de la instalación** (ADR-0046);
- el login de la PWA con Authorization Code + PKCE, las Sesiones con refresh rotatorio y detección de reutilización;
- las Invitaciones, los roles globales, el cambio y restablecimiento de contraseñas y el desbloqueo;
- la vinculación, gestión, revinculación y revinculación forzada de Dispositivos;
- los Tokens opacos con scopes, su listado y revocación;
- los clientes OAuth de terceros con consentimiento (tras S2);
- la desactivación y reactivación de usuarios;
- la suite de contrato de `IIdentityProvider`;
- las pantallas de la PWA (armazón de autenticación, usuarios, Dispositivos y Tokens, clientes OAuth y consentimiento);
- la recuperación del superadmin fuera de banda, el bloqueo por cuenta y dirección de origen en el perfil Internet, el certificado del anillo y las pruebas de seguridad.

Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Al escribir este prompt (2026-11-23) ningún issue de E1 está implementado y de E0 faltan 0011–0015 y 0099. Para cada fase de abajo, verifica que existe lo que nombran sus prerrequisitos:
   - E0: `PackageDependencyRules` en `tests/Architecture.Tests` (0099, recomendable antes de añadir paquetes), el servicio `devicecloud-server` y el perfil `proxy` en `deploy/docker-compose.yml` con `ForwardedHeaders` en el Host (0012), el proyecto Playwright de `tests/E2E` (0014), OpenTelemetry y `/health/ready` (0011);
   - spikes: el proyecto xUnit `tests/Contracts` con la suite de `IBlobStore` (0001) y el resultado de S2 sobre el registro de clientes sin DCR (0003, 0004).

   Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de E0, de spikes ni de otras épicas en esta sesión (una épica por PR).
2. Lee, en este orden:
   - `CLAUDE.md`; `docs/README.md` y `docs/roadmap.md`;
   - `docs/modules/identity.md` §1–§11 y §19 (las §12–§18 son ampliaciones de E5–E11: léelas solo para no cerrar puertas, no se implementan aquí);
   - el [glosario](../research/01-glosario.md#identidad-y-permisos) (Sesión, Familia de refresh tokens, Invitación, Código de vinculación, Cliente OAuth);
   - ADR-0002, ADR-0003, ADR-0006, ADR-0007, **ADR-0008**, ADR-0009, ADR-0010, ADR-0017, ADR-0018, ADR-0022, ADR-0024, ADR-0027 (pantallas), ADR-0031 (sustituye a ADR-0011, que citan 0028 y 0054) y **ADR-0046**;
   - la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar;
   - en `docs/research/05-preguntas-resueltas.md` (resueltas; se consultan por id), las que cita cada issue (sobre todo Q15–Q36, Q42, Q64–Q66, Q69 y Q133).
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código. Incluye las de la sección final.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues (`depende_de`) fuera de E1, calculado con un script al escribir este prompt (cada fase añade a lo de las anteriores):

| Fase de E1 | Issues de E1 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, persistencia, ajustes y auditoría** | 0016, 0017, 0018, 0019, 0020 | Nada fuera de E1 (solo la Fase 0). Recomendable: E0 0099 |
| **B. Primer arranque, OpenIddict, login y Sesiones** | 0021, 0022, 0023, 0024 | Nada nuevo |
| **C. Usuarios, contraseñas y Tokens** | 0025, 0026, 0027, 0030, 0031 | Nada nuevo |
| **D. Dispositivos y desactivación** | 0028, 0029, 0033 | Nada nuevo |
| **E. Suite de contrato de `IIdentityProvider`** | 0034 | Lo anterior + **spike 0001** (proyecto `tests/Contracts`) |
| **F. Despliegue: recuperación y certificado del anillo** | 0040, 0448 | Lo anterior + E0: 0012 |
| **G. PWA** | 0035, 0036, 0037, 0135 | Lo anterior + E0: 0014 |
| **H. Clientes OAuth y seguridad** | 0032, 0038, 0039 | Lo anterior + **spikes 0003 y 0004 (S2)**. E0: 0011 |
| **I. Bloqueo por dirección de origen en el perfil Internet** | 0073 | Lo anterior (hasta 0036) + **E2: 0041–0046, 0048–0052, 0054–0056, 0059 y 0060** (0060 crea `DeviceCloud.Jobs` y `IMaintenanceLock`, que usa el barrido de `LoginLockout`; auditoría de coherencia, 2026-11-24) + spike 0001 |

Comprobado con el mismo script: todas las dependencias declaradas existen y tienen número menor, no hay ciclos y ninguna apunta a una fase posterior. **No hay excepciones de orden por número**: 0448 tiene número mayor que el resto de E1 porque se añadió al resolver Q133, pero solo depende de 0012, 0022 y 0040, y ningún issue de E1 depende de él. **Excepción de orden de épica**: 0073 depende de 0060 (E2), que es el que crea `DeviceCloud.Jobs`; por eso 0073 es la fase I y se implementa **después de E2**, no con las pantallas de la fase G (si E2 aún no está, déjalo para un PR posterior; el resto de E1 no lo necesita).

**Lo que E2 necesita de E1** son las fases A–D (0016–0026, 0028–0031 y 0033; 0027 no). Si E0 o los spikes no están, cierra E1 con las fases que puedas y deja el resto para un PR posterior: E2 puede empezar igualmente.

### Qué depende de spikes

- **S1** (0001): solo **0034** (el proyecto `tests/Contracts` lo crea 0001) y, a través de él, **0135**. Sin 0001 se puede hacer la fase G salvo 0135. Ojo: 0034 no es solo una suite; también **implementa** la parte de la credencial de Dispositivo que se movió desde 0029 (gracia de `DeviceRefreshReuseLeeway` solo para Sesiones `Device`, canjes serializados por familia y la regla «la Sesión vigente es `Device.CredentialId`» de Q64).
- **S2** (0003, 0004): **0032** (registro manual de clientes OAuth, que se revisa con la conclusión de S2 antes de implementarse, Q16) y lo que lo requiere: **0038**, **0039** y los casos de clientes de la suite de 0034, que se escriben marcados como omitidos con referencia a 0032 y se activan al cerrarlo.
- **S3** afecta a E1 en **una cifra**: la gracia de `DeviceRefreshReuseLeeway` (10 s) de las Sesiones `Device` (0029 y 0034) es una propuesta local aprobada a revisar con S3 (Q33), configurable; la plantilla de resultados de 0006 incluye ahora su medición (auditoría de coherencia, 2026-11-24). No bloquea ningún issue de E1. **S4 y S5** no afectan a E1.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0016 → 0017: el dominio se prueba con tablas de verdad y propiedades antes de tocar PostgreSQL.
- 0020 antes de cualquier caso de uso: todos auditan con `IAuditLog` desde el primer día.
- 0022 hace **obligatorio** el certificado del anillo en todos los entornos (los tests generan uno efímero con `CertificateRequest`). Desde ese momento el contenedor del compose no arranca sin certificado, y el secreto del compose lo añade **0448**. Por eso la fase F va **antes** que las pantallas y sus E2E (fase G), que levantan el stack de 0014.
- 0029 y 0034 juntos cierran la credencial de Dispositivo; 0135 (forzar `RelinkRequired`) va después de los dos y de la pantalla de 0037.
- 0040 antes que 0448: el comando `keyring create-certificate` usa el modo de línea de órdenes del Host de 0040.
- 0035 crea el armazón de la PWA. Si E5 no ha hecho 0152, 0035 instala Tailwind y el Angular CDK con la configuración mínima (nota de 0035); 0152 añade después temas, i18n y componentes.
- 0073 después de 0036, de 0012 (`ForwardedHeaders`) y de **0060 (E2)**: sin proxies de confianza, `LockoutScope = AccountAndSourceAddress` no arranca, y el barrido diario de `LoginLockout` necesita `DeviceCloud.Jobs`.
- 0039 al final: es la matriz de seguridad de toda la épica.

**PRs**: si E0 y los spikes S1 y S2 están, toda E1 en una rama y un PR. Si no, un PR por bloque de fases (por ejemplo A–D, luego E–G, luego H), cada uno solo con issues de E1 y con su lista de issues cerrados.

## Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0008 y ADR-0046)

- Monolito modular hexagonal: `Identity.Domain` sin EF Core, ASP.NET Core ni OpenIddict; casos de uso y puertos en `Identity.Application`; persistencia, Argon2id, ajustes y publicador de eventos en `Identity.Infrastructure`; DTOs, `CurrentPrincipal` y eventos en `Identity.Contracts` (la fachada `IIdentityQueries` y la publicación de `UserCreated` las añade 0048, de E2). Los DTOs REST de la PWA van en `DeviceCloud.Api` (Q9).
- **OpenIddict solo en `DeviceCloud.Adapters.Identity.OpenIddict`**, detrás de `IIdentityProvider` e `IIdentityGrantService`. `DeviceCloud.Api` no referencia OpenIddict; el *policy scheme* por prefijo del bearer se compone en el Host.
- Identity solo usa `Audit.Contracts` de otros módulos. Eventos en proceso tras el commit, sin outbox, con manejadores idempotentes (Q36).
- Las reglas viven en los casos de uso, no en los endpoints: la API comprueba la política y el caso de uso vuelve a comprobar (defensa en profundidad). Toda denegación y toda mutación de seguridad se audita con el catálogo de identity.md §7.2.
- Secretos: los Tokens, las Invitaciones y los Códigos se guardan solo como hash; el secreto se muestra una vez; nunca van a logs, auditoría ni respuestas posteriores. El código de instalación y el enlace de recuperación se escriben en la salida estándar, no por `ILogger`.
- **Anillo de Data Protection** (ADR-0046): `SetApplicationName("DeviceCloud")`, `ProtectKeysWithCertificate` y `UnprotectKeysWithAnyCertificate`; sin certificado válido el Host **no arranca**, y nunca regenera claves en silencio (0022, 0448).
- Roles en E1: `superadmin` (varios, al menos uno activo; nadie se degrada ni se desactiva a sí mismo, Q20) y `admin` con la regla provisional de Q19 (gestiona usuarios `user`) hasta que E3 la sustituya en 0080 sin cambiar los contratos REST.
- Los tests de arquitectura (`tests/Architecture.Tests`) deben seguir en verde; con 0099, los paquetes de EF Core, Npgsql, OpenIddict y Argon2 solo en Infrastructure o en el adaptador.
- Vocabulario del glosario (Sesión, Dispositivo, Token, Invitación, Código de vinculación, Cliente OAuth, Familia de refresh tokens…). Código, identificadores y commits en inglés; documentación y textos de la PWA en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza `docs/modules/identity.md` en el mismo PR.

## Límites

- **No edites ningún ADR** (tampoco la línea de estado de ADR-0008, que sigue `Propuesto`). Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI que no estén aprobadas sin preguntarme. Las aprobadas para E1:
  - `Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL` y `Microsoft.EntityFrameworkCore.Design` (ADR-0006, 0017); para generar migraciones, `dotnet-ef` como herramienta local de la misma versión (anótalo en el PR);
  - OpenIddict 7.x, la última parcheada (ADR-0008, 0022);
  - `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (Q28, 0022);
  - `Konscious.Security.Cryptography.Argon2` con m = 64 MiB, t = 3, p = 1 configurables (Q21, 0018);
  - la lista de las 100 000 contraseñas más comunes de SecLists (MIT) como recurso del ensamblado (Q66, 0018), sin llamadas externas;
  - `angular-auth-oidc-client` (Q22, 0035), y `tailwindcss` y `@angular/cdk` con la configuración mínima si 0152 no existe (ADR-0027);
  - el limitador de peticiones de ASP.NET Core, `RandomNumberGenerator`, `SHA256`, `CertificateRequest` y `X509CertificateLoader` de la plataforma;
  - Testcontainers, ArchUnitNET, xUnit y Playwright, que ya están o llegan con E0.

  Para los tests de propiedades (0016 y 0026 piden tests de propiedades), usa **CsCheck** (aprobada por el usuario el 2026-11-23), solo en los proyectos de test y con su versión en el CPM.
- No implementes nada de otras épicas ni ampliaciones posteriores de Identity (identity.md §12–§18): ni la concesión de cliente, `dc.mcp`, los Tokens de IA limitados a `/mcp`, los clientes confidenciales ni la reautenticación (E8), ni los avisos (E5, E9), ni `unlink` (E6), ni el cliente `devicecloud-android` (E7), ni el volcado o `keyring reset` (E10, E11). Las notas «Cambio de E8» y «Cambio de Q118» de 0030, 0032, 0037 y 0038 dicen qué issue de E8 lo hace; aquí se implementa lo que dicen sus escenarios.
- No implementes `AdminAssignment`, grupos, ACL ni la validación de `token.issue` por Nodo en la emisión de Tokens (E3: 0080, 0088). No crees el proyecto `tests/Contracts` (lo crea 0001).

## Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 con npm, Docker Engine o Docker Desktop en marcha (Testcontainers usa el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release                           # dominio (tablas de verdad, propiedades) y casos de uso con fakes
dotnet test tests/Architecture.Tests -c Release             # capas, OpenIddict solo en su adaptador, paquetes por capa (0099)
dotnet test tests/Integration -c Release                    # Testcontainers: postgres:17-alpine; flujos HTTP con WebApplicationFactory y certificado efímero
dotnet test tests/Contracts -c Release                      # suite de IIdentityProvider (0034), cuando 0001 haya creado el proyecto

cd src/Web/devicecloud-pwa && npm ci && npx ng build && npx ng test --no-watch

cd deploy && cp .env.example .env && ./init-secrets.sh       # tras 0448: genera deploy/secrets/dataprotection.pfx una vez
docker compose --profile rustfs up -d --wait                # stack con el servidor (0012); identity recover y keyring con docker compose exec
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # pantallas de E1 (0035–0038, 0135)
```

- La primera ejecución de integración descarga `postgres:17-alpine`; puedes adelantarlo con `docker pull postgres:17-alpine`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta) antes de `dotnet test`.
- Para desarrollo con `dotnet run` fuera del contenedor, genera un PFX de pruebas con `keyring create-certificate` (0448) o con el helper de los tests y apunta `DataProtection__CertificatePath` a él; nunca lo subas al repositorio (`deploy/secrets/` está en `.gitignore`).
- Los tests que dependen del reloj (caducidades, gracia, bloqueo) usan `TimeProvider` falso, no esperas reales.
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`): build, unitarios, arquitectura, integración y frontend, y además `tests/Contracts` si ya existe (si la CI aún no lo ejecuta, lo añade el issue que crea el proyecto, 0001).

## Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos».
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`).
- Migraciones del esquema `identity` (con las tablas `oidc_` de OpenIddict y el anillo) y del esquema `audit` (0020) incluidas y probadas con Testcontainers.
- `docs/modules/identity.md` al día con lo implementado; `deploy/README.md` con la recuperación (0040) y el certificado del anillo (0448); `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: la suite de 0034 pasa contra OpenIddict (con los casos de clientes activos si 0032 está hecho); 0039 recorre la matriz de permisos de identity.md §10 con todos los tipos de principal; las filas del anillo en PostgreSQL van cifradas y el Host no arranca con un certificado equivocado.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Integración:
  > PR hacia `master`. Si la sesión la dirige la skill `/pm`, integra el PM con su política (sin bloqueantes, CI en verde sobre el mismo commit y diff verificado). En una sesión manual, lo apruebo yo.

## Preguntas que afectan a E1

Todas las preguntas de la tabla del handoff que tocan E1 están resueltas y los issues ya recogen cada decisión. Lo que sigue son las que más pesan al implementar y los huecos detectados al escribir este prompt, cada uno con la propuesta por defecto:

| Pregunta | Qué hacer al implementar |
|---|---|
| Q15, Q21, Q66 (contraseñas) | **Resueltas**: NFKC, de 12 a 128 puntos de código, sin reglas de composición, lista local de SecLists y sin contener el nombre de usuario; Argon2id con m = 64 MiB, t = 3, p = 1 (0016, 0018) |
| Q23 (código de instalación) | **Resuelta**: 12 símbolos Crockford base32, solo en memoria, regenerado en cada arranque mientras falte el primer arranque y escrito en la salida estándar (0021) |
| Q28 y **Q133** (anillo de Data Protection) | **Resueltas**: anillo en PostgreSQL y cifrado con el certificado de la instalación (ADR-0046; 0022 y 0448). Lo que ADR-0046 marca como propuesta del agente (RSA de 3072 bits, nombres `DataProtection:*`, comprobaciones al arrancar) se implementa tal cual |
| Q32 y Q35 (recuperación, bloqueo y proxies) | **Resueltas**: `identity recover` solo para superadmins (0040); en el perfil Internet, fallos por cuenta y por dirección de origen (0073), con la dirección que resuelve `ForwardedHeaders` de 0012 |
| Q33, Q34, Q64, Q65, Q69 (Sesiones y Dispositivos) | **Resueltas**: sin gracia para `Pwa` y `OAuthClient`, 10 s para `Device` con canjes serializados; revincular reutiliza el mismo `Device`; `CredentialId` con actualización condicional; aviso de posible robo en la pantalla; forzar `RelinkRequired` desde la PWA (0024, 0029, 0034, 0037, 0135) |
| Q16, Q25, Q26, Q118 (clientes OAuth) | **Resueltas**: registro manual solo por el superadmin, sin DCR, revisado con S2 antes de implementar 0032; sin acciones sensibles por OAuth. Los clientes confidenciales y la concesión de alcance son de E8 (0259–0261, 0308–0310) |
| Q19, Q24 (admin y emisión de Tokens) | **Resueltas en E3**: E1 aplica la regla provisional de Q19 y no valida `token.issue` por Nodo; lo sustituyen 0080 y 0088 sin cambiar los contratos REST |
| ~~Biblioteca de tests de propiedades~~ | **Resuelta** (2026-11-23, decisión del usuario): **CsCheck** (MIT), solo en los proyectos de test, con su versión en el CPM; comprueba la licencia al fijar la versión. La usan 0016 y 0026 y, en E2, 0041, 0042, 0044 y 0064 |
| 0034 bloqueado por el spike 0001 (hueco) | Sin 0001 no hay proyecto `tests/Contracts` y queda sin hacer la parte de la credencial de Dispositivo de 0034. Propuesta por defecto: esperar a 0001 y cerrar E1 sin 0034 ni 0135. Alternativa, solo si me lo pides: que 0034 cree el armazón del proyecto xUnit y 0001 lo reutilice |
| ADR-0008 sigue `Propuesto` | E1 lo implementa porque las decisiones del usuario (Q16, Q28, Q133) ya se apoyan en OpenIddict. No cambies su estado; si al implementar algo de OpenIddict 7.x contradice el ADR, pregunta |
| Hoja de ruta frente a los issues | La tabla de dependencias de `docs/roadmap.md` cita 0012 solo para 0039 y 0073, pero 0040 y 0448 también lo declaran. Mandan los `depende_de` de los issues (así está calculada la tabla de fases) |
| ADR-0011 citado en 0028 (sustituido por ADR-0031) | No cambia el alcance de 0028: el cliente de vinculación del agente es de E6 |

Si al implementar ves un problema, pregúntame antes de desviarte.
